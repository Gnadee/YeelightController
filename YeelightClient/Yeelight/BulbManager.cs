using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using YeelightClient.Settings;

namespace YeelightClient.Yeelight;

/// <summary>All known bulbs. Belongs to the UI thread.</summary>
internal sealed class BulbManager : INotifyPropertyChanged, IAsyncDisposable
{
    private const string ManualPrefix = "manual:";
    private static readonly TimeSpan SearchDuration = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SearchPause = TimeSpan.FromSeconds(30);

    private readonly SettingsStore _store;
    private readonly bool _searchNetwork;
    private readonly SynchronizationContext _context;
    private readonly CancellationTokenSource _stop = new();
    private long? _lastSearch;

    /// <param name="searchNetwork">False to use only bulbs that were added by address.</param>
    public BulbManager(SettingsStore store, bool searchNetwork = true)
    {
        _context = SynchronizationContext.Current ?? throw new InvalidOperationException("Create this on the UI thread.");
        _store = store;
        _searchNetwork = searchNetwork;

        foreach (var known in store.Current.Bulbs)
        {
            if (SsdpResponse.TryParseEndPoint(known.Address, out var endPoint) && Bulbs.All(b => b.Id != known.Id))
            {
                Add(known.Id, endPoint, known.CustomName)
                    .Describe(known.Model, known.OwnName, known.Support.ToHashSet());
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Something about a bulb changed.</summary>
    public event Action<Bulb>? BulbChanged;

    public ObservableCollection<Bulb> Bulbs { get; } = [];

    /// <summary>Whether any light is on. Setting it switches all of them.</summary>
    public bool AnyOn
    {
        get => Bulbs.Any(b => b.IsOnline && b.IsOn);
        set => _ = SetAllAsync(value);
    }

    public ObservableCollection<Preset> Presets => _store.Current.Presets;

    public bool IsSearching
    {
        get;
        private set
        {
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(IsSearching)));
        }
    }

    public int FadeMilliseconds
    {
        get => _store.Current.FadeMilliseconds;
        set
        {
            _store.Current.FadeMilliseconds = value;
            foreach (var bulb in Bulbs)
                bulb.FadeTime = TimeSpan.FromMilliseconds(value);
            _store.SaveSoon();
        }
    }

    /// <summary>Looks for bulbs in the background.</summary>
    /// <param name="force">Search even if the last search was only moments ago.</param>
    public async Task SearchAsync(bool force = false)
    {
        if (!_searchNetwork || IsSearching)
            return;
        if (!force && _lastSearch is { } last && TimeProvider.System.GetElapsedTime(last) < SearchPause)
            return;

        IsSearching = true;
        try
        {
            await BulbDiscovery.SearchAsync(
                response => _context.Post(_ => AddOrUpdate(response), null), SearchDuration, _stop.Token);
        }
        finally
        {
            _lastSearch = TimeProvider.System.GetTimestamp();
            IsSearching = false;
        }
    }

    public void AddOrUpdate(SsdpResponse response)
    {
        if (_stop.IsCancellationRequested)
            return;

        var bulb = Bulbs.FirstOrDefault(b => b.Id == response.Id);
        if (bulb is null)
        {
            // A bulb that was added by address turns out to be this one.
            bulb = Bulbs.FirstOrDefault(b => b.Id.StartsWith(ManualPrefix, StringComparison.Ordinal) && b.EndPoint.Equals(response.EndPoint));
            if (bulb is not null)
                bulb.Id = response.Id;
            else
                bulb = Add(response.Id, response.EndPoint);
        }

        bulb.MoveTo(response.EndPoint);
        bulb.Describe(response.Model, BulbName.Decode(response.Properties.GetValueOrDefault("name", "")), response.Support);
        bulb.RetryNow();
        Remember();
    }

    public Bulb AddByAddress(IPEndPoint endPoint)
    {
        var bulb = Bulbs.FirstOrDefault(b => b.EndPoint.Equals(endPoint)) ?? Add(ManualPrefix + endPoint, endPoint);
        bulb.RetryNow();
        Remember();
        return bulb;
    }

    /// <summary>Forgets a bulb. It comes back if a search finds it again.</summary>
    public async Task RemoveAsync(Bulb bulb)
    {
        Bulbs.Remove(bulb);
        Remember();
        await bulb.DisposeAsync();
    }

    /// <summary>Connects again after sleep or a network change, when old connections are dead without knowing it.</summary>
    public void ReconnectAll()
    {
        foreach (var bulb in Bulbs)
            bulb.Reconnect();
    }

    public void RetryOffline()
    {
        foreach (var bulb in Bulbs)
            bulb.RetryNow();
    }

    public Task SetAllAsync(bool on) =>
        Task.WhenAll(Bulbs.Where(b => b.IsOnline).Select(b => b.SetPowerAsync(on, b.FadeTime)));

    /// <summary>Switches everything off if any light is on, otherwise everything on.</summary>
    public Task ToggleAllAsync() => SetAllAsync(!AnyOn);

    public void ChangeBrightness(int step)
    {
        foreach (var bulb in Bulbs.Where(b => b.CanAdjust))
            bulb.Brightness += step;
    }

    /// <param name="target">The bulb to change, or null for all.</param>
    public Task ApplyAsync(Preset preset, Bulb? target = null) =>
        Task.WhenAll(Bulbs.Where(b => b.IsOnline && (target is null || b == target)).Select(b => b.ApplyAsync(preset.Light)));

    public void AddPreset(BulbState light)
    {
        Presets.Add(Preset.From(light));
        _store.SaveSoon();
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        await Task.WhenAll(Bulbs.Select(b => b.DisposeAsync().AsTask()));
    }

    private Bulb Add(string id, IPEndPoint endPoint, string customName = "")
    {
        var bulb = new Bulb(id, new BulbConnection(endPoint))
        {
            CustomName = customName,
            FadeTime = TimeSpan.FromMilliseconds(FadeMilliseconds),
        };
        bulb.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Bulb.CustomName))
                Remember();
            PropertyChanged?.Invoke(this, new(nameof(AnyOn)));
            BulbChanged?.Invoke(bulb);
        };
        Bulbs.Add(bulb);
        bulb.Start();
        return bulb;
    }

    private void Remember()
    {
        var known = Bulbs
            .Select(b => new KnownBulb(b.Id, b.EndPoint.ToString(), b.Model, b.BulbOwnName, b.CustomName.Trim(), [.. b.Support]))
            .ToList();

        // Searches mostly find what is already known, which is no reason to write to disk.
        var old = _store.Current.Bulbs;
        bool same = known.Count == old.Count && known.Zip(old).All(p =>
            p.First with { Support = p.Second.Support } == p.Second && p.First.Support.ToHashSet().SetEquals(p.Second.Support));
        if (same)
            return;

        _store.Current.Bulbs = known;
        _store.SaveSoon();
    }
}

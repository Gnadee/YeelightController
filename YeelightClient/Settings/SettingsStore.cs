using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace YeelightClient.Settings;

/// <summary>Reads and writes the settings file. Use from the UI thread.</summary>
internal sealed class SettingsStore
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // Keeps names readable. The file is never used in HTML.
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private bool _savePending;

    public SettingsStore(string path)
    {
        _path = path;
        Current = Load();
    }

    public AppSettings Current { get; }

    /// <summary>Saves in a moment, so that quick changes such as typing a name become one write.</summary>
    public async void SaveSoon()
    {
        if (_savePending)
            return;
        _savePending = true;
        await Task.Delay(SaveDelay);
        SaveNow();
    }

    /// <summary>Writes changes that are still waiting.</summary>
    public void SaveNow()
    {
        if (!_savePending)
            return;
        _savePending = false;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

            // A crash or power cut in the middle must not leave half a file.
            string temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(Current, Json));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Could not save the settings: {e.Message}");
        }
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Json) ?? new();
        }
        catch (JsonException e)
        {
            Log.Write($"The settings file is damaged and was set aside: {e.Message}");
            try
            {
                File.Move(_path, _path + ".damaged", overwrite: true);
            }
            catch (Exception move) when (move is IOException or UnauthorizedAccessException)
            {
                Log.Write($"Could not set it aside: {move.Message}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Could not read the settings: {e.Message}");
        }

        return new();
    }
}

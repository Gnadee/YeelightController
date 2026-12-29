using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using YeelightClient.Controls;

namespace YeelightClient.Tests;

public class ControlTests
{
    /// <summary>Tests a control in a real window, far outside the screen.</summary>
    private static Task WithControlAsync<T>(Action<T> test) where T : FrameworkElement, new() => Ui.RunAsync(() =>
    {
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack; // Makes pack addresses known without a running app.
        var control = new T();
        var window = new Window
        {
            Left = -32000, Top = -32000, Width = 300, Height = 100,
            WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false,
        };
        window.Resources.MergedDictionaries.Add(new() { Source = new Uri("pack://application:,,,/YeelightClient;component/Controls/Styles.xaml") });
        window.Content = control;
        window.Show();
        try
        {
            window.UpdateLayout();
            test(control);
        }
        finally
        {
            window.Close();
        }
        return Task.CompletedTask;
    });

    private static Thumb FindThumb(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as Thumb ?? FindThumb(child)) is { } thumb)
                return thumb;
        }
        return null!;
    }

    [Fact]
    public Task A_slider_can_be_grabbed_on_its_track() => WithControlAsync<LightSlider>(slider =>
    {
        var thumb = FindThumb(slider);
        Assert.False(thumb.IsDragging);

        slider.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });

        Assert.True(thumb.IsDragging);
        thumb.CancelDrag();
    });

    [Fact]
    public Task The_mouse_wheel_moves_a_slider() => WithControlAsync<LightSlider>(slider =>
    {
        slider.Maximum = 100;
        slider.Value = 50;
        slider.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = UIElement.MouseWheelEvent });
        Assert.Equal(55, slider.Value);
        slider.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.MouseWheelEvent });
        Assert.Equal(50, slider.Value);
    });

    [Fact]
    public Task A_shortcut_box_records_and_clears() => WithControlAsync<ShortcutBox>(box =>
    {
        Assert.Equal("None", box.Text);
        Press(Key.F9);
        Assert.Equal(("F9", "F9"), (box.ShortcutText, box.Text));
        Press(Key.A); // Would make typing the letter impossible.
        Assert.Equal("F9", box.ShortcutText);
        Press(Key.Back);
        Assert.Null(box.ShortcutText);

        void Press(Key key) => box.RaiseEvent(
            new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box), 0, key) { RoutedEvent = UIElement.PreviewKeyDownEvent });
    });
}

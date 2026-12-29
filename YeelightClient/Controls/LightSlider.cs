using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace YeelightClient.Controls;

/// <summary>A slider that can be grabbed anywhere on its track and moved with the mouse wheel.</summary>
internal sealed class LightSlider : Slider
{
    private Thumb? _thumb;

    public LightSlider()
    {
        IsMoveToPointEnabled = true;
        IsSnapToTickEnabled = true;
        TickFrequency = 1;
    }

    /// <summary>How far one step of the mouse wheel moves.</summary>
    public double WheelChange { get; set; } = 5;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _thumb = (GetTemplateChild("PART_Track") as Track)?.Thumb;
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e); // Moves the thumb under the pointer.

        if (_thumb is { IsDragging: false, IsMouseOver: false })
        {
            // WPF would stop here. Hand the press to the thumb so that it follows the pointer from now on.
            UpdateLayout();
            _thumb.RaiseEvent(new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, MouseButton.Left)
            {
                RoutedEvent = MouseLeftButtonDownEvent,
                Source = _thumb,
            });
            e.Handled = true;
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Value += Math.Sign(e.Delta) * WheelChange;
        e.Handled = true;
    }
}

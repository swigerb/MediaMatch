using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace MediaMatch.App.Controls;

public sealed class GridSplitter : Control
{
    public GridSplitter()
    {
        IsTabStop = true;
        ManipulationMode = ManipulationModes.TranslateY;
        PointerPressed += GridSplitter_PointerPressed;
        ManipulationDelta += GridSplitter_ManipulationDelta;
        PointerReleased += GridSplitter_PointerReleased;
        PointerCanceled += GridSplitter_PointerCanceled;
        KeyDown += GridSplitter_KeyDown;
    }

    public double KeyboardStep { get; set; } = 16;

    public event EventHandler<GridSplitterResizeEventArgs>? ResizeRequested;

    private void GridSplitter_PointerPressed(object sender, PointerRoutedEventArgs e) =>
        CapturePointer(e.Pointer);

    private void GridSplitter_ManipulationDelta(
        object sender,
        ManipulationDeltaRoutedEventArgs e) =>
        RaiseResize(-e.Delta.Translation.Y);

    private void GridSplitter_PointerReleased(object sender, PointerRoutedEventArgs e) =>
        ReleasePointerCapture(e.Pointer);

    private void GridSplitter_PointerCanceled(object sender, PointerRoutedEventArgs e) =>
        ReleasePointerCapture(e.Pointer);

    private void GridSplitter_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Up:
                RaiseResize(KeyboardStep);
                e.Handled = true;
                break;
            case VirtualKey.Down:
                RaiseResize(-KeyboardStep);
                e.Handled = true;
                break;
            case VirtualKey.PageUp:
                RaiseResize(KeyboardStep * 3);
                e.Handled = true;
                break;
            case VirtualKey.PageDown:
                RaiseResize(-KeyboardStep * 3);
                e.Handled = true;
                break;
            case VirtualKey.Home:
                ResizeRequested?.Invoke(
                    this,
                    new GridSplitterResizeEventArgs(GridSplitterResizeTarget.Minimum));
                e.Handled = true;
                break;
            case VirtualKey.End:
                ResizeRequested?.Invoke(
                    this,
                    new GridSplitterResizeEventArgs(GridSplitterResizeTarget.Maximum));
                e.Handled = true;
                break;
        }
    }

    private void RaiseResize(double heightDelta) =>
        ResizeRequested?.Invoke(
            this,
            new GridSplitterResizeEventArgs(
                GridSplitterResizeTarget.Relative,
                heightDelta));
}

public enum GridSplitterResizeTarget
{
    Relative,
    Minimum,
    Maximum
}

public sealed class GridSplitterResizeEventArgs(
    GridSplitterResizeTarget target,
    double heightDelta = 0)
    : EventArgs
{
    public GridSplitterResizeTarget Target { get; } = target;

    public double HeightDelta { get; } = heightDelta;
}

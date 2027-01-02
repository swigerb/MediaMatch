using Windows.Foundation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Controls;

/// <summary>
/// Stacks its children in a column of one fixed width, or of the available width when that is narrower.
/// Its contents never change the width, so the boxes and buttons of rows that share it line up whatever
/// the user types, and a narrow window shrinks the column instead of clipping it.
/// </summary>
public sealed partial class FixedColumnPanel : Panel
{
    public static readonly DependencyProperty ColumnWidthProperty = DependencyProperty.Register(
        nameof(ColumnWidth), typeof(double), typeof(FixedColumnPanel), new PropertyMetadata(360d, OnLayoutChanged));

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(FixedColumnPanel), new PropertyMetadata(8d, OnLayoutChanged));

    public double ColumnWidth
    {
        get => (double)GetValue(ColumnWidthProperty);
        set => SetValue(ColumnWidthProperty, value);
    }

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = Math.Min(ColumnWidth, availableSize.Width);
        var height = 0d;
        var visible = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(width, double.PositiveInfinity));
            if (child.Visibility == Visibility.Collapsed)
                continue;

            height += child.DesiredSize.Height + (visible++ > 0 ? Spacing : 0);
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = Math.Min(ColumnWidth, finalSize.Width);
        var y = 0d;
        var visible = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed)
                continue;

            y += visible++ > 0 ? Spacing : 0;
            child.Arrange(new Rect(0, y, width, child.DesiredSize.Height));
            y += child.DesiredSize.Height;
        }

        return new Size(width, finalSize.Height);
    }

    private static void OnLayoutChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((FixedColumnPanel)sender).InvalidateMeasure();
}

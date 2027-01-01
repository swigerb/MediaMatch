using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation.Collections;

namespace MediaMatch.App.Styles;

/// <summary>
/// Shades every other row of a list that uses <c>GridRowListViewItemStyle</c>, so a row can be
/// followed across a wide window.
/// </summary>
public static class GridRows
{
    /// <summary>Identifies the brush painted behind every other row.</summary>
    public static readonly DependencyProperty AlternateBackgroundProperty =
        DependencyProperty.RegisterAttached(
            "AlternateBackground",
            typeof(Brush),
            typeof(GridRows),
            new PropertyMetadata(null, OnAlternateBackgroundChanged));

    // Inserting or removing a row shifts the rows after it, so the realized rows are shaded again.
    private static readonly DependencyProperty ItemsChangedHandlerProperty =
        DependencyProperty.RegisterAttached(
            "ItemsChangedHandler",
            typeof(object),
            typeof(GridRows),
            new PropertyMetadata(null));

    public static Brush? GetAlternateBackground(ListViewBase list) =>
        (Brush?)list.GetValue(AlternateBackgroundProperty);

    public static void SetAlternateBackground(ListViewBase list, Brush? value) =>
        list.SetValue(AlternateBackgroundProperty, value);

    private static void OnAlternateBackgroundChanged(
        DependencyObject element,
        DependencyPropertyChangedEventArgs args)
    {
        if (element is not ListViewBase list)
            return;

        list.ContainerContentChanging -= List_ContainerContentChanging;
        if (list.GetValue(ItemsChangedHandlerProperty) is VectorChangedEventHandler<object> previous)
        {
            list.Items.VectorChanged -= previous;
            list.ClearValue(ItemsChangedHandlerProperty);
        }

        if (args.NewValue is Brush)
        {
            list.ContainerContentChanging += List_ContainerContentChanging;
            VectorChangedEventHandler<object> handler = (items, change) =>
            {
                // A row added at the end leaves the others where they were.
                if (change.CollectionChange == CollectionChange.ItemInserted &&
                    change.Index == items.Count - 1)
                {
                    return;
                }

                // Let the list renumber its rows first.
                list.DispatcherQueue.TryEnqueue(() => ShadeRealizedRows(list));
            };
            list.Items.VectorChanged += handler;
            list.SetValue(ItemsChangedHandlerProperty, handler);
        }

        ShadeRealizedRows(list);
    }

    private static void List_ContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            Shade(args.ItemContainer, null, -1);
            return;
        }

        Shade(args.ItemContainer, GetAlternateBackground(sender), args.ItemIndex);
    }

    private static void ShadeRealizedRows(ListViewBase list)
    {
        if (list.ItemsPanelRoot is not { } panel)
            return;

        var brush = GetAlternateBackground(list);
        foreach (var child in panel.Children)
        {
            if (child is SelectorItem container)
                Shade(container, brush, list.IndexFromContainer(container));
        }
    }

    // WinUI's list item presenter does not draw the item's own Background, so the row template's
    // root element is shaded instead. That root's Background belongs to this behavior.
    private static void Shade(SelectorItem? container, Brush? brush, int index)
    {
        var shade = brush is not null && index >= 0 && index % 2 == 1 ? brush : null;
        switch (container?.ContentTemplateRoot)
        {
            case Panel row:
                Apply(row, Panel.BackgroundProperty, shade);
                break;
            case Border row:
                Apply(row, Border.BackgroundProperty, shade);
                break;
            case Control row:
                Apply(row, Control.BackgroundProperty, shade);
                break;
        }
    }

    private static void Apply(DependencyObject row, DependencyProperty property, Brush? shade)
    {
        if (shade is null)
            row.ClearValue(property);
        else
            row.SetValue(property, shade);
    }
}

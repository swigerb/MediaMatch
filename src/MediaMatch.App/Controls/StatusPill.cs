using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Controls;

/// <summary>
/// Inline status capsule that uses the InfoBar severity colors. The template lives in the
/// hosting page so its <c>ThemeResource</c> setters follow light, dark and contrast themes.
/// </summary>
public sealed partial class StatusPill : ContentControl
{
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone),
        typeof(object),
        typeof(StatusPill),
        new PropertyMetadata(ProviderStatusTone.None, OnToneChanged));

    public StatusPill() => IsTabStop = false;

    public ProviderStatusTone Tone
    {
        get => (ProviderStatusTone)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        ApplyTone();
    }

    private static void OnToneChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((StatusPill)sender).ApplyTone();

    private void ApplyTone() => VisualStateManager.GoToState(this, Tone.ToString(), false);
}

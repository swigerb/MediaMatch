using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace MediaMatch.App.Controls;

/// <summary>
/// Shows a large poster and the details of one match. <see cref="MediaPreviewHost"/> opens it
/// beside a thumbnail; the card hides every field the provider did not return.
/// </summary>
public sealed partial class MediaPreviewCard : UserControl
{
    /// <summary>The card's width when the window has room for it.</summary>
    public const double PreferredWidth = 360;

    private const int MaximumCachedPosters = 24;
    private static readonly Dictionary<string, ImageSource> _posters = new(StringComparer.Ordinal);

    private MediaPreviewInfo? _preview;

    public MediaPreviewCard()
    {
        InitializeComponent();
        NoPosterText.Text = UiText.Get("MediaPreviewNoPoster");
    }

    /// <summary>Gets or sets the match the card describes.</summary>
    public MediaPreviewInfo? Preview
    {
        get => _preview;
        set
        {
            if (Equals(_preview, value))
                return;
            _preview = value;
            Update(value);
        }
    }

    private void Update(MediaPreviewInfo? preview)
    {
        TitleText.Text = preview?.Title ?? string.Empty;
        SubtitleText.Text = preview?.Subtitle ?? string.Empty;
        SubtitleText.Visibility = preview?.HasSubtitle == true ? Visibility.Visible : Visibility.Collapsed;
        DetailsList.ItemsSource = preview?.Details;
        OverviewText.Text = preview?.Overview?.Trim() ?? string.Empty;
        OverviewText.Visibility = preview?.HasOverview == true ? Visibility.Visible : Visibility.Collapsed;
        PlaceholderGlyph.Glyph = preview?.Glyph ?? "\uE714";
        PosterImage.Source = PosterSource(preview?.PosterUrl);
        NoPosterText.Visibility = PosterImage.Source is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PosterImage_ImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (_preview?.PosterUrl is { } url)
            _posters.Remove(url);
        PosterImage.Source = null;
        NoPosterText.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Loads a poster at the card's size only when a card opens, and keeps the last few so
    /// pointing at the same row again shows it at once.
    /// </summary>
    private static ImageSource? PosterSource(string? posterUrl)
    {
        if (!ThumbnailUriPolicy.TryCreateHttpUri(posterUrl, out var uri))
            return null;
        if (_posters.TryGetValue(posterUrl!, out var cached))
            return cached;

        if (_posters.Count >= MaximumCachedPosters)
            _posters.Clear();
        return _posters[posterUrl!] = new BitmapImage
        {
            // A 2:3 poster this high fills the 120 x 180 frame.
            DecodePixelType = DecodePixelType.Logical,
            DecodePixelHeight = 180,
            UriSource = uri
        };
    }
}

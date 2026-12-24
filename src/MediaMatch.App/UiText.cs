using System.Globalization;
#if MEDIAMATH_TESTS
using System.Xml.Linq;
#else
using Microsoft.Windows.ApplicationModel.Resources;
#endif

namespace MediaMatch.App;

internal static class UiText
{
#if MEDIAMATH_TESTS
    // The linked view models run without WinRT. Use the actual English resource values.
    private static readonly Dictionary<string, string> Strings = LoadEnglish();

    private static Dictionary<string, string> LoadEnglish()
    {
        using var stream = typeof(UiText).Assembly.GetManifestResourceStream("MediaMatch.Resources.resw")
            ?? throw new InvalidOperationException("Missing English test resources.");
        return XDocument.Load(stream).Root!.Elements("data").ToDictionary(
            item => (string)item.Attribute("name")!, item => item.Element("value")!.Value);
    }

    public static string Get(string key) => Strings[key];
#else
#if MEDIAMATCH_UNPACKAGED
    private const string ResourceFileName = "MediaMatch.App.pri";
#else
    private const string ResourceFileName = "resources.pri";
#endif

    private static readonly Lazy<ResourceMap> Strings = new(() => new ResourceManager(
        Path.Combine(AppContext.BaseDirectory, ResourceFileName)).MainResourceMap.GetSubtree("Resources"));

    public static string Get(string key) => Strings.Value.GetValue(key).ValueAsString;
#endif

    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);
}

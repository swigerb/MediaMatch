using System.Xml;
using System.Xml.Linq;

namespace MediaMatch.Infrastructure.Providers;

internal static class SafeXmlParser
{
    public static XDocument Load(string path)
    {
        using var reader = XmlReader.Create(path, CreateSettings());
        return XDocument.Load(reader);
    }

    public static XDocument Parse(string xml)
    {
        using var textReader = new StringReader(xml);
        using var reader = XmlReader.Create(textReader, CreateSettings());
        return XDocument.Load(reader);
    }

    private static XmlReaderSettings CreateSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null
    };
}

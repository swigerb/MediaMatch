using System.Globalization;
using System.Text;

namespace MediaMatch.Application.MissingEpisodes;

/// <summary>Formats a report for a spreadsheet.</summary>
public static class MissingEpisodesExport
{
    /// <summary>Lists one missing episode in each row.</summary>
    public static string ToCsv(MissingEpisodesReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var builder = new StringBuilder("show,season,episode,absolute,title,airDate,wholeSeason\r\n");
        foreach (var show in report.Shows)
        {
            foreach (var season in show.Seasons)
            {
                foreach (var episode in season.Episodes)
                {
                    builder
                        .Append(Escape(show.Name)).Append(',')
                        .Append(season.Season.ToString(CultureInfo.InvariantCulture)).Append(',')
                        .Append(episode.EpisodeNumber.ToString(CultureInfo.InvariantCulture)).Append(',')
                        .Append(episode.AbsoluteNumber?.ToString(CultureInfo.InvariantCulture)).Append(',')
                        .Append(Escape(episode.Title)).Append(',')
                        .Append(episode.AirDate?.ToString()).Append(',')
                        .Append(season.IsWholeSeason ? "true" : "false").Append("\r\n");
                }
            }
        }

        return builder.ToString();
    }

    private static string Escape(string value)
    {
        // Neutralize spreadsheet formula injection before applying RFC 4180 quoting.
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;
    }
}

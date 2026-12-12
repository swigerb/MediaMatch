using System.Text.RegularExpressions;

namespace MediaMatch.Application.Services;

internal static partial class DestinationPathSafety
{
    private static readonly char[] InvalidSegmentCharacters =
        ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    [GeneratedRegex(
        @"^(?:(?:CON|PRN|AUX|NUL)|(?:COM|LPT)[1-9])(?:\..*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedDeviceName();

    public static string SanitizeMetadataSegment(string value)
    {
        var chars = value.Select(ch =>
            ch < 32 || InvalidSegmentCharacters.Contains(ch) ? '-' : ch).ToArray();

        return new string(chars).TrimEnd(' ', '.');
    }

    public static bool TryCreateDestination(
        string outputRoot,
        string relativeName,
        out string destination,
        out string error)
    {
        destination = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(outputRoot))
        {
            error = "Output root is required.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(relativeName))
        {
            error = "Pattern produced an empty destination.";
            return false;
        }

        if (Path.IsPathRooted(relativeName))
        {
            destination = relativeName;
            error = "Destination must be relative to the output root.";
            return false;
        }

        if (HasEmptyPathSegment(relativeName))
        {
            error = "Destination contains an empty path segment.";
            return false;
        }

        var segments = relativeName.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.None);

        foreach (var segment in segments)
        {
            if (segment is "." or "..")
            {
                error = $"Destination contains a traversal segment '{segment}'.";
                return false;
            }

            if (segment.EndsWith(' ') || segment.EndsWith('.'))
            {
                error = $"Destination segment '{segment}' ends with a dot or space.";
                return false;
            }

            if (ReservedDeviceName().IsMatch(segment))
            {
                error = $"Destination segment '{segment}' is a reserved device name.";
                return false;
            }

            if (segment.Any(ch => ch < 32 || InvalidSegmentCharacters.Contains(ch)))
            {
                error = $"Destination segment '{segment}' contains invalid characters.";
                return false;
            }
        }

        try
        {
            var root = Path.GetFullPath(outputRoot);
            destination = Path.GetFullPath(Path.Combine(root, relativeName));
            if (!IsContained(root, destination))
            {
                error = "Destination escapes the output root.";
                return false;
            }

            if (ContainsReparsePoint(root, destination))
            {
                error = "Destination traverses a symbolic link or reparse point.";
                return false;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"Destination path is invalid: {ex.Message}";
            return false;
        }

        return true;
    }

    public static bool TryValidateDestination(
        string outputRoot,
        string destination,
        out string error)
    {
        try
        {
            var root = Path.GetFullPath(outputRoot);
            var fullDestination = Path.GetFullPath(destination);
            if (!IsContained(root, fullDestination))
            {
                error = "Destination escapes the output root.";
                return false;
            }

            if (ContainsReparsePoint(root, fullDestination))
            {
                error = "Destination traverses a symbolic link or reparse point.";
                return false;
            }

            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"Destination path is invalid: {ex.Message}";
            return false;
        }
    }

    private static bool IsContained(string root, string destination)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var rootWithSeparator = root.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        return destination.StartsWith(rootWithSeparator, comparison);
    }

    private static bool HasEmptyPathSegment(string path)
    {
        var previousWasSeparator = false;
        foreach (var character in path)
        {
            var isSeparator = character is '/' or '\\';
            if (isSeparator && previousWasSeparator)
                return true;

            previousWasSeparator = isSeparator;
        }

        return path.Length > 0 && (path[0] is '/' or '\\' || path[^1] is '/' or '\\');
    }

    private static bool ContainsReparsePoint(string root, string destination)
    {
        if (Directory.Exists(root) &&
            (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            return true;

        var parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrEmpty(parent) || string.Equals(
            parent,
            root,
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal))
            return false;

        var relativeParent = Path.GetRelativePath(root, parent);
        var current = root;
        foreach (var segment in relativeParent.Split(
            Path.DirectorySeparatorChar,
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (Directory.Exists(current) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                return true;
        }

        return false;
    }
}

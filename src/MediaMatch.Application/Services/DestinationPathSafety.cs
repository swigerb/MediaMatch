using System.Text;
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
        => SanitizeMetadataSegment(value, out _);

    public static string SanitizeMetadataSegment(
        string value,
        out bool changedPathSemantics)
    {
        changedPathSemantics = false;
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var trimmedTrailingPathSyntax =
            value.EndsWith('.') ||
            value.EndsWith(' ');
        var containsPathSeparator =
            value.Contains('/') ||
            value.Contains('\\');
        var sanitized = ReplaceInvalidCharacters(value).TrimEnd(' ', '.');
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            sanitized = "_";
            changedPathSemantics = true;
        }

        if (ReservedDeviceName().IsMatch(sanitized))
        {
            var extension = Path.GetExtension(sanitized);
            var stem = extension.Length == 0
                ? sanitized
                : sanitized[..^extension.Length];
            sanitized = stem + "-" + extension;
            changedPathSemantics = true;
        }

        changedPathSemantics |=
            trimmedTrailingPathSyntax ||
            containsPathSeparator;
        return sanitized;
    }

    // A title separator colon ("Dexter: Resurrection") is dropped so the name reads
    // "Dexter Resurrection"; any other colon ("12:30") becomes a dash.
    private static string ReplaceInvalidCharacters(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            var ch = value[index];
            if (ch == ':' &&
                (index == value.Length - 1 || char.IsWhiteSpace(value[index + 1])))
            {
                if (index < value.Length - 1 &&
                    builder.Length > 0 &&
                    char.IsWhiteSpace(builder[^1]))
                    builder.Length--;
                continue;
            }

            builder.Append(ch < 32 || InvalidSegmentCharacters.Contains(ch) ? '-' : ch);
        }

        return builder.ToString();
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
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(outputRoot))
        {
            error = "Output root is required.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(destination))
        {
            error = "Destination is required.";
            return false;
        }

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

            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"Destination path is invalid: {ex.Message}";
            return false;
        }
    }

    public static bool PathsReferToSameLocation(string left, string right)
    {
        var leftFull = Path.GetFullPath(left);
        var rightFull = Path.GetFullPath(right);
        if (PathsAreOrdinallyIdentical(leftFull, rightFull))
            return true;

        if (!string.Equals(leftFull, rightFull, StringComparison.OrdinalIgnoreCase))
            return false;

        var existingAncestor = Path.GetDirectoryName(leftFull);
        while (!string.IsNullOrEmpty(existingAncestor) && !Directory.Exists(existingAncestor))
            existingAncestor = Path.GetDirectoryName(existingAncestor);

        return !UsesCaseSensitiveNames(existingAncestor);
    }

    public static bool PathsAreOrdinallyIdentical(string left, string right) =>
        string.Equals(
            Path.GetFullPath(left),
            Path.GetFullPath(right),
            StringComparison.Ordinal);

    public static bool FileExistsWithOrdinalPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            return false;

        try
        {
            return Directory
                .EnumerateFiles(directory)
                .Any(candidate =>
                    string.Equals(
                        Path.GetFullPath(candidate),
                        fullPath,
                        StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsContained(string root, string destination)
    {
        var normalizedRoot = root.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        if (destination.Length <= normalizedRoot.Length + 1)
            return false;

        var separator = destination[normalizedRoot.Length];
        if (separator != Path.DirectorySeparatorChar &&
            separator != Path.AltDirectorySeparatorChar)
            return false;

        var destinationRoot = destination[..normalizedRoot.Length];
        return PathsReferToSameLocation(normalizedRoot, destinationRoot);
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

    private static bool UsesCaseSensitiveNames(string? existingDirectory)
    {
        if (string.IsNullOrEmpty(existingDirectory))
            return !OperatingSystem.IsWindows();

        var normalized = Path.GetFullPath(existingDirectory);
        try
        {
            foreach (var child in Directory.EnumerateFileSystemEntries(normalized))
            {
                var childName = Path.GetFileName(child);
                var changedName = ToggleAsciiCase(childName);
                if (string.Equals(changedName, childName, StringComparison.Ordinal))
                    continue;

                var changedPath = Path.Combine(normalized, changedName);
                return !File.Exists(changedPath) && !Directory.Exists(changedPath);
            }
        }
        catch (Exception ex) when (ex is
            IOException or
            UnauthorizedAccessException)
        {
            // Fall back to probing the directory component itself.
        }

        var current = normalized;
        while (true)
        {
            var name = Path.GetFileName(current.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar));
            var parent = Path.GetDirectoryName(current);
            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(parent))
            {
                var changedName = ToggleAsciiCase(name);
                if (!string.Equals(changedName, name, StringComparison.Ordinal))
                    return !Directory.Exists(Path.Combine(parent, changedName));
            }

            if (string.IsNullOrEmpty(parent) ||
                string.Equals(parent, current, StringComparison.Ordinal))
                return !OperatingSystem.IsWindows();

            current = parent;
        }
    }

    private static string ToggleAsciiCase(string value)
    {
        var chars = value.ToCharArray();
        for (var index = 0; index < chars.Length; index++)
        {
            if (chars[index] is >= 'a' and <= 'z')
            {
                chars[index] = char.ToUpperInvariant(chars[index]);
                return new string(chars);
            }

            if (chars[index] is >= 'A' and <= 'Z')
            {
                chars[index] = char.ToLowerInvariant(chars[index]);
                return new string(chars);
            }
        }

        return value;
    }
}

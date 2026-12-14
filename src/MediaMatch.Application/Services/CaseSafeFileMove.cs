namespace MediaMatch.Application.Services;

/// <summary>
/// Moves case-only aliases through a same-directory temporary name because a
/// case-insensitive file system otherwise reports the destination as occupied.
/// </summary>
internal static class CaseSafeFileMove
{
    public static bool IsCaseOnlyRename(string source, string destination) =>
        !DestinationPathSafety.PathsAreOrdinallyIdentical(source, destination) &&
        DestinationPathSafety.PathsReferToSameLocation(source, destination);

    public static bool IsSameFile(
        IFileSystem fileSystem,
        string source,
        string destination)
    {
        if (DestinationPathSafety.PathsAreOrdinallyIdentical(source, destination))
            return true;

        if (!DestinationPathSafety.PathsReferToSameLocation(source, destination) ||
            !fileSystem.FileExists(source) ||
            !fileSystem.FileExists(destination))
            return false;

        var sourceIdentity = fileSystem.GetFileArtifactIdentity(source);
        var destinationIdentity = fileSystem.GetFileArtifactIdentity(destination);
        return sourceIdentity is not null &&
            destinationIdentity is not null &&
            sourceIdentity == destinationIdentity;
    }

    public static void Move(
        IFileSystem fileSystem,
        string source,
        string destination,
        Guid entryId)
    {
        if (!IsCaseOnlyRename(source, destination))
        {
            fileSystem.MoveFile(source, destination);
            return;
        }

        var temporaryPath = GetTemporaryPath(destination, entryId);
        if (fileSystem.FileExists(temporaryPath))
            throw new IOException(
                $"Cannot start case-only rename because temporary path is occupied: {temporaryPath}");

        fileSystem.MoveFile(source, temporaryPath);
        try
        {
            fileSystem.MoveFile(temporaryPath, destination);
        }
        catch (Exception secondStepException)
        {
            if (!fileSystem.FileExists(temporaryPath) &&
                fileSystem.FileExists(destination))
                return;

            Exception? restorationException = null;
            try
            {
                if (fileSystem.FileExists(temporaryPath))
                    fileSystem.MoveFile(temporaryPath, source);
            }
            catch (Exception ex)
            {
                restorationException = ex;
            }

            if (!fileSystem.FileExists(temporaryPath) &&
                fileSystem.FileExists(source))
            {
                throw new IOException(
                    "Case-only rename failed; the original name was restored.",
                    secondStepException);
            }

            if (restorationException is not null ||
                fileSystem.FileExists(temporaryPath))
            {
                throw new CaseOnlyMoveRecoveryException(
                    temporaryPath,
                    $"Case-only rename failed and the file could not be located safely. " +
                    $"Temporary path '{temporaryPath}' may remain.",
                    new AggregateException(
                        secondStepException,
                        restorationException ??
                            new IOException("Temporary file remained after restoration.")));
            }

            throw new IOException(
                "Case-only rename failed and the file could not be located safely.",
                secondStepException);
        }
    }

    public static string GetTemporaryPath(string destination, Guid entryId)
    {
        var directory =
            Path.GetDirectoryName(destination) ?? Directory.GetCurrentDirectory();
        var token = entryId == Guid.Empty ? Guid.NewGuid() : entryId;
        return Path.Combine(
            directory,
            $".mediamatch-case-rename-{token:N}.tmp");
    }
}

internal sealed class CaseOnlyMoveRecoveryException(
    string temporaryPath,
    string message,
    Exception innerException) : IOException(message, innerException)
{
    public string TemporaryPath { get; } = temporaryPath;
}

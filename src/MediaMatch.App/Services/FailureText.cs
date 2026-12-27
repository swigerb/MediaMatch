using System.Globalization;
using System.Net.Http;
using System.Text.RegularExpressions;
using MediaMatch.Application.Services;

namespace MediaMatch.App.Services;

/// <summary>
/// Describes a failure in the app's language. Exception messages from .NET and the shared
/// services are English and can name command-line options, so they don't belong in the window.
/// </summary>
internal static partial class FailureText
{
    private const string LocalizedKey = "MediaMatch.LocalizedMessage";
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);
    private const int DiskFull = unchecked((int)0x80070070);

    private static readonly HashSet<string> TranslatedLanguages =
        new(StringComparer.OrdinalIgnoreCase) { "de", "es", "fr", "ja" };

    /// <summary>Marks an exception whose message already comes from the app's resources.</summary>
    public static TException Localized<TException>(this TException exception)
        where TException : Exception
    {
        exception.Data[LocalizedKey] = true;
        return exception;
    }

    /// <summary>Returns a complete, translated description without command-line guidance.</summary>
    public static string Describe(Exception exception) =>
        Describe(exception, TranslatedLanguages.Contains(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName));

    internal static string Describe(Exception exception, bool isTranslated)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception.Data.Contains(LocalizedKey))
            return exception.Message;

        return exception switch
        {
            RenameTargetException target => DescribeTarget(target),
            HttpRequestException { StatusCode: { } status } => UiText.Format("FailureServiceStatus", (int)status),
            HttpRequestException or HttpIOException or TimeoutException => UiText.Get("FailureServiceUnavailable"),
            UnauthorizedAccessException => UiText.Get("FailureAccessDenied"),
            FileNotFoundException or DirectoryNotFoundException => UiText.Get("FailureNotFound"),
            PathTooLongException => UiText.Get("FailurePathTooLong"),
            IOException { HResult: SharingViolation or LockViolation } => UiText.Get("FailureFileInUse"),
            IOException { HResult: DiskFull } => UiText.Get("FailureDiskFull"),
            _ when !isTranslated && !CommandLineOption().IsMatch(exception.Message) => exception.Message,
            IOException => UiText.Get("FailureFileOperation"),
            _ => UiText.Get("FailureUnexpected")
        };
    }

    private static string DescribeTarget(RenameTargetException exception) => exception.Problem switch
    {
        RenameTargetProblem.OutputIsFile => UiText.Format("FailureOutputIsFile", exception.ProblemPath),
        RenameTargetProblem.InvalidOutput => UiText.Format("FailureOutputInvalid", exception.ProblemPath),
        RenameTargetProblem.DifferentVolumes => UiText.Get("FailureDifferentVolumes"),
        _ => UiText.Format("HomeCannotDetermineFolder", exception.ProblemPath)
    };

    [GeneratedRegex(@"(^|[\s('""])--[a-z]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CommandLineOption();
}

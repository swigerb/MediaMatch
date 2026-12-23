using MediaMatch.Core.Services;

namespace MediaMatch.Infrastructure.Http;

public static class SensitiveDataRedactor
{
    public static string RedactUrl(string value) => SensitiveText.RedactUrl(value);

    public static string RedactText(string value) => SensitiveText.RedactText(value);

    public static Exception RedactException(Exception exception) => SensitiveText.RedactException(exception);
}

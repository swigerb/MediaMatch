namespace MediaMatch.Core.Configuration;

public interface IMetadataRequestContext
{
    string? Language { get; }

    IDisposable BeginLanguage(string language);
}

public interface IInvocationSettingsContext
{
    AppSettings? Settings { get; }

    IDisposable BeginSettings(AppSettings settings);
}

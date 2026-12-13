namespace MediaMatch.Core.Configuration;

public interface IMetadataRequestContext
{
    string? Language { get; }

    IDisposable BeginLanguage(string language);
}

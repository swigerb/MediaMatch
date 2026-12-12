namespace MediaMatch.Core.Configuration;

/// <summary>Indicates that persisted settings could not be read or safely replaced.</summary>
public sealed class SettingsPersistenceException : IOException
{
    /// <summary>Initializes a new settings persistence exception.</summary>
    public SettingsPersistenceException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new settings persistence exception.</summary>
    public SettingsPersistenceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

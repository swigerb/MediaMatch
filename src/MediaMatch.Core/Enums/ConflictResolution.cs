namespace MediaMatch.Core.Enums;

/// <summary>Defines the explicit handling selected for an occupied destination.</summary>
public enum ConflictResolution
{
    /// <summary>Keep the conflict unresolved and require a user decision.</summary>
    Ask,

    /// <summary>Skip the reviewed unit without mutation.</summary>
    Skip,

    /// <summary>Use a deterministic, non-colliding numbered destination.</summary>
    AutoNumber,

    /// <summary>Displace the reviewed existing file before applying the plan.</summary>
    Replace
}

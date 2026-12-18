namespace MediaMatch.Core.Services;

/// <summary>Compares paths using file-system identity rather than path spelling.</summary>
public interface IFileIdentityProvider
{
    /// <summary>
    /// Returns whether the existing files have the same identity, or <see langword="null"/>
    /// when either identity could not be obtained.
    /// </summary>
    /// <remarks>Implementations must not throw.</remarks>
    bool? AreSameFile(string left, string right);
}

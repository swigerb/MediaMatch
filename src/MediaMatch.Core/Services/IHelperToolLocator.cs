using MediaMatch.Core.Configuration;

namespace MediaMatch.Core.Services;

/// <summary>A program that Media Match starts to do part of its work.</summary>
public enum HelperTool
{
    /// <summary>Reads stream details from media files.</summary>
    Ffprobe,

    /// <summary>Extracts thumbnails from videos.</summary>
    Ffmpeg,

    /// <summary>Creates sound fingerprints of songs. Part of Chromaprint.</summary>
    Fpcalc,

    /// <summary>Runs custom scripts: Windows PowerShell on Windows, bash elsewhere.</summary>
    ScriptShell
}

/// <summary>Finds helper tools and always returns a full path.</summary>
public interface IHelperToolLocator
{
    /// <summary>
    /// Returns the full path of the tool: the user's choice when one is set, otherwise the first match on
    /// the search path or in a standard install folder.
    /// </summary>
    /// <returns>
    /// The full path, or <see langword="null"/> when the tool isn't installed or the user's choice can't be used.
    /// </returns>
    string? Find(HelperTool tool);

    /// <summary>Uses newly saved tool choices for every later lookup.</summary>
    void Apply(HelperToolSettings settings);
}

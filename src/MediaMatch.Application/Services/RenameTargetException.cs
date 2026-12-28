namespace MediaMatch.Application.Services;

/// <summary>Identifies why the files of one rename have no usable destination folder.</summary>
public enum RenameTargetProblem
{
    /// <summary>The configured output folder is an existing file.</summary>
    OutputIsFile,

    /// <summary>The configured output folder is not a valid path.</summary>
    InvalidOutput,

    /// <summary>The folder of a source file cannot be determined.</summary>
    NoSourceFolder,

    /// <summary>Files renamed in place are on different volumes.</summary>
    DifferentVolumes
}

/// <summary>
/// Reports a destination problem. The message is for the command line; graphical hosts describe
/// <see cref="Problem"/> and <see cref="ProblemPath"/> in the user's language.
/// </summary>
public sealed class RenameTargetException : InvalidOperationException
{
    /// <summary>Initializes a destination problem.</summary>
    public RenameTargetException(
        RenameTargetProblem problem,
        string message,
        string? problemPath = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Problem = problem;
        ProblemPath = problemPath;
    }

    /// <summary>Gets the kind of problem.</summary>
    public RenameTargetProblem Problem { get; }

    /// <summary>Gets the file or folder that caused it, when one did.</summary>
    public string? ProblemPath { get; }
}

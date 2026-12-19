using System.Diagnostics;

namespace MediaMatch.ShellExtension;

/// <summary>
/// Entry point for the MediaMatch shell extension.
/// Handles installation commands and dispatches Explorer selections to the CLI.
/// </summary>
public static class Program
{
    /// <summary>Runs a shell extension command.</summary>
    public static int Main(string[] args) => Run(args, ShellSettings.Load());

    internal static int Run(string[] args, ShellSettings settings)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 1;
        }

        var command = args[0].ToLowerInvariant();

        return command switch
        {
            "install" => HandleInstall(settings),
            "uninstall" => HandleUninstall(),
            "rename" => HandleCliCommand("rename", args[1..], settings, dryRun: true),
            "match" => HandleCliCommand("match", args[1..], settings, dryRun: false),
            "organize" => HandleOrganize(args[1..], settings),
            "preset" => HandlePreset(args[1..], settings),
            _ => HandleUnknown(command)
        };
    }

    private static int HandleInstall(ShellSettings settings)
    {
        try
        {
            var cliPath = ResolveCliPath(settings.CliPath);
            if (!File.Exists(cliPath))
                throw new FileNotFoundException("MediaMatch CLI was not found beside the shell extension.", cliPath);

            RegistryManager.Install(cliPath, settings.Presets);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Install failed: {ex.Message}");
            return 1;
        }
    }

    private static int HandleUninstall()
    {
        try
        {
            RegistryManager.Uninstall();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Uninstall failed: {ex.Message}");
            return 1;
        }
    }

    private static int HandleCliCommand(
        string cliCommand,
        string[] filePaths,
        ShellSettings settings,
        bool dryRun)
    {
        if (filePaths.Length == 0)
        {
            Console.Error.WriteLine("No files specified.");
            return 1;
        }

        return LaunchCli(
            ResolveCliPath(settings.CliPath),
            BuildCliArguments(cliCommand, filePaths, dryRun));
    }

    private static int HandlePreset(string[] args, ShellSettings settings)
    {
        string? presetName = null;
        var files = new List<string>();

        for (var index = 0; index < args.Length; index++)
        {
            if (args[index].Equals("--name", StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 >= args.Length)
                {
                    Console.Error.WriteLine("Preset name was not provided after --name.");
                    return 1;
                }

                presetName = args[++index];
            }
            else
            {
                files.Add(args[index]);
            }
        }

        if (string.IsNullOrWhiteSpace(presetName))
        {
            Console.Error.WriteLine("Preset name not specified. Use --name \"PresetName\".");
            return 1;
        }

        if (files.Count == 0)
        {
            Console.Error.WriteLine("No files specified.");
            return 1;
        }

        var preset = settings.Presets.FirstOrDefault(
            item => item.Name.Equals(presetName, StringComparison.OrdinalIgnoreCase));
        if (preset is null)
        {
            Console.Error.WriteLine($"Preset '{presetName}' not found.");
            return 1;
        }

        if (preset.PostActions.Count > 0)
        {
            Console.Error.WriteLine(
                "Preset is running in preview-only mode; configured post-actions are not executed.");
        }

        return LaunchCli(
            ResolveCliPath(settings.CliPath),
            BuildPresetArguments(preset, files));
    }

    private static int HandleOrganize(string[] filePaths, ShellSettings settings)
    {
        if (!TryBuildOrganizeArguments(settings, filePaths, out var arguments, out var error))
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        return LaunchCli(ResolveCliPath(settings.CliPath), arguments);
    }

    internal static IReadOnlyList<string> BuildCliArguments(
        string command,
        IEnumerable<string> paths,
        bool dryRun)
    {
        var arguments = new List<string> { command };
        AddPaths(arguments, paths);
        if (dryRun && command.Equals("rename", StringComparison.OrdinalIgnoreCase))
            arguments.Add("--dry-run");
        return arguments;
    }

    internal static IReadOnlyList<string> BuildPresetArguments(
        PresetDefinition preset,
        IEnumerable<string> paths)
    {
        var arguments = new List<string> { "rename" };
        AddPaths(arguments, paths);
        if (!string.IsNullOrWhiteSpace(preset.RenamePattern))
        {
            arguments.Add("--pattern");
            arguments.Add(preset.RenamePattern);
        }

        if (!string.IsNullOrWhiteSpace(preset.OutputFolder))
        {
            arguments.Add("--output");
            arguments.Add(preset.OutputFolder);
        }

        if (preset.InPlace && !string.IsNullOrWhiteSpace(preset.Name))
        {
            arguments.Add("--preset");
            arguments.Add(preset.Name);
        }

        arguments.Add("--dry-run");

        return arguments;
    }

    internal static bool TryBuildOrganizeArguments(
        ShellSettings settings,
        IEnumerable<string> paths,
        out IReadOnlyList<string> arguments,
        out string error)
    {
        var inputPaths = paths.ToArray();
        if (inputPaths.Length == 0)
        {
            arguments = Array.Empty<string>();
            error = "No files specified.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(settings.LibraryRoot))
        {
            arguments = Array.Empty<string>();
            error = "Organize requires a configured LibraryRoot; no files were modified.";
            return false;
        }

        if (settings.LibraryRoot.IndexOfAny(['\0', '\r', '\n']) >= 0)
        {
            arguments = Array.Empty<string>();
            error = "Organize LibraryRoot is invalid; no files were modified.";
            return false;
        }

        if (!Path.IsPathRooted(settings.LibraryRoot))
        {
            arguments = Array.Empty<string>();
            error = "Organize LibraryRoot must be an absolute path; no files were modified.";
            return false;
        }

        string outputRoot;
        try
        {
            outputRoot = Path.GetFullPath(settings.LibraryRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            arguments = Array.Empty<string>();
            error = "Organize LibraryRoot is invalid; no files were modified.";
            return false;
        }

        var values = new List<string> { "rename" };
        AddPaths(values, inputPaths);
        values.Add("--output");
        values.Add(outputRoot);
        values.Add("--dry-run");
        arguments = values;
        error = string.Empty;
        return true;
    }

    internal static string ResolveCliPath(string configured, string? installDirectory = null)
    {
        var root = Path.GetFullPath(installDirectory ?? AppContext.BaseDirectory);
        var candidate = Path.IsPathRooted(configured)
            ? Path.GetFullPath(configured)
            : Path.GetFullPath(Path.Combine(root, configured));

        if (File.Exists(candidate))
            return candidate;

        var sibling = Path.Combine(root, "MediaMatch.CLI.exe");
        return File.Exists(sibling) ? sibling : candidate;
    }

    internal static int LaunchCli(string cliPath, IReadOnlyList<string> arguments)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = cliPath,
                WorkingDirectory = Path.GetDirectoryName(cliPath) ?? AppContext.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = false
            };
            foreach (var argument in arguments)
                startInfo.ArgumentList.Add(argument);

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                Console.Error.WriteLine("Failed to start MediaMatch CLI.");
                return 1;
            }

            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to launch CLI '{cliPath}': {ex.Message}");
            return 1;
        }
    }

    private static void AddPaths(ICollection<string> arguments, IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            arguments.Add("--path");
            arguments.Add(path);
        }
    }

    private static int HandleUnknown(string command)
    {
        Console.Error.WriteLine($"Unknown command: {command}");
        PrintUsage();
        return 1;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("MediaMatch Shell Extension");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  MediaMatch.ShellExtension.exe install");
        Console.WriteLine("  MediaMatch.ShellExtension.exe uninstall");
        Console.WriteLine("  MediaMatch.ShellExtension.exe rename <files...>");
        Console.WriteLine("  MediaMatch.ShellExtension.exe match <files...>");
        Console.WriteLine("  MediaMatch.ShellExtension.exe organize <files...>");
        Console.WriteLine("  MediaMatch.ShellExtension.exe preset --name \"Name\" <files...>");
    }
}

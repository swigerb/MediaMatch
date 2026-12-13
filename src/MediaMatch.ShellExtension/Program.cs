using System.Diagnostics;

namespace MediaMatch.ShellExtension;

/// <summary>
/// Entry point for the MediaMatch shell extension.
/// Handles installation commands and dispatches Explorer selections to the CLI.
/// </summary>
public static class Program
{
    /// <summary>Runs a shell extension command.</summary>
    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 1;
        }

        var command = args[0].ToLowerInvariant();
        var settings = ShellSettings.Load();

        return command switch
        {
            "install" => HandleInstall(settings),
            "uninstall" => HandleUninstall(),
            "rename" => HandleCliCommand("rename", args[1..], settings, dryRun: true),
            "match" => HandleCliCommand("match", args[1..], settings, dryRun: false),
            "organize" => HandleCliCommand("rename", args[1..], settings, dryRun: false),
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

        return LaunchCli(
            ResolveCliPath(settings.CliPath),
            BuildPresetArguments(preset, files));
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

        if (preset.PostActions.Count > 0)
        {
            arguments.Add("--apply");
            arguments.Add(string.Join(',', preset.PostActions));
        }

        return arguments;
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

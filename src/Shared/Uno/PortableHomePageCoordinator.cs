using MediaMatch.Application.Detection;
using MediaMatch.Application.Services;
#if MEDIAMATCH_UNO_LINUX || MEDIAMATCH_UNO_MACOS
using MediaMatch.Commands;
using System.Text.Json;
#endif
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Services;
using Microsoft.Extensions.DependencyInjection;
#if DEBUG && __DESKTOP__
using Windows.Storage.Pickers;
#endif

namespace MediaMatch.Uno;

internal sealed class PortableHomePageCoordinator
{
    private readonly IRenamePreviewService _previewService;
    private readonly ISettingsRepository _settingsRepository;
    private readonly MediaDetector _mediaDetector;
    private readonly ProductionWorkflowSettings _workflowSettings;

    public PortableHomePageCoordinator(
        IRenamePreviewService previewService,
        ISettingsRepository settingsRepository,
        ProductionWorkflowSettings? workflowSettings = null)
    {
        _previewService = previewService;
        _settingsRepository = settingsRepository;
        _mediaDetector = new MediaDetector();
        _workflowSettings = workflowSettings ?? new ProductionWorkflowSettings(_mediaDetector);
    }

    public async Task<IReadOnlyList<string>> PreviewAsync(
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken = default)
    {
        if (paths.Count == 0)
            return [];

        var settings = await _settingsRepository.LoadAsync(cancellationToken);
        var previews = new List<string>(paths.Count);
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pattern = _workflowSettings.SelectRenamePattern(settings, path);
            var outputRoot = GetOutputRoot(settings, path);
            var plan = await _previewService.PreviewPlanAsync(
                [path],
                pattern,
                outputRoot,
                RenameAction.Test,
                cancellationToken);
            var result = plan.Items.FirstOrDefault(
                item => string.Equals(
                    item.OriginalPath,
                    path,
                    OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase
                        : StringComparison.Ordinal))
                ?? plan.Items.FirstOrDefault();

            previews.Add(
                result is { Success: true, NewPath: not null }
                    ? Path.GetFileName(result.NewPath)
                    : result?.Warnings.FirstOrDefault() ?? "No match.");
        }

        return previews;
    }

    private string GetOutputRoot(AppSettings settings, string path)
    {
        var configuredRoot = _mediaDetector.DetectMediaType(path) == MediaType.Movie
            ? settings.OutputFolders.MoviesRoot
            : settings.OutputFolders.SeriesRoot;
        var outputRoot = !string.IsNullOrWhiteSpace(configuredRoot)
            ? configuredRoot
            : Path.GetDirectoryName(Path.GetFullPath(path)) ?? Directory.GetCurrentDirectory();

        return Path.GetFullPath(outputRoot);
    }

    public static bool IsRuntimeSmokeEnabled =>
        string.Equals(
            Environment.GetEnvironmentVariable("MEDIAMATCH_RUNTIME_SMOKE"),
            "1",
            StringComparison.Ordinal);

    public static async Task RunRuntimeSmokeAsync(
        IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "MediaMatch",
            "runtime-smoke",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(root);
        try
        {
            var filePath = Path.Combine(root, "Smoke.Sample.2026.mkv");
            await File.WriteAllTextAsync(filePath, string.Empty, cancellationToken);

            var coordinator = new PortableHomePageCoordinator(
                services.GetRequiredService<IRenamePreviewService>(),
                services.GetRequiredService<ISettingsRepository>());
            var results = await coordinator.PreviewAsync([filePath], cancellationToken);

            if (results.Count != 1 || string.IsNullOrWhiteSpace(results[0]))
                throw new InvalidOperationException("Runtime preview smoke test returned no usable result.");

#if MEDIAMATCH_UNO_LINUX || MEDIAMATCH_UNO_MACOS
            var commandLine = services.GetRequiredService<MediaMatchCommandLine>();
            var interaction = new RuntimeSmokeInteraction();
            var helpOutput = new RuntimeSmokeConsoleOutput();
            var helpExitCode = await commandLine.InvokeAsync(
                ["--help"],
                helpOutput,
                interaction,
                root,
                cancellationToken);
            if (helpExitCode != MediaMatchExitCodes.Success ||
                !helpOutput.Events
                    .OfType<CommandMessageEvent>()
                    .Any(message => message.Message.Contains(
                        "rename",
                        StringComparison.Ordinal)))
            {
                throw new InvalidOperationException(
                    "The in-process command host did not render help successfully.");
            }

            var input = Path.Combine(root, "empty-command-input");
            Directory.CreateDirectory(input);
            var renameOutput = new RuntimeSmokeConsoleOutput();
            var renameExitCode = await commandLine.InvokeAsync(
                ["rename", input, "--format", "json", "--dry-run"],
                renameOutput,
                interaction,
                root,
                cancellationToken);
            var result = renameOutput.Events
                .OfType<CommandResultEvent>()
                .Select(outputEvent => outputEvent.Result)
                .SingleOrDefault();
            if (renameExitCode != MediaMatchExitCodes.Success ||
                result is null ||
                result.ExitCode != MediaMatchExitCodes.Success)
            {
                throw new InvalidOperationException(
                    $"The in-process rename dry run failed with exit code {renameExitCode}.");
            }

            var json = JsonSerializer.Serialize(new
            {
                result.Command,
                result.Status,
                result.ExitCode,
                result.Items,
                errors = result.EffectiveErrors,
                result.Message
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("command", out var command) ||
                command.GetString() != "rename" ||
                !document.RootElement.TryGetProperty("exitCode", out var exitCode) ||
                exitCode.GetInt32() != MediaMatchExitCodes.Success)
            {
                throw new InvalidOperationException(
                    "The in-process rename dry run did not produce the expected JSON envelope.");
            }

            Console.WriteLine(json);
            Console.WriteLine("MediaMatch runtime composition/preview and command smoke passed.");
#else
            Console.WriteLine("MediaMatch runtime composition/preview smoke passed.");
#endif
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

#if MEDIAMATCH_UNO_LINUX || MEDIAMATCH_UNO_MACOS
    private sealed class RuntimeSmokeConsoleOutput : IConsoleOutput
    {
        public List<CommandOutputEvent> Events { get; } = [];

        public ValueTask WriteAsync(
            CommandOutputEvent outputEvent,
            CancellationToken cancellationToken = default)
        {
            Events.Add(outputEvent);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RuntimeSmokeInteraction : ICommandInteraction
    {
        public Task<bool> ConfirmAsync(
            string prompt,
            bool defaultValue = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(defaultValue);

        public Task<string?> SelectAsync(
            string prompt,
            IReadOnlyList<CommandSelectionOption> options,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
    }
#endif

#if DEBUG && __DESKTOP__
    public static bool IsNativePickerSmokeEnabled =>
        string.Equals(
            Environment.GetEnvironmentVariable("MEDIAMATCH_NATIVE_PICKER_SMOKE"),
            "1",
            StringComparison.Ordinal);

    public static async Task RunNativePickerSmokeAsync(
        IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        var expectedFile = GetRequiredPath("MEDIAMATCH_NATIVE_PICKER_SMOKE_FILE");
        var expectedFolder = GetRequiredPath("MEDIAMATCH_NATIVE_PICKER_SMOKE_FOLDER");

        var filePicker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.ComputerFolder
        };
        filePicker.FileTypeFilter.Add("*");

        Console.WriteLine("MediaMatch native picker smoke requesting file.");
        var files = await filePicker.PickMultipleFilesAsync();
        var selectedFile = files.SingleOrDefault()?.Path
            ?? throw new InvalidOperationException(
                "Native file picker did not return exactly one path.");
        ValidateSelectedPath("file", selectedFile, expectedFile);

        var coordinator = new PortableHomePageCoordinator(
            services.GetRequiredService<IRenamePreviewService>(),
            services.GetRequiredService<ISettingsRepository>());
        var previews = await coordinator.PreviewAsync([selectedFile], cancellationToken);
        if (previews.Count != 1
            || string.IsNullOrWhiteSpace(previews[0])
            || previews[0].StartsWith("Preview failed:", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Native file picker selection did not produce a usable rename preview.");
        }

        Console.WriteLine($"MediaMatch native file picker preview passed: {previews[0]}");

        var folderPicker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.ComputerFolder
        };
        folderPicker.FileTypeFilter.Add("*");

        Console.WriteLine("MediaMatch native picker smoke requesting folder.");
        var folder = await folderPicker.PickSingleFolderAsync();
        var selectedFolder = folder?.Path
            ?? throw new InvalidOperationException("Native folder picker did not return a path.");
        ValidateSelectedPath("folder", selectedFolder, expectedFolder);

        Console.WriteLine("MediaMatch native file/folder picker smoke passed.");
    }

    private static string GetRequiredPath(string variable)
    {
        var path = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException($"{variable} is required for the native picker smoke.");

        return Path.GetFullPath(path);
    }

    private static void ValidateSelectedPath(string kind, string selected, string expected)
    {
        var normalizedSelected = Path.GetFullPath(selected);
        if (!string.Equals(normalizedSelected, expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Native {kind} picker returned '{normalizedSelected}' instead of '{expected}'.");
        }
    }
#endif
}

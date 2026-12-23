using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaMatch.Core.Configuration;

namespace MediaMatch.CLI.Tests.E2E;

internal sealed record CliRun(int ExitCode, string StandardOutput, string StandardError)
{
    public override string ToString() =>
        $"exit {ExitCode}{Environment.NewLine}stdout:{Environment.NewLine}{StandardOutput}" +
        $"{Environment.NewLine}stderr:{Environment.NewLine}{StandardError}";
}

/// <summary>
/// Runs the real CLI process against an isolated temp profile and media tree.
/// <para>
/// By default the process is <c>dotnet MediaMatch.CLI.dll</c> from this build. Set
/// <c>MEDIAMATCH_E2E_EXECUTABLE</c> to the absolute path of an extracted self-contained
/// <c>mediamatch</c> executable to run the same suite against a published binary.
/// </para>
/// <para>
/// Network access is blocked: every HTTP(S) proxy variable points at a loopback listener that
/// counts and immediately closes each connection, so offline commands can assert zero attempts.
/// </para>
/// </summary>
internal sealed partial class CliE2EHost : IDisposable
{
    public const string ExecutableVariable = "MEDIAMATCH_E2E_EXECUTABLE";

    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(90);
    private readonly TcpListener _proxy;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _acceptLoop;
    private int _networkAttempts;

    public CliE2EHost()
    {
        Root = Directory.CreateTempSubdirectory("MediaMatch_cli_e2e_").FullName;
        SettingsDirectory = Path.Combine(Root, "settings");
        LogDirectory = Path.Combine(Root, "logs");
        Media = Path.Combine(Root, "media");
        Library = Path.Combine(Root, "library");
        foreach (var directory in new[] { SettingsDirectory, LogDirectory, Media, Library })
            Directory.CreateDirectory(directory);
        _proxy = new TcpListener(IPAddress.Loopback, 0);
        _proxy.Start();
        _acceptLoop = AcceptLoopAsync();
    }

    public string Root { get; }

    public string SettingsDirectory { get; }

    public string LogDirectory { get; }

    public string Media { get; }

    public string Library { get; }

    public string AuditLogPath => Path.Combine(SettingsDirectory, "rename-audit.jsonl");

    /// <summary>Gets the number of outbound connections the CLI attempted through the blocking proxy.</summary>
    public int NetworkAttempts => Volatile.Read(ref _networkAttempts);

    /// <summary>Gets whether the suite runs a published executable instead of the build output.</summary>
    public static bool UsesPublishedExecutable =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ExecutableVariable));

    public Task<CliRun> RunAsync(params string[] arguments) => RunAsync(arguments, environment: null);

    public async Task<CliRun> RunAsync(
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment)
    {
        var executable = Environment.GetEnvironmentVariable(ExecutableVariable);
        var startInfo = new ProcessStartInfo
        {
            FileName = string.IsNullOrWhiteSpace(executable) ? "dotnet" : executable,
            WorkingDirectory = Root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };
        if (string.IsNullOrWhiteSpace(executable))
            startInfo.ArgumentList.Add(typeof(MediaMatch.CLI.Commands.MatchCommand).Assembly.Location);
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        foreach (var name in startInfo.Environment.Keys
                     .Where(name => name.StartsWith("MEDIAMATCH_", StringComparison.OrdinalIgnoreCase))
                     .ToArray())
        {
            startInfo.Environment.Remove(name);
        }

        startInfo.Environment["MEDIAMATCH_SETTINGS_DIR"] = SettingsDirectory;
        startInfo.Environment["MEDIAMATCH_LOG_DIR"] = LogDirectory;
        var proxy = $"http://127.0.0.1:{((IPEndPoint)_proxy.LocalEndpoint).Port}";
        foreach (var name in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" })
            startInfo.Environment[name] = proxy;
        startInfo.Environment["NO_PROXY"] = string.Empty;
        startInfo.Environment["no_proxy"] = string.Empty;
        if (environment is not null)
        {
            foreach (var (name, value) in environment)
                startInfo.Environment[name] = value;
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("The CLI process did not start.");
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(ProcessTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"mediamatch {string.Join(' ', arguments)} did not exit within {ProcessTimeout}.");
        }

        return new CliRun(process.ExitCode, await stdout, await stderr);
    }

    /// <summary>Creates a movie with an offline NFO identity so matching needs no network.</summary>
    public async Task<string> CreateMovieAsync(
        string fileName = "The.Matrix.1999.mkv",
        string title = "The Matrix",
        int year = 1999)
    {
        var path = Path.Combine(Media, fileName);
        await File.WriteAllTextAsync(path, $"synthetic media {fileName}");
        await File.WriteAllTextAsync(
            Path.ChangeExtension(path, ".nfo"),
            $"<movie><title>{title}</title><year>{year}</year></movie>");
        return path;
    }

    public Task WriteSettingsAsync(Action<AppSettings> configure)
    {
        var settings = new AppSettings();
        configure(settings);
        return File.WriteAllTextAsync(
            Path.Combine(SettingsDirectory, "settings.json"),
            JsonSerializer.Serialize(settings, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    /// <summary>Hashes every directory and file (path, length, SHA-256) below <paramref name="directory"/>.</summary>
    public static string TreeHash(string directory)
    {
        var builder = new StringBuilder();
        foreach (var entry in Directory
                     .EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories)
                     .Select(path => (Path: path, Relative: Path.GetRelativePath(directory, path).Replace('\\', '/')))
                     .OrderBy(entry => entry.Relative, StringComparer.Ordinal))
        {
            builder.Append(entry.Relative);
            if (File.Exists(entry.Path))
            {
                var bytes = File.ReadAllBytes(entry.Path);
                builder.Append('|').Append(bytes.Length).Append('|').Append(Convert.ToHexString(SHA256.HashData(bytes)));
            }
            else
            {
                builder.Append("/");
            }

            builder.Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>Replaces temp roots, GUIDs and separators so messages can be snapshotted.</summary>
    public string Normalize(string text)
    {
        var normalized = text.Replace('\\', '/');
        foreach (var root in RootSpellings())
            normalized = normalized.Replace(root, "<root>", StringComparison.OrdinalIgnoreCase);
        return GuidPattern().Replace(normalized, "<guid>");
    }

    public void Dispose()
    {
        _stop.Cancel();
        _proxy.Stop();
        try
        {
            _acceptLoop.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
        }

        _stop.Dispose();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private IEnumerable<string> RootSpellings()
    {
        var forward = Root.Replace('\\', '/');
        yield return forward;
        // macOS resolves /var to /private/var.
        if (forward.StartsWith("/var/", StringComparison.Ordinal))
            yield return "/private" + forward;
        var resolved = new DirectoryInfo(Root).ResolveLinkTarget(returnFinalTarget: true)?.FullName;
        if (resolved is not null)
            yield return resolved.Replace('\\', '/');
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var client = await _proxy.AcceptTcpClientAsync(_stop.Token);
                Interlocked.Increment(ref _networkAttempts);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                if (_stop.IsCancellationRequested)
                    return;
            }
        }
    }

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidPattern();
}

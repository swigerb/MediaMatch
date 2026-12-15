using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaMatch.Core.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Persistence;

/// <summary>
/// Stores encrypted credentials in a dedicated credentials.dat file.
/// The complete payload is encrypted, so neither keys nor values are readable.
/// </summary>
public sealed class FileSecureCredentialStore :
    ISecureCredentialStore,
    ICredentialRecoveryState
{
    private readonly ISettingsEncryption _encryption;
    private readonly ILogger<FileSecureCredentialStore> _logger;
    private readonly Action<string>? _onRecoveryWarning;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly string _directory;
    private readonly string _path;
    private const int ReadRetryCount = 3;
    private string? _credentialRecoveryArchivePath;

    public string? CredentialRecoveryArchivePath =>
        Volatile.Read(ref _credentialRecoveryArchivePath);

    public void ClearCredentialRecovery() =>
        Interlocked.Exchange(ref _credentialRecoveryArchivePath, null);

    public FileSecureCredentialStore(
        ISettingsEncryption encryption,
        string? directory = null,
        Action<string>? onRecoveryWarning = null)
        : this(
            encryption,
            directory,
            NullLogger<FileSecureCredentialStore>.Instance,
            onRecoveryWarning)
    {
    }

    public FileSecureCredentialStore(
        ISettingsEncryption encryption,
        string? directory,
        ILogger<FileSecureCredentialStore>? logger,
        Action<string>? onRecoveryWarning = null)
    {
        ArgumentNullException.ThrowIfNull(encryption);
        _encryption = encryption;
        _logger = logger ?? NullLogger<FileSecureCredentialStore>.Instance;
        _onRecoveryWarning = onRecoveryWarning;
        _directory = directory ??
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MediaMatch");
        _path = Path.Combine(_directory, "credentials.dat");
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, string>> LoadAsync(
        CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_path))
                return new Dictionary<string, string>(StringComparer.Ordinal);

            var cipherText = await ReadWithRetryAsync(ct).ConfigureAwait(false);
            try
            {
                var json = _encryption.Decrypt(cipherText);
                return JsonSerializer.Deserialize(
                        json,
                        CredentialJsonSerializerContext.Default.DictionaryStringString)
                    ?? new Dictionary<string, string>(StringComparer.Ordinal);
            }
            catch (Exception ex) when (ex is
                JsonException or
                FormatException or
                ArgumentException or
                System.Security.Cryptography.CryptographicException)
            {
                var archivePath = ArchiveUnreadableFile(ex);
                Interlocked.Exchange(
                    ref _credentialRecoveryArchivePath,
                    archivePath);
                _logger.LogWarning(
                    "Protected credentials were unreadable ({FailureType}) and preserved at {ArchivePath}; credentials are treated as not configured",
                    ex.GetType().Name,
                    archivePath);
                _onRecoveryWarning?.Invoke(
                    $"Protected credentials were unreadable and preserved at '{archivePath}'; enter provider keys again and save.");
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<string> ReadWithRetryAsync(CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await File.ReadAllTextAsync(_path, Encoding.UTF8, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException &&
                attempt < ReadRetryCount)
            {
                await Task.Delay(
                        TimeSpan.FromMilliseconds(25 * attempt),
                        ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(
                    "Protected credentials could not be read after {Attempts} attempts; the file was not moved",
                    ReadRetryCount);
                throw new CredentialStorageException(
                    "Protected credentials could not be read safely.",
                    ex);
            }
        }
    }

    private string ArchiveUnreadableFile(Exception failure)
    {
        var timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ");
        var archivePath = Path.Combine(
            _directory,
            $"credentials.unreadable-{timestamp}.dat");
        try
        {
            File.Move(_path, archivePath);
            return archivePath;
        }
        catch (IOException ex)
        {
            throw new CredentialStorageException(
                "Protected credentials were unreadable and could not be preserved safely.",
                new AggregateException(failure, ex));
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new CredentialStorageException(
                "Protected credentials were unreadable and could not be preserved safely.",
                new AggregateException(failure, ex));
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(
        IReadOnlyDictionary<string, string> credentials,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(credentials);

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_directory);
            var values = new Dictionary<string, string>(
                credentials,
                StringComparer.Ordinal);
            var json = JsonSerializer.Serialize(
                values,
                CredentialJsonSerializerContext.Default.DictionaryStringString);
            var cipherText = _encryption.Encrypt(json);
            var tempPath = _path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllTextAsync(
                        tempPath,
                        cipherText,
                        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                        ct)
                    .ConfigureAwait(false);
                File.Move(tempPath, _path, overwrite: true);
            }
            catch (Exception ex) when (ex is
                IOException or
                UnauthorizedAccessException or
                JsonException or
                FormatException or
                System.Security.Cryptography.CryptographicException)
            {
                _logger.LogError(ex, "Protected credentials could not be written");
                throw new CredentialStorageException(
                    "Protected credentials could not be written safely.",
                    ex);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try
                    {
                        File.Delete(tempPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _logger.LogWarning(
                            ex,
                            "Temporary credential file could not be removed");
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException &&
                                    ex is not CredentialStorageException)
        {
            throw new CredentialStorageException(
                "Protected credential storage is unavailable.",
                ex);
        }
        finally
        {
            _lock.Release();
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal partial class CredentialJsonSerializerContext : JsonSerializerContext;

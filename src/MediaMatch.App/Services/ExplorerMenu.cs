using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using MediaMatch.Core.Paths;
using Microsoft.Win32;

namespace MediaMatch.App.Services;

/// <summary>
/// Registers <c>MediaMatch.ExplorerMenu.dll</c> for the current user, so that "Open in Media Match"
/// appears under "Show more options". Only builds without package identity use it; the Store edition
/// declares its menu in the package manifest.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class ExplorerMenu(
    string appPath,
    string sourceDll,
    string dllDirectory,
    string registryRoot = "Software") : IExplorerMenu
{
    internal const string DllName = "MediaMatch.ExplorerMenu.dll";

    // Keep in sync with ExplorerCommand.cpp. The Store edition uses a different class.
    internal const string ClassId = "{8c1f6d0e-4b0a-4a53-9c58-2f7e6b3d91a4}";

    private const string AppPathValue = "AppPath";
    private const string DeclinedValue = "ExplorerMenuDeclinedBy";

    private readonly string _classKey = $@"{registryRoot}\Classes\CLSID\{ClassId}";
    private readonly string _choiceKey = $@"{registryRoot}\MediaMatch";
    private readonly string[] _verbKeys =
    [
        $@"{registryRoot}\Classes\*\shell\MediaMatch.Open",
        $@"{registryRoot}\Classes\Directory\shell\MediaMatch.Open"
    ];

    public static ExplorerMenu ForCurrentApp() => new(
        Environment.ProcessPath ?? throw new InvalidOperationException("The app path is unknown."),
        Path.Combine(AppContext.BaseDirectory, DllName),
        MediaMatchPaths.ExplorerMenuDirectory);

    public bool IsAvailable => File.Exists(sourceDll);

    public bool IsEnabled =>
        OwnsRegistration() &&
        File.Exists(ReadValue($@"{_classKey}\InprocServer32", null)) &&
        _verbKeys.All(key => ReadValue(key, "ExplorerCommandHandler") == ClassId);

    public void Enable()
    {
        var dll = CopyDll();
        using (var key = Registry.CurrentUser.CreateSubKey(_classKey))
        {
            key.SetValue(null, "Media Match");
            key.SetValue(AppPathValue, appPath);
        }

        using (var key = Registry.CurrentUser.CreateSubKey($@"{_classKey}\InprocServer32"))
        {
            key.SetValue(null, dll);
            key.SetValue("ThreadingModel", "Apartment");
        }

        foreach (var verb in _verbKeys)
        {
            using var key = Registry.CurrentUser.CreateSubKey(verb);
            key.SetValue(null, "Open in Media Match");
            key.SetValue("ExplorerCommandHandler", ClassId);
            // Double-clicking must keep opening the file or folder.
            key.SetValue("NeverDefault", string.Empty);
        }

        ForgetChoice();
        DeleteDlls(except: Path.GetDirectoryName(dll));
        NotifyExplorer();
    }

    public void Disable()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_choiceKey))
            key.SetValue(DeclinedValue, appPath);
        RemoveRegistration();
    }

    /// <summary>Adds or refreshes the menu, unless it was turned off in this copy's settings.</summary>
    public void OnInstalledOrUpdated()
    {
        if (!IsSamePath(ReadValue(_choiceKey, DeclinedValue)))
            Enable();
    }

    /// <summary>Refreshes the menu after an update. A portable copy has one only if it was turned on in its settings.</summary>
    public void OnUpdated(bool isPortable)
    {
        if (!isPortable || OwnsRegistration())
            OnInstalledOrUpdated();
    }

    /// <summary>Removes the menu, unless another copy of the app has taken it over.</summary>
    public void OnUninstalling()
    {
        RemoveRegistration();
        if (IsSamePath(ReadValue(_choiceKey, DeclinedValue)))
            ForgetChoice();
    }

    private void RemoveRegistration()
    {
        if (!OwnsRegistration())
            return;

        foreach (var key in _verbKeys.Append(_classKey))
            Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        DeleteDlls(except: null);
        NotifyExplorer();
    }

    private bool OwnsRegistration() => IsSamePath(ReadValue(_classKey, AppPathValue));

    private bool IsSamePath(string? path) => string.Equals(path, appPath, StringComparison.OrdinalIgnoreCase);

    // Each build of the DLL gets its own folder, because a loaded one can't be overwritten.
    private string CopyDll()
    {
        var bytes = File.ReadAllBytes(sourceDll);
        var directory = Path.Combine(dllDirectory, Convert.ToHexString(SHA256.HashData(bytes))[..16]);
        var dll = Path.Combine(directory, DllName);
        if (!File.Exists(dll) || !File.ReadAllBytes(dll).AsSpan().SequenceEqual(bytes))
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(dll, bytes);
        }

        return dll;
    }

    private void DeleteDlls(string? except)
    {
        if (!Directory.Exists(dllDirectory))
            return;

        try
        {
            foreach (var directory in Directory.GetDirectories(dllDirectory))
            {
                if (string.Equals(directory, except, StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // File Explorer still has it loaded. It's unused, and the next change tries again.
                }
            }

            if (except is null && !Directory.EnumerateFileSystemEntries(dllDirectory).Any())
                Directory.Delete(dllDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leftover files don't affect the menu.
        }
    }

    private void ForgetChoice()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(_choiceKey, writable: true))
        {
            if (key is null)
                return;
            key.DeleteValue(DeclinedValue, throwOnMissingValue: false);
            if (key.ValueCount != 0 || key.SubKeyCount != 0)
                return;
        }

        Registry.CurrentUser.DeleteSubKey(_choiceKey, throwOnMissingSubKey: false);
    }

    private static string? ReadValue(string keyPath, string? name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        return key?.GetValue(name) as string;
    }

    private static void NotifyExplorer() =>
        SHChangeNotify(AssociationsChanged, 0, IntPtr.Zero, IntPtr.Zero);

    private const int AssociationsChanged = 0x08000000;

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}

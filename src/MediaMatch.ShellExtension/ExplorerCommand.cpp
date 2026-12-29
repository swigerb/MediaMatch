#include "ExplorerCommand.h"
#include <appmodel.h>
#include <shlwapi.h>
#include <strsafe.h>

using namespace Microsoft::WRL;

#ifdef MEDIAMATCH_UNPACKAGED
// The GitHub installer and portable ZIP have no package identity. ExplorerMenu.cs registers this class.
#define EXPLORER_COMMAND_ID "8c1f6d0e-4b0a-4a53-9c58-2f7e6b3d91a4"

struct CommandText { LANGID language; PCWSTR title; PCWSTR tip; };

// These match ExplorerTitle and ExplorerTip in the app's Resources.resw files.
static const CommandText Texts[] = {
    { LANG_ENGLISH, L"Open in Media Match", L"Add media files and folders for review" },
    { LANG_GERMAN, L"In Media Match \u00F6ffnen", L"Mediendateien und Ordner zur Pr\u00FCfung hinzuf\u00FCgen" },
    { LANG_SPANISH, L"Abrir en Media Match", L"A\u00F1adir archivos y carpetas multimedia para revisarlos" },
    { LANG_FRENCH, L"Ouvrir dans Media Match", L"Ajouter des fichiers et dossiers multim\u00E9dias \u00E0 v\u00E9rifier" },
    { LANG_JAPANESE, L"Media Match \u3067\u958B\u304F",
        L"\u78BA\u8A8D\u3059\u308B\u30E1\u30C7\u30A3\u30A2 \u30D5\u30A1\u30A4\u30EB\u3068\u30D5\u30A9\u30EB\u30C0\u30FC\u3092\u8FFD\u52A0" }
};

static const CommandText& GetCommandText()
{
    const auto language = PRIMARYLANGID(GetUserDefaultUILanguage());
    for (const auto& text : Texts)
        if (text.language == language)
            return text;
    return Texts[0];
}

// The app that turned the menu on.
static HRESULT GetAppPath(wchar_t (&path)[1024])
{
    DWORD size = sizeof(path);
    return HRESULT_FROM_WIN32(RegGetValueW(HKEY_CURRENT_USER,
        L"Software\\Classes\\CLSID\\{" EXPLORER_COMMAND_ID "}", L"AppPath", RRF_RT_REG_SZ, nullptr, path, &size));
}
#else
#define EXPLORER_COMMAND_ID "37d90f5c-1d56-499f-bd26-a0fc155d986a"

static HRESULT GetCommandString(PCWSTR key, PCWSTR unpackagedTitle, PWSTR* value)
{
    *value = nullptr;
    wchar_t fullName[PACKAGE_FULL_NAME_MAX_LENGTH + 1];
    UINT32 size = ARRAYSIZE(fullName);
    const auto result = GetCurrentPackageFullName(&size, fullName);
    if (result == APPMODEL_ERROR_NO_PACKAGE)
        return SHStrDupW(unpackagedTitle, value);
    if (result != ERROR_SUCCESS)
        return HRESULT_FROM_WIN32(result);

    // The package name is the first segment of the full name (before the version).
    const auto separator = wcschr(fullName, L'_');
    if (!separator)
        return E_UNEXPECTED;
    wchar_t reference[512];
    auto hr = StringCchPrintfW(reference, ARRAYSIZE(reference), L"@{%s? ms-resource://%.*s/Resources/%s}",
        fullName, static_cast<int>(separator - fullName), fullName, key);
    if (FAILED(hr))
        return hr;
    wchar_t text[256];
    hr = SHLoadIndirectString(reference, text, ARRAYSIZE(text), nullptr);
    return FAILED(hr) ? hr : SHStrDupW(text, value);
}
#endif

class __declspec(uuid(EXPLORER_COMMAND_ID)) ExplorerCommand final
    : public RuntimeClass<RuntimeClassFlags<ClassicCom>, IExplorerCommand>
{
public:
    IFACEMETHODIMP GetTitle(IShellItemArray*, PWSTR* title) override
    {
#ifdef MEDIAMATCH_UNPACKAGED
        return SHStrDupW(GetCommandText().title, title);
#else
        return GetCommandString(L"ExplorerTitle", L"Open in Media Match", title);
#endif
    }

    IFACEMETHODIMP GetIcon(IShellItemArray*, PWSTR* icon) override
    {
        *icon = nullptr;
#ifdef MEDIAMATCH_UNPACKAGED
        wchar_t path[1024];
        const auto hr = GetAppPath(path);
        return FAILED(hr) ? hr : SHStrDupW(path, icon);
#else
        wchar_t path[MAX_PATH];
        UINT32 size = ARRAYSIZE(path);
        const auto result = GetCurrentPackagePath(&size, path);
        if (result != ERROR_SUCCESS)
            return HRESULT_FROM_WIN32(result);
        const auto hr = StringCchCatW(path, ARRAYSIZE(path), L"\\Assets\\AppIcon.ico");
        return FAILED(hr) ? hr : SHStrDupW(path, icon);
#endif
    }

    IFACEMETHODIMP GetToolTip(IShellItemArray*, PWSTR* tooltip) override
    {
#ifdef MEDIAMATCH_UNPACKAGED
        return SHStrDupW(GetCommandText().tip, tooltip);
#else
        return GetCommandString(L"ExplorerTip", L"Add media files and folders for review", tooltip);
#endif
    }

    IFACEMETHODIMP GetCanonicalName(GUID* name) override
    {
        *name = __uuidof(ExplorerCommand);
        return S_OK;
    }

    IFACEMETHODIMP GetState(IShellItemArray* items, BOOL, EXPCMDSTATE* state) override
    {
        *state = ECS_HIDDEN;
        DWORD count = 0;
        if (!items || FAILED(items->GetCount(&count)) || !count)
            return S_OK;
#ifdef MEDIAMATCH_UNPACKAGED
        // A deleted or moved portable copy leaves its registration behind. Don't wait for network drives.
        wchar_t path[1024];
        if (FAILED(GetAppPath(path)) || (!PathIsNetworkPathW(path) && !PathFileExistsW(path)))
            return S_OK;
#endif

        SFGAOF attributes = 0;
        const auto hr = items->GetAttributes(SIATTRIBFLAGS_AND, SFGAO_FILESYSTEM, &attributes);
        if (SUCCEEDED(hr) && (attributes & SFGAO_FILESYSTEM))
            *state = ECS_ENABLED;
        return FAILED(hr) ? hr : S_OK;
    }

    IFACEMETHODIMP Invoke(IShellItemArray* items, IBindCtx*) override try
    {
        std::wstring arguments;
        auto hr = GetExplorerArguments(items, arguments);
        if (FAILED(hr))
            return hr;

#ifdef MEDIAMATCH_UNPACKAGED
        wchar_t path[1024];
        hr = GetAppPath(path);
        if (FAILED(hr))
            return hr;
        auto commandLine = L"\"" + std::wstring(path) + L"\" " + arguments;
        STARTUPINFOW startup{ sizeof(startup) };
        PROCESS_INFORMATION process{};
        if (!CreateProcessW(path, commandLine.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr, &startup, &process))
            return HRESULT_FROM_WIN32(GetLastError());
        CloseHandle(process.hThread);
        CloseHandle(process.hProcess);
        return S_OK;
#else
        wchar_t family[PACKAGE_FAMILY_NAME_MAX_LENGTH + 1];
        UINT32 size = ARRAYSIZE(family);
        const auto result = GetCurrentPackageFamilyName(&size, family);
        if (result != ERROR_SUCCESS)
            return HRESULT_FROM_WIN32(result);

        ComPtr<IApplicationActivationManager> manager;
        hr = CoCreateInstance(CLSID_ApplicationActivationManager, nullptr, CLSCTX_INPROC_SERVER,
            IID_PPV_ARGS(&manager));
        if (FAILED(hr))
            return hr;
        const auto id = std::wstring(family) + L"!App";
        DWORD pid = 0;
        return manager->ActivateApplication(id.c_str(), arguments.c_str(), AO_NONE, &pid);
#endif
    }
    catch (const std::bad_alloc&)
    {
        return E_OUTOFMEMORY;
    }

    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* flags) override
    {
        *flags = ECF_DEFAULT;
        return S_OK;
    }

    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** commands) override
    {
        *commands = nullptr;
        return E_NOTIMPL;
    }
};

CoCreatableClass(ExplorerCommand);

STDAPI DllGetClassObject(REFCLSID clsid, REFIID iid, void** object)
{
    return Module<InProc>::GetModule().GetClassObject(clsid, iid, object);
}

STDAPI DllCanUnloadNow()
{
    return Module<InProc>::GetModule().GetObjectCount() == 0 ? S_OK : S_FALSE;
}

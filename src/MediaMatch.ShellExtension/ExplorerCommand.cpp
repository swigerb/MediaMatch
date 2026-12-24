#include "ExplorerCommand.h"
#include <appmodel.h>
#include <shlwapi.h>
#include <strsafe.h>

using namespace Microsoft::WRL;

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

class __declspec(uuid("37d90f5c-1d56-499f-bd26-a0fc155d986a")) ExplorerCommand final
    : public RuntimeClass<RuntimeClassFlags<ClassicCom>, IExplorerCommand>
{
public:
    IFACEMETHODIMP GetTitle(IShellItemArray*, PWSTR* title) override
    {
        return GetCommandString(L"ExplorerTitle", L"Open in Media Match", title);
    }

    IFACEMETHODIMP GetIcon(IShellItemArray*, PWSTR* icon) override
    {
        *icon = nullptr;
        wchar_t path[MAX_PATH];
        UINT32 size = ARRAYSIZE(path);
        const auto result = GetCurrentPackagePath(&size, path);
        if (result != ERROR_SUCCESS)
            return HRESULT_FROM_WIN32(result);
        const auto hr = StringCchCatW(path, ARRAYSIZE(path), L"\\Assets\\AppIcon.ico");
        return FAILED(hr) ? hr : SHStrDupW(path, icon);
    }

    IFACEMETHODIMP GetToolTip(IShellItemArray*, PWSTR* tooltip) override
    {
        return GetCommandString(L"ExplorerTip", L"Add media files and folders for review", tooltip);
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

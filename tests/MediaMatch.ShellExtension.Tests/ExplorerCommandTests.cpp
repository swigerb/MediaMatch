#include "..\..\src\MediaMatch.ShellExtension\ExplorerCommand.h"
#include <shlobj.h>
#include <cstdio>
#include <vector>

using Microsoft::WRL::ComPtr;

#define CHECK(test) if (!(test)) { fwprintf(stderr, L"Explorer command check failed at line %d: %hs\n", __LINE__, #test); return 1; }

// Run in an empty staging directory with the actual DLL from the x64 MSIX, without registration.
int wmain()
{
    CHECK(SUCCEEDED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED)));
    const auto module = LoadLibraryExW(L".\\MediaMatch.ExplorerCommand.dll", nullptr, 0);
    CHECK(module);
    const auto getClass = reinterpret_cast<decltype(&DllGetClassObject)>(
        GetProcAddress(module, "DllGetClassObject"));
    const auto canUnload = reinterpret_cast<decltype(&DllCanUnloadNow)>(
        GetProcAddress(module, "DllCanUnloadNow"));
    CHECK(getClass && canUnload);
    CLSID id;
    CHECK(SUCCEEDED(CLSIDFromString(L"{37d90f5c-1d56-499f-bd26-a0fc155d986a}", &id)));
    ComPtr<IClassFactory> factory;
    CHECK(SUCCEEDED(getClass(id, IID_PPV_ARGS(&factory))));
    ComPtr<IExplorerCommand> command;
    CHECK(SUCCEEDED(factory->CreateInstance(nullptr, IID_PPV_ARGS(&command))));
    CHECK(canUnload() == S_FALSE);
    PWSTR title = nullptr;
    CHECK(SUCCEEDED(command->GetTitle(nullptr, &title)) && wcscmp(title, L"Open in Media Match") == 0);
    CoTaskMemFree(title);
    PWSTR tip = nullptr;
    CHECK(SUCCEEDED(command->GetToolTip(nullptr, &tip)) && wcscmp(tip, L"Add media files and folders for review") == 0);
    CoTaskMemFree(tip);
    EXPCMDSTATE state;
    CHECK(command->GetState(nullptr, FALSE, &state) == S_OK && state == ECS_HIDDEN);
    CHECK(command->Invoke(nullptr, nullptr) == E_INVALIDARG);

    wchar_t directory[MAX_PATH];
    const auto length = GetCurrentDirectoryW(ARRAYSIZE(directory), directory);
    CHECK(length > 0 && length < ARRAYSIZE(directory));
    const auto file = std::wstring(directory) + L"\\--yes & Film \u00e9.mkv";
    const auto handle = CreateFileW(file.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, 0, nullptr);
    CHECK(handle != INVALID_HANDLE_VALUE);
    CloseHandle(handle);
    PIDLIST_ABSOLUTE paths[2]{};
    CHECK(SUCCEEDED(SHParseDisplayName(directory, nullptr, &paths[0], 0, nullptr)));
    CHECK(SUCCEEDED(SHParseDisplayName(file.c_str(), nullptr, &paths[1], 0, nullptr)));
    ComPtr<IShellItemArray> selection;
    PCIDLIST_ABSOLUTE selected[] = { paths[0], paths[1] };
    CHECK(SUCCEEDED(SHCreateShellItemArrayFromIDLists(2, selected, &selection)));
    CHECK(command->GetState(selection.Get(), FALSE, &state) == S_OK && state == ECS_ENABLED);
    std::wstring arguments;
    CHECK(GetExplorerArguments(selection.Get(), arguments) == S_OK);
    int argc = 0;
    auto argv = CommandLineToArgvW((L"MediaMatch.App.exe " + arguments).c_str(), &argc);
    CHECK(argv && argc == 4 && wcscmp(argv[1], L"--explorer") == 0);
    CHECK(wcscmp(argv[2], directory) == 0 && argv[3] == file);
    LocalFree(argv);
    std::vector<PCIDLIST_ABSOLUTE> many(1024, paths[1]);
    ComPtr<IShellItemArray> oversized;
    CHECK(SUCCEEDED(SHCreateShellItemArrayFromIDLists(static_cast<UINT>(many.size()), many.data(), &oversized)));
    CHECK(command->Invoke(oversized.Get(), nullptr) == HRESULT_FROM_WIN32(ERROR_FILENAME_EXCED_RANGE));
    CoTaskMemFree(paths[0]);
    CoTaskMemFree(paths[1]);
    CHECK(DeleteFileW(file.c_str()));
    command.Reset();
    factory.Reset();
    CHECK(canUnload() == S_OK);
    FreeLibrary(module);
    oversized.Reset();
    selection.Reset();
    CoUninitialize();
    puts("Packaged Explorer command passed COM, selection round-trip and oversize checks.");
    return 0;
}

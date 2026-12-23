#pragma once
#include <windows.h>
#include <shobjidl.h>
#include <wrl.h>
#include <memory>
#include <string>

inline HRESULT GetExplorerArguments(IShellItemArray* items, std::wstring& arguments)
{
    if (!items)
        return E_INVALIDARG;
    DWORD count = 0;
    auto hr = items->GetCount(&count);
    if (FAILED(hr) || !count)
        return FAILED(hr) ? hr : E_INVALIDARG;

    std::wstring request = L"--explorer";
    for (DWORD i = 0; i < count; ++i)
    {
        Microsoft::WRL::ComPtr<IShellItem> item;
        hr = items->GetItemAt(i, &item);
        if (FAILED(hr))
            return hr;
        PWSTR rawPath = nullptr;
        hr = item->GetDisplayName(SIGDN_FILESYSPATH, &rawPath);
        std::unique_ptr<wchar_t, decltype(&CoTaskMemFree)> path(rawPath, CoTaskMemFree);
        if (FAILED(hr))
            return hr;
        if (!rawPath || !*rawPath || wcspbrk(rawPath, L"\"\r\n"))
            return E_INVALIDARG;

        request += L" \"";
        request += rawPath;
        // Escape trailing backslashes (e.g. a drive root) before the closing quote.
        request.append(request.size() - request.find_last_not_of(L'\\') - 1, L'\\');
        request += L'"';
        // Leave room for the executable name and terminator. Never launch a partial selection.
        if (request.size() > 32000)
            return HRESULT_FROM_WIN32(ERROR_FILENAME_EXCED_RANGE);
    }
    arguments.swap(request);
    return S_OK;
}

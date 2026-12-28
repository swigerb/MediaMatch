#include <windows.h>
#include <shlobj.h>
#include <wrl/client.h>
#include <cstdio>
#include <string>
#include <vector>

using Microsoft::WRL::ComPtr;

#define CHECK(test) if (!(test)) { fwprintf(stderr, L"Explorer menu check failed at line %d: %hs\n", __LINE__, #test); return 1; }

// Builds the classic menu ("Show more options") that File Explorer shows for the paths, which must share a parent.
static HRESULT CreateMenu(const std::vector<std::wstring>& paths, ComPtr<IContextMenu>& menu, HMENU popup)
{
    std::vector<PIDLIST_ABSOLUTE> items;
    std::vector<PCUITEMID_CHILD> children;
    ComPtr<IShellFolder> parent;
    HRESULT hr = S_OK;
    for (const auto& path : paths)
    {
        PIDLIST_ABSOLUTE item = nullptr;
        hr = SHParseDisplayName(path.c_str(), nullptr, &item, 0, nullptr);
        if (FAILED(hr))
            break;
        items.push_back(item);
        PCUITEMID_CHILD child = nullptr;
        hr = SHBindToParent(item, IID_PPV_ARGS(parent.ReleaseAndGetAddressOf()), &child);
        if (FAILED(hr))
            break;
        children.push_back(child);
    }
    if (SUCCEEDED(hr))
        hr = parent->GetUIObjectOf(nullptr, static_cast<UINT>(children.size()), children.data(),
            IID_IContextMenu, nullptr, reinterpret_cast<void**>(menu.GetAddressOf()));
    if (SUCCEEDED(hr))
        hr = menu->QueryContextMenu(popup, 0, 1, 0x7FFF, CMF_NORMAL);
    for (const auto item : items)
        CoTaskMemFree(item);
    return hr;
}

static int Find(HMENU popup, PCWSTR title, UINT& id)
{
    auto found = 0;
    for (auto i = 0; i < GetMenuItemCount(popup); ++i)
    {
        wchar_t text[256] = {};
        GetMenuStringW(popup, i, text, ARRAYSIZE(text), MF_BYPOSITION);
        wprintf(L"  %ls\n", text);
        if (wcscmp(text, title) == 0)
        {
            ++found;
            id = GetMenuItemID(popup, i);
        }
    }
    return found;
}

// Usage: ExplorerMenuTests present|absent|invoke <paths in one folder>
int wmain(int argc, wchar_t** argv)
{
    CHECK(argc >= 3);
    const std::wstring mode = argv[1];
    CHECK(SUCCEEDED(OleInitialize(nullptr)));
    {
        ComPtr<IContextMenu> menu;
        const auto popup = CreatePopupMenu();
        CHECK(popup);
        CHECK(SUCCEEDED(CreateMenu(std::vector<std::wstring>(argv + 2, argv + argc), menu, popup)));
        UINT id = 0;
        const auto found = Find(popup, L"Open in Media Match", id);
        CHECK(found == (mode == L"absent" ? 0 : 1));
        if (mode == L"invoke")
        {
            CMINVOKECOMMANDINFO command{ sizeof(command) };
            command.lpVerb = MAKEINTRESOURCEA(id - 1);
            command.nShow = SW_SHOWNORMAL;
            CHECK(SUCCEEDED(menu->InvokeCommand(&command)));
        }
        menu.Reset();
        DestroyMenu(popup);
    }
    OleUninitialize();
    return 0;
}

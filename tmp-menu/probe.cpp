#include <windows.h>
#include <shlobj.h>
#include <sddl.h>
#include <wrl/client.h>
#include <cstdio>
#include <string>
using Microsoft::WRL::ComPtr;
int wmain(int argc, wchar_t** argv)
{
    FILE* out = nullptr; _wfopen_s(&out, argv[1], L"a");
    if (wcscmp(argv[2], L"medium") == 0) {
        HANDLE t; OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY | TOKEN_ADJUST_DEFAULT, &t);
        TOKEN_MANDATORY_LABEL l{}; l.Label.Attributes = SE_GROUP_INTEGRITY; ConvertStringSidToSidW(L"S-1-16-8192", &l.Label.Sid);
        SetTokenInformation(t, TokenIntegrityLevel, &l, sizeof(l) + GetLengthSid(l.Label.Sid));
    }
    HANDLE t; OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &t); TOKEN_ELEVATION e{}; DWORD n; GetTokenInformation(t, TokenElevation, &e, sizeof(e), &n);
    OleInitialize(nullptr);
    fprintf(out, "%-10ls elevated=%lu ", argv[2], e.TokenIsElevated);
    CLSID id; CLSIDFromString(L"{8c1f6d0e-4b0a-4a53-9c58-2f7e6b3d91a4}", &id);
    for (int i = 3; i < argc; ++i) {
        PIDLIST_ABSOLUTE item; PCUITEMID_CHILD child; ComPtr<IShellFolder> parent; ComPtr<IContextMenu> menu;
        SHParseDisplayName(argv[i], nullptr, &item, 0, nullptr); SHBindToParent(item, IID_PPV_ARGS(&parent), &child);
        parent->GetUIObjectOf(nullptr, 1, &child, IID_IContextMenu, nullptr, (void**)menu.GetAddressOf());
        for (UINT flags : { (UINT)CMF_NORMAL, (UINT)CMF_EXPLORE, (UINT)CMF_SYNCCASCADEMENU, (UINT)CMF_EXTENDEDVERBS }) {
            HMENU p = CreatePopupMenu(); menu->QueryContextMenu(p, 0, 1, 0x7fff, flags); int mm = 0, cmd = 0;
            for (int k = 0; k < GetMenuItemCount(p); ++k) { wchar_t s[256]{}; GetMenuStringW(p, k, s, 256, MF_BYPOSITION); if (wcsstr(s, L"Open in Media")) ++mm; if (wcsstr(s, L"PlainVerb")) ++cmd; }
            fprintf(out, "[f%x handler=%d plain=%d] ", flags, mm, cmd);
        }
        fprintf(out, "loaded=%d ", GetModuleHandleW(L"MediaMatch.ExplorerMenu.dll") != nullptr);
        ComPtr<IExplorerCommand> c; HRESULT hr = CoCreateInstance(id, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&c)); fprintf(out, "co=%08lx ", hr);
        if (c) { ComPtr<IShellItemArray> a; PCIDLIST_ABSOLUTE ci = item; SHCreateShellItemArrayFromIDLists(1, &ci, &a); EXPCMDSTATE st = 99; hr = c->GetState(a.Get(), FALSE, &st); fprintf(out, "state=%08lx/%lu ", hr, st); PWSTR s = nullptr; hr = c->GetTitle(a.Get(), &s); fprintf(out, "title=%08lx/%ls ", hr, s ? s : L"-"); s = nullptr; hr = c->GetIcon(a.Get(), &s); fprintf(out, "icon=%08lx | ", hr); }
    }
    fprintf(out, "\n"); fclose(out); return 0;
}

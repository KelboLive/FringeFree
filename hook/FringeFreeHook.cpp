// FringeFreeHook.cpp
//
// Optional, opt-in companion to FringeFree. Loaded into a process via AppInit_DLLs
// (system-wide: every process that loads user32.dll gets it). It forces DirectWrite's
// default text-rendering parameters (gamma, contrast, ClearType level, subpixel
// geometry) to match FringeFree's current tray-menu settings, for apps that read those
// once at startup and never notice later changes - the WinUI/DirectWrite apps (Task
// Manager, Settings, and others) that FringeFree's registry-only approach can't reach,
// because they cache what they read rather than responding to the live broadcast the
// classic GDI text pipeline honors.
//
// Design priorities, in order:
//   1. Never destabilize the process it's loaded into. Every step that can fail, fails
//      CLOSED: on any error, at any stage, this does nothing further and the process
//      behaves exactly as if the DLL weren't here. See the self-test at the end of
//      InstallHook(), which backs the hook out again if anything looks wrong.
//   2. Near-zero steady-state cost. No polling, no background thread after the one-time
//      setup, no GPU work of its own. The only work this ever does is a handful of
//      registry/SPI reads and one COM call, and only on the rare occasions a process
//      asks DirectWrite for its default rendering parameters - typically once per
//      process lifetime, not per frame or per glyph.
//   3. Inert unless explicitly configured. With no config file present (the normal
//      state until FringeFree's installer writes one), this DLL loads and does nothing
//      at all - it does not even call DWriteCreateFactory.
//
// What this hooks, and what it deliberately does NOT do:
//   This hooks exactly one method: IDWriteFactory::CreateRenderingParams, which is what
//   an app calls to get DirectWrite's "ask the system for defaults" rendering
//   parameters. It does NOT replace DirectWrite's rasterizer or glyph hinting - that is
//   MacType's approach, and its real CPU/GPU cost. This only substitutes the
//   *parameters* DirectWrite is asked to use, by calling the very same factory's own
//   (unhooked) CreateCustomRenderingParams with values read live from FringeFree's
//   settings, and handing that back instead of whatever the OS default would have been.

#include <windows.h>
#include <dwrite.h>
#include <shlobj.h>
#include <string>
#include <vector>
#include <algorithm>
#include <cwctype>
#include "third_party/minhook/include/MinHook.h"

#pragma comment(lib, "dwrite.lib")
#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "user32.lib")   // SystemParametersInfoW
#pragma comment(lib, "advapi32.lib") // RegOpenKeyExW / RegQueryValueExW / RegCloseKey

namespace {

// ---------------------------------------------------------------------------
// Hard safety net: never touch these, no matter what the config file says.
// Mostly processes that either have no real UI to fix, or whose stability the
// whole session depends on. This list is intentionally generous rather than
// minimal.
// ---------------------------------------------------------------------------
const wchar_t* kHardExcluded[] = {
    L"csrss.exe", L"smss.exe", L"wininit.exe", L"winlogon.exe",
    L"services.exe", L"lsass.exe", L"dwm.exe", L"fontdrvhost.exe",
    L"registry", L"memcompression", L"audiodg.exe", L"conhost.exe",
};

std::wstring ToLowerCopy(std::wstring s)
{
    std::transform(s.begin(), s.end(), s.begin(),
        [](wchar_t c) { return static_cast<wchar_t>(std::towlower(c)); });
    return s;
}

std::wstring GetProcessBaseName()
{
    wchar_t path[MAX_PATH];
    DWORD len = GetModuleFileNameW(nullptr, path, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) return L"";
    std::wstring s(path, len);
    size_t slash = s.find_last_of(L"\\/");
    std::wstring name = (slash == std::wstring::npos) ? s : s.substr(slash + 1);
    return ToLowerCopy(name);
}

bool IsHardExcluded(const std::wstring& name)
{
    for (const wchar_t* ex : kHardExcluded)
        if (name == ex) return true;
    return false;
}

// ---------------------------------------------------------------------------
// Config file: %ProgramData%\FringeFree\hook.cfg - machine-wide and written by
// FringeFree's (admin-elevated) installer step, so a non-admin process can't
// silently change what gets hooked. Missing file = do nothing at all.
//
// Format, one key=value per line, ASCII:
//   mode=all                        hook everything not hard-excluded
//   mode=allow                      hook only names listed in include=
//   exclude=explorer.exe,foo.exe    extra exclusions on top of the hard list
//   include=Taskmgr.exe,foo.exe     used only when mode=allow
// ---------------------------------------------------------------------------
struct Config
{
    bool valid = false;
    bool allowAll = false;
    std::vector<std::wstring> include;
    std::vector<std::wstring> exclude;
};

std::vector<std::wstring> SplitCsvLower(const std::wstring& s)
{
    std::vector<std::wstring> out;
    size_t start = 0;
    while (start <= s.size())
    {
        size_t comma = s.find(L',', start);
        std::wstring item = (comma == std::wstring::npos) ? s.substr(start) : s.substr(start, comma - start);
        size_t a = item.find_first_not_of(L" \t\r\n");
        size_t b = item.find_last_not_of(L" \t\r\n");
        if (a != std::wstring::npos) out.push_back(ToLowerCopy(item.substr(a, b - a + 1)));
        if (comma == std::wstring::npos) break;
        start = comma + 1;
    }
    return out;
}

Config LoadConfig()
{
    Config cfg;
    wchar_t programData[MAX_PATH];
    if (FAILED(SHGetFolderPathW(nullptr, CSIDL_COMMON_APPDATA, nullptr, 0, programData)))
        return cfg;
    std::wstring path = std::wstring(programData) + L"\\FringeFree\\hook.cfg";

    HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr,
        OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return cfg;

    DWORD size = GetFileSize(h, nullptr);
    std::string raw;
    if (size != INVALID_FILE_SIZE && size > 0 && size < 65536)
    {
        raw.resize(size);
        DWORD read = 0;
        if (!ReadFile(h, &raw[0], size, &read, nullptr)) raw.clear();
        else raw.resize(read);
    }
    CloseHandle(h);
    if (raw.empty()) return cfg;

    // Minimal ASCII line parser - the config is admin-authored, not arbitrary input.
    size_t pos = 0;
    while (pos < raw.size())
    {
        size_t eol = raw.find('\n', pos);
        std::string line = (eol == std::string::npos) ? raw.substr(pos) : raw.substr(pos, eol - pos);
        pos = (eol == std::string::npos) ? raw.size() : eol + 1;
        while (!line.empty() && (line.back() == '\r' || line.back() == ' ')) line.pop_back();
        size_t eq = line.find('=');
        if (eq == std::string::npos) continue;
        std::string key = line.substr(0, eq);
        std::string val = line.substr(eq + 1);
        std::wstring wval(val.begin(), val.end());
        if (key == "mode") cfg.allowAll = (val == "all");
        else if (key == "include") cfg.include = SplitCsvLower(wval);
        else if (key == "exclude") cfg.exclude = SplitCsvLower(wval);
    }
    cfg.valid = true;
    return cfg;
}

bool ShouldHookThisProcess(const Config& cfg, const std::wstring& name)
{
    if (!cfg.valid) return false;
    if (IsHardExcluded(name)) return false;
    for (auto& ex : cfg.exclude) if (ex == name) return false;
    if (cfg.allowAll) return true;
    for (auto& inc : cfg.include) if (inc == name) return true;
    return false;
}

// ---------------------------------------------------------------------------
// Reading FringeFree's live settings - the exact same registry values and the
// exact same SystemParametersInfo calls FringeFree.cs itself reads and writes,
// so this always matches whatever preset/orientation/contrast is selected in
// the tray menu right now, with no separate copy of the settings to get out
// of sync.
// ---------------------------------------------------------------------------

DWORD ReadDword(HKEY root, const wchar_t* subkey, const wchar_t* value, DWORD fallback)
{
    HKEY hk;
    DWORD result = fallback;
    if (RegOpenKeyExW(root, subkey, 0, KEY_READ, &hk) == ERROR_SUCCESS)
    {
        DWORD data = 0, size = sizeof(data), type = 0;
        if (RegQueryValueExW(hk, value, nullptr, &type, reinterpret_cast<BYTE*>(&data), &size) == ERROR_SUCCESS
            && type == REG_DWORD)
            result = data;
        RegCloseKey(hk);
    }
    return result;
}

struct TunedParams
{
    FLOAT gamma = 2.2f;
    FLOAT enhancedContrast = 0.5f;
    FLOAT clearTypeLevel = 1.0f;
    DWRITE_PIXEL_GEOMETRY geometry = DWRITE_PIXEL_GEOMETRY_RGB;
};

float Clamp01(float v) { return v < 0.0f ? 0.0f : (v > 1.0f ? 1.0f : v); }

TunedParams GetTunedParams()
{
    TunedParams out;

    // FontSmoothingType: 1 = plain grayscale (FringeFree's Grayscale preset),
    // 2 = ClearType (Reduced ClearType / Windows default presets).
    DWORD smoothingType = ReadDword(HKEY_CURRENT_USER, L"Control Panel\\Desktop", L"FontSmoothingType", 2);
    DWORD level = ReadDword(HKEY_CURRENT_USER, L"SOFTWARE\\Microsoft\\Avalon.Graphics\\DISPLAY1", L"ClearTypeLevel", 100);
    DWORD gammaRaw = ReadDword(HKEY_CURRENT_USER, L"SOFTWARE\\Microsoft\\Avalon.Graphics\\DISPLAY1", L"GammaLevel", 1400);

    UINT contrastRaw = 1400, orientationRaw = FE_FONTSMOOTHINGORIENTATIONRGB;
    SystemParametersInfoW(SPI_GETFONTSMOOTHINGCONTRAST, 0, &contrastRaw, 0);
    SystemParametersInfoW(SPI_GETFONTSMOOTHINGORIENTATION, 0, &orientationRaw, 0);

    out.gamma = (std::min)(2.2f, (std::max)(1.0f, gammaRaw / 1000.0f));
    out.enhancedContrast = Clamp01((static_cast<float>(contrastRaw) - 1000.0f) / 1200.0f);
    out.clearTypeLevel = Clamp01(level / 100.0f);

    if (smoothingType != 2)
    {
        out.geometry = DWRITE_PIXEL_GEOMETRY_FLAT;
        out.clearTypeLevel = 0.0f;
    }
    else
    {
        out.geometry = (orientationRaw == FE_FONTSMOOTHINGORIENTATIONBGR)
            ? DWRITE_PIXEL_GEOMETRY_BGR
            : DWRITE_PIXEL_GEOMETRY_RGB;
    }
    return out;
}

// ---------------------------------------------------------------------------
// The hook itself: one vtable slot on IDWriteFactory.
// ---------------------------------------------------------------------------
typedef HRESULT (STDMETHODCALLTYPE *CreateRenderingParams_t)(IDWriteFactory*, IDWriteRenderingParams**);
CreateRenderingParams_t g_original = nullptr;

HRESULT CallThroughToOriginal(IDWriteFactory* self, IDWriteRenderingParams** renderingParams)
{
    return g_original ? g_original(self, renderingParams) : E_FAIL;
}

// This build targets MSVC (cl.exe, see build.bat), which implements __try/__except
// as a language extension for structured exception handling - catching even a raw
// access violation here, not just a thrown C++ exception, so a mistake in the
// override logic can never crash the process it's running in. GCC/Clang don't
// implement __try/__except at all; MSVC_SEH_GUARD degrades to no guard under them,
// which only matters when compiling this file somewhere other than its real target.
#ifdef _MSC_VER
#define FRINGEFREE_SEH_TRY __try
#define FRINGEFREE_SEH_EXCEPT __except (EXCEPTION_EXECUTE_HANDLER)
#else
#define FRINGEFREE_SEH_TRY if (true)
#define FRINGEFREE_SEH_EXCEPT if (false)
#endif

HRESULT STDMETHODCALLTYPE Detour_CreateRenderingParams(IDWriteFactory* self, IDWriteRenderingParams** renderingParams)
{
    FRINGEFREE_SEH_TRY
    {
        if (self)
        {
            TunedParams p = GetTunedParams();
            HRESULT hr = self->CreateCustomRenderingParams(
                p.gamma, p.enhancedContrast, p.clearTypeLevel, p.geometry,
                DWRITE_RENDERING_MODE_DEFAULT, renderingParams);
            if (SUCCEEDED(hr)) return hr;
        }
    }
    FRINGEFREE_SEH_EXCEPT
    {
        // Anything at all goes wrong above: fall through to the real, unmodified call.
        return CallThroughToOriginal(self, renderingParams);
    }
    return CallThroughToOriginal(self, renderingParams);
}

bool InstallHook()
{
    IDWriteFactory* factory = nullptr;
    HRESULT hr = DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED, __uuidof(IDWriteFactory),
        reinterpret_cast<IUnknown**>(&factory));
    if (FAILED(hr) || !factory) return false;

    void** vtbl = *reinterpret_cast<void***>(factory);
    // Slot 10 of IDWriteFactory's vtable:
    //   0 QueryInterface, 1 AddRef, 2 Release, 3 GetSystemFontCollection,
    //   4 CreateCustomFontCollection, 5 RegisterFontCollectionLoader,
    //   6 UnregisterFontCollectionLoader, 7 CreateFontFileReference,
    //   8 CreateCustomFontFileReference, 9 CreateFontFace, 10 CreateRenderingParams.
    // Verified against the public dwrite.h declaration order. This is part of
    // DirectWrite's COM ABI, frozen since Windows 7 - IDWriteFactory1/2/3 only
    // append new slots after this point, never reorder existing ones.
    void* target = vtbl[10];

    bool ok = false;
    if (MH_Initialize() == MH_OK)
    {
        void* original = nullptr;
        if (MH_CreateHook(target, reinterpret_cast<void*>(&Detour_CreateRenderingParams), &original) == MH_OK)
        {
            g_original = reinterpret_cast<CreateRenderingParams_t>(original);
            if (MH_EnableHook(target) == MH_OK)
            {
                // Self-test: call it right now, through the freshly installed hook,
                // and confirm it actually succeeds. If not, back the hook straight
                // out rather than leave something half-working in place.
                IDWriteRenderingParams* test = nullptr;
                if (SUCCEEDED(factory->CreateRenderingParams(&test)) && test)
                {
                    ok = true;
                    test->Release();
                }
            }
        }
        if (!ok)
        {
            MH_DisableHook(target);
            MH_RemoveHook(target);
        }
    }

    factory->Release();
    return ok;
}

DWORD WINAPI WorkerThread(LPVOID)
{
    std::wstring name = GetProcessBaseName();
    if (name.empty() || IsHardExcluded(name))
        return 0;

    Config cfg = LoadConfig();
    if (!ShouldHookThisProcess(cfg, name))
        return 0; // No config, or this process isn't covered: do nothing at all.

    InstallHook();
    return 0;
}

} // namespace

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        // Fewer DLL_THREAD_ATTACH/DETACH notifications for every thread this
        // process ever creates - a small but real reduction in per-thread cost
        // across every hooked process, since we don't need them.
        DisableThreadLibraryCalls(hModule);

        // Do the real work on a separate thread: DllMain runs under the loader
        // lock, and LoadLibrary/COM activity from inside it is unsafe and can
        // deadlock. This thread exits as soon as setup is done or declines.
        HANDLE t = CreateThread(nullptr, 0, WorkerThread, nullptr, 0, nullptr);
        if (t) CloseHandle(t);
    }
    return TRUE;
}

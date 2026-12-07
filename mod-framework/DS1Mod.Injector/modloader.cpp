#define WIN32_LEAN_AND_MEAN
#include <algorithm>
#include <vector>
#include <windows.h>
#include <string>
#include <filesystem>
#include "modloader.h"
#include "d3d_hook.h"
#include "dearxan.h"

namespace fs = std::filesystem;

using hostfxr_init_fn = int (*)(const wchar_t*, const void*, void**);
using hostfxr_delegate_fn = int (*)(void*, int, void**);
using hostfxr_close_fn = int (*)(void*);
using load_asm_fn = int (*)(const wchar_t*, const wchar_t*, const wchar_t*,
    const wchar_t*, void*, void**);

// hostfxr_delegate_type::hdt_load_assembly_and_get_function_pointer.
// NOTE: this MUST be 5. Value 4 is hdt_com_unregister, which hands back a
// valid-looking delegate of the wrong signature; calling it with
// load-assembly args throws E_INVALIDARG (0x80070057 / CLR 0xE0434352).
static constexpr int HDT_LOAD_ASSEMBLY_AND_GET_FUNCTION_POINTER = 5;

// ── logging ──────────────────────────────────────────────────────────────────

static HANDLE g_logFile = INVALID_HANDLE_VALUE;

void LogInit() {
    wchar_t selfPath[MAX_PATH] = {};
    HMODULE hSelf = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
        reinterpret_cast<LPCWSTR>(&LogInit), &hSelf);
    GetModuleFileNameW(hSelf, selfPath, MAX_PATH);
    wchar_t* lastSlash = wcsrchr(selfPath, L'\\');
    if (lastSlash) wcscpy_s(lastSlash + 1, MAX_PATH - (lastSlash - selfPath + 1), L"ds1mod.log");
    g_logFile = CreateFileW(selfPath, GENERIC_WRITE, FILE_SHARE_READ, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    Log(L"DS1Mod Deep Debug Log opened");
}

void Log(const wchar_t* msg) {
    if (g_logFile == INVALID_HANDLE_VALUE) return;
    int len = WideCharToMultiByte(CP_UTF8, 0, msg, -1, nullptr, 0, nullptr, nullptr);
    if (len <= 0) return;
    std::string utf8(len - 1, '\0');
    WideCharToMultiByte(CP_UTF8, 0, msg, -1, utf8.data(), len, nullptr, nullptr);
    utf8 += "\r\n";
    DWORD written;
    WriteFile(g_logFile, utf8.c_str(), static_cast<DWORD>(utf8.size()), &written, nullptr);
    OutputDebugStringW(msg);
}

static void LogFmt(const wchar_t* prefix, const wchar_t* value) {
    std::wstring line = std::wstring(prefix) + L"\"" + value + L"\"";
    Log(line.c_str());
}

static void LogHR(const wchar_t* label, int hr) {
    wchar_t buf[128];
    swprintf_s(buf, L"%s -> 0x%08X", label, (unsigned)hr);
    Log(buf);
}

// ── helpers ───────────────────────────────────────────────────────────────────

static LONG FilterClr(EXCEPTION_POINTERS* ep, wchar_t* buf, int bufLen) {
    DWORD code = ep->ExceptionRecord->ExceptionCode;
    DWORD hr = (ep->ExceptionRecord->NumberParameters >= 1) ? (DWORD)ep->ExceptionRecord->ExceptionInformation[0] : 0;
    swprintf_s(buf, bufLen, L"CLR EXCEPTION 0x%08X (HRESULT: 0x%08X)", code, hr);
    return EXCEPTION_EXECUTE_HANDLER;
}

static int SafePfnLoad(load_asm_fn pfn, const wchar_t* dll, const wchar_t* type, const wchar_t* method, void** out) {
    wchar_t exBuf[256] = {};
    __try {
        // (const wchar_t*)-1 is the sentinel for [UnmanagedCallersOnly]
        return pfn(dll, type, method, (const wchar_t*)-1, nullptr, out);
    }
    __except (FilterClr(GetExceptionInformation(), exBuf, 256)) {
        Log(exBuf);
        return -1;
    }
}

// ── Arxan disabling ───────────────────────────────────────────────────────────
// dearxan hooks DSR's entry point and fires the callback once the Arxan entry
// point stubs have finished running (they do their own integrity checks at that
// point, so all game code is verified-clean before we patch anything).
// We signal g_arxanReady so the mod loader thread knows it's safe to proceed.
static HANDLE g_arxanReady = CreateEventW(nullptr, TRUE, FALSE, nullptr);

void DisableArxan() {
    Log(L"Installing Arxan hook (fires after entry point stubs run)...");
    dearxan::neuter_arxan([](const dearxan::DearxanResult& r) {
        if (r.status() == dearxan::DearxanStatus::DearxanSuccess) {
            if (r.is_arxan_detected()) {
                Log(L"[dearxan] Arxan detected and fully disabled");
            } else {
                Log(L"[dearxan] No Arxan detected in this build");
            }
        } else {
            std::wstring msg = L"[dearxan] Error: ";
            std::string err = r.error_msg();
            msg += std::wstring(err.begin(), err.end());
            Log(msg.c_str());
        }
        // Unblock the mod loader thread — Arxan is gone, safe to hook game code.
        SetEvent(g_arxanReady);
    });
    // neuter_arxan returns immediately; the callback fires on the main thread
    // when the entry point runs. Log that the hook is installed.
    Log(L"[dearxan] Hook installed, waiting for entry point...");
}

// ── public ────────────────────────────────────────────────────────────────────

bool InitModLoader(const wchar_t* gameDir) {
    LogFmt(L"Game Directory: ", gameDir);

    // 1. Locate hostfxr. Candidate roots: DOTNET_ROOT_X64, DOTNET_ROOT, %ProgramFiles%\dotnet\x64 (where the
    // x64 runtime lives on ARM64 Windows) and %ProgramFiles%\dotnet. Every hostfxr found is tried newest
    // first; a wrong-architecture one (ARM64 hostfxr in this x64 process) fails LoadLibrary and is skipped.
    std::vector<fs::path> roots;
    wchar_t envBuf[MAX_PATH] = {};
    for (const wchar_t* name : { L"DOTNET_ROOT_X64", L"DOTNET_ROOT" })
        if (GetEnvironmentVariableW(name, envBuf, MAX_PATH) > 0) roots.emplace_back(envBuf);
    wchar_t progFiles[MAX_PATH] = {};
    ExpandEnvironmentStringsW(L"%ProgramFiles%", progFiles, MAX_PATH);
    roots.push_back(fs::path(progFiles) / L"dotnet" / L"x64");
    roots.push_back(fs::path(progFiles) / L"dotnet");

    // Newest installed version first (numeric compare; preview/rc suffixes ignored).
    std::vector<std::pair<long long, fs::path>> found;
    for (auto& root : roots) {
        std::error_code ec;
        fs::path fxrPath = root / L"host" / L"fxr";
        if (!fs::exists(fxrPath, ec)) continue;
        for (auto& entry : fs::directory_iterator(fxrPath, ec)) {
            if (!entry.is_directory()) continue;
            fs::path p = entry.path() / L"hostfxr.dll";
            if (!fs::exists(p, ec)) continue;
            unsigned major = 0, minor = 0, patch = 0;
            std::wstring name = entry.path().filename().wstring();
            if (swscanf_s(name.c_str(), L"%u.%u.%u", &major, &minor, &patch) < 1) continue;
            found.emplace_back((static_cast<long long>(major) << 40) | (static_cast<long long>(minor) << 20) | patch, p);
        }
    }
    std::stable_sort(found.begin(), found.end(), [](auto& x, auto& y) { return x.first > y.first; });

    if (found.empty()) { Log(L"FAIL: No hostfxr.dll found"); return false; }
    HMODULE hFxr = nullptr;
    for (auto& f : found) {
        LogFmt(L"Trying hostfxr: ", f.second.wstring().c_str());
        hFxr = LoadLibraryW(f.second.wstring().c_str());
        if (hFxr) { LogFmt(L"Using hostfxr: ", f.second.wstring().c_str()); break; }
        DWORD err = GetLastError();
        Log((L"  LoadLibrary failed, error " + std::to_wstring(err) + (err == 193 ? L" (wrong architecture)" : L"")).c_str());
    }
    if (!hFxr) { Log(L"FAIL: no loadable hostfxr.dll (install the x64 .NET 10 runtime)"); return false; }

    auto pfn_init = (hostfxr_init_fn)GetProcAddress(hFxr, "hostfxr_initialize_for_runtime_config");
    auto pfn_delegate = (hostfxr_delegate_fn)GetProcAddress(hFxr, "hostfxr_get_runtime_delegate");
    auto pfn_close = (hostfxr_close_fn)GetProcAddress(hFxr, "hostfxr_close");

    // 2. Resolve Host DLL paths
    wchar_t selfPath[MAX_PATH];
    GetModuleFileNameW(GetModuleHandleW(L"dinput8.dll"), selfPath, MAX_PATH);
    fs::path root = fs::path(selfPath).parent_path();
    fs::path hostDll = root / L"DS1Mod.Host.dll";
    fs::path config = root / L"DS1Mod.Host.runtimeconfig.json";

    LogFmt(L"Loading Host DLL: ", hostDll.wstring().c_str());

    // 3. Runtime Initialization
    void* ctx = nullptr;
    int rc = pfn_init(config.wstring().c_str(), nullptr, &ctx);
    LogHR(L"hostfxr_initialize", rc);
    if (rc != 0 || !ctx) return false;

    load_asm_fn pfn_load = nullptr;
    rc = pfn_delegate(ctx, HDT_LOAD_ASSEMBLY_AND_GET_FUNCTION_POINTER, (void**)&pfn_load);
    LogHR(L"hostfxr_get_delegate", rc);

    // Wait for Arxan to be fully disabled before mods touch game memory.
    // Timeout of 30s is generous — entry point normally runs within a second.
    Log(L"Waiting for Arxan entry point callback...");
    DWORD waitResult = WaitForSingleObject(g_arxanReady, 30000);
    if (waitResult == WAIT_TIMEOUT) {
        Log(L"⚠ Timed out waiting for Arxan callback — proceeding anyway");
    } else {
        Log(L"✓ Arxan disabled, proceeding with mod load");
    }

    if (rc == 0 && pfn_load) {
        using entry_fn = int (*)(const wchar_t*, int);
        entry_fn pfn_init_managed = nullptr;

        const wchar_t* methodName = L"Initialize";

        // TRY 1: The "Strict" format (Namespace.Class,AssemblyName) - NO SPACE after comma
        const wchar_t* typeStrict = L"DS1Mod.Host.ModLoader, DS1Mod.Host";
        LogFmt(L"Attempt 1 - Type: ", typeStrict);
        rc = SafePfnLoad(pfn_load, hostDll.wstring().c_str(), typeStrict, methodName, (void**)&pfn_init_managed);

        if (rc != 0) {
            // TRY 2: The "Short" format (Namespace.Class)
            const wchar_t* typeShort = L"DS1Mod.Host.ModLoader";
            LogFmt(L"Attempt 2 - Type: ", typeShort);
            rc = SafePfnLoad(pfn_load, hostDll.wstring().c_str(), typeShort, methodName, (void**)&pfn_init_managed);
        }

        LogHR(L"Final Load Result", rc);

        if (rc == 0 && pfn_init_managed) {
            Log(L"Calling managed Initialize...");
            int dirLen = (int)((wcslen(gameDir) + 1) * sizeof(wchar_t));
            rc = pfn_init_managed(gameDir, dirLen);
            LogHR(L"Managed Initialize returned", rc);
        }
    }

    pfn_close(ctx);

    // Hook IDXGISwapChain::Present so mods implementing IGuiMod get their
    // OnGui() called every frame.  This runs after the managed mods are loaded
    // so the render callback (DS1Mod_SetOnGuiCallback) has already been
    // registered by DS1Mod.Rendering during its own initialisation.
    if (rc == 0)
    {
        if (D3DHook::Initialize())
            Log(L"D3DHook: Present hook installed");
        else
            Log(L"D3DHook: Failed to hook Present — ImGui overlay disabled");
    }

    return rc == 0;
}
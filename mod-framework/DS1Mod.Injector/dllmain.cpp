#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cstdio>
#include <cwchar>
#include <tlhelp32.h>
#include "modloader.h"

void ApplyHeapFix();

static DWORD g_mainThreadId = 0;

// ── Safe suspend ─────────────────────────────────────────────────────────────
// Suspending a thread at an arbitrary instruction can freeze it while it holds the loader lock
// or the process heap lock. The worker then deadlocks the moment .NET start-up touches either
// (LoadLibrary, malloc) — the game sits at 0% CPU with no window. So only keep the thread
// suspended if it is executing code inside the game exe itself (never inside ntdll/kernel32,
// where those locks are held); otherwise let it run a moment and try again.
static bool SuspendMainThreadSafely(HANDLE hMain)
{
    auto* base = reinterpret_cast<BYTE*>(GetModuleHandleW(nullptr));
    auto* dos  = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
    auto* nt   = reinterpret_cast<IMAGE_NT_HEADERS*>(base + dos->e_lfanew);
    BYTE* end  = base + nt->OptionalHeader.SizeOfImage;

    for (int attempt = 1; attempt <= 3000; ++attempt)
    {
        if (SuspendThread(hMain) == static_cast<DWORD>(-1)) return false;

        CONTEXT ctx = {};
        ctx.ContextFlags = CONTEXT_CONTROL;
        if (GetThreadContext(hMain, &ctx))
        {
            auto* rip = reinterpret_cast<BYTE*>(ctx.Rip);
            if (rip >= base && rip < end)
            {
                wchar_t msg[96];
                swprintf_s(msg, L"Main thread suspended in game code (attempt %d)", attempt);
                Log(msg);
                return true;
            }
        }
        ResumeThread(hMain);
        Sleep(1);
    }
    return false;
}

// ── Crash diagnostics ────────────────────────────────────────────────────────
// First-chance access violations inside coreclr.dll are never normal. Log where they happen
// (module+offset, access type, nearby stack return addresses) and write a minidump, so a startup
// crash leaves something to analyse. Never handles the exception — the crash proceeds as before.
static void DescribeAddress(const wchar_t* label, void* addr)
{
    HMODULE mod = nullptr;
    wchar_t line[400];
    if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                           static_cast<LPCWSTR>(addr), &mod) && mod)
    {
        wchar_t path[MAX_PATH] = {};
        GetModuleFileNameW(mod, path, MAX_PATH);
        const wchar_t* name = wcsrchr(path, L'\\');
        swprintf_s(line, L"  %s %p = %s+0x%llX", label, addr, name ? name + 1 : path,
                   static_cast<unsigned long long>(reinterpret_cast<BYTE*>(addr) - reinterpret_cast<BYTE*>(mod)));
    }
    else swprintf_s(line, L"  %s %p (no module)", label, addr);
    Log(line);
}

static void HexDump(const wchar_t* label, const BYTE* p, int n);

static LONG CALLBACK CrashLogger(EXCEPTION_POINTERS* ep)
{
    if (ep->ExceptionRecord->ExceptionCode != EXCEPTION_ACCESS_VIOLATION) return EXCEPTION_CONTINUE_SEARCH;

    void* where = ep->ExceptionRecord->ExceptionAddress;
    HMODULE mod = nullptr;
    wchar_t path[MAX_PATH] = {};
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                            static_cast<LPCWSTR>(where), &mod) || !mod) return EXCEPTION_CONTINUE_SEARCH;
    GetModuleFileNameW(mod, path, MAX_PATH);
    // Logs access violations in any module (coreclr, the game, or our own code), a handful per run.
    static volatile LONG count = 0;
    if (InterlockedIncrement(&count) > 4) return EXCEPTION_CONTINUE_SEARCH;

    wchar_t line[300];
    swprintf_s(line, L"!!! ACCESS VIOLATION in %s (thread %lu, current thread is %s the game's main thread)",
               wcsrchr(path, L'\\') ? wcsrchr(path, L'\\') + 1 : path,
               GetCurrentThreadId(), GetCurrentThreadId() == g_mainThreadId ? L"" : L"NOT");
    Log(line);
    DescribeAddress(L"fault at", where);
    swprintf_s(line, L"  access type %llu (0=read 1=write 8=exec) at address 0x%llX",
               static_cast<unsigned long long>(ep->ExceptionRecord->ExceptionInformation[0]),
               static_cast<unsigned long long>(ep->ExceptionRecord->ExceptionInformation[1]));
    Log(line);
    CONTEXT* c = ep->ContextRecord;
    swprintf_s(line, L"  RIP=%llX RSP=%llX R10=%llX R11=%llX", c->Rip, c->Rsp, c->R10, c->R11);
    Log(line);
    HexDump(L"bytes at RIP", reinterpret_cast<const BYTE*>(where), 24);
    swprintf_s(line, L"  RAX=%llX RCX=%llX RDX=%llX RBX=%llX RSI=%llX RDI=%llX R8=%llX R9=%llX",
               c->Rax, c->Rcx, c->Rdx, c->Rbx, c->Rsi, c->Rdi, c->R8, c->R9);
    Log(line);

    // Poor man's stack walk: every stack slot that points into a module's code.
    auto* sp = reinterpret_cast<void**>(c->Rsp);
    int shown = 0;
    for (int i = 0; i < 256 && shown < 24; ++i)
    {
        void* v = nullptr;
        __try { v = sp[i]; } __except (EXCEPTION_EXECUTE_HANDLER) { break; }
        MEMORY_BASIC_INFORMATION mbi;
        if (v && VirtualQuery(v, &mbi, sizeof(mbi)) &&
            (mbi.Protect & (PAGE_EXECUTE | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY)))
        { DescribeAddress(L"stack", v); ++shown; }
    }

    // Minidump next to the log.
    if (count == 1)
    {
        HMODULE hDbg = LoadLibraryW(L"dbghelp.dll");
        using dump_fn = BOOL(WINAPI*)(HANDLE, DWORD, HANDLE, DWORD, PVOID, PVOID, PVOID);
        auto dump = hDbg ? reinterpret_cast<dump_fn>(GetProcAddress(hDbg, "MiniDumpWriteDump")) : nullptr;
        if (dump)
        {
            wchar_t exe[MAX_PATH];
            GetModuleFileNameW(nullptr, exe, MAX_PATH);
            wchar_t* slash = wcsrchr(exe, L'\\');
            if (slash) wcscpy_s(slash + 1, MAX_PATH - (slash - exe + 1), L"ds1mod_crash.dmp");
            HANDLE f = CreateFileW(exe, GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (f != INVALID_HANDLE_VALUE)
            {
                struct { DWORD tid; EXCEPTION_POINTERS* ep; BOOL cp; } mei = { GetCurrentThreadId(), ep, FALSE };
                // 0x1000 = MiniDumpWithThreadInfo, 0x20 = MiniDumpWithUnloadedModules
                BOOL ok = dump(GetCurrentProcess(), GetCurrentProcessId(), f, 0x1000 | 0x20, &mei, nullptr, nullptr);
                CloseHandle(f);
                Log(ok ? L"  minidump written: ds1mod_crash.dmp" : L"  minidump FAILED");
            }
        }
    }
    return EXCEPTION_CONTINUE_SEARCH;
}

// ── Write watchpoints (research tool) ────────────────────────────────────────
// DS1Mod_WatchWrite(slot, addr, len) arms hardware debug register `slot` (0-3) on every game thread
// so any WRITE to [addr, addr+len) traps. The handler logs the writing instruction, registers, the
// code bytes around it and the return addresses on the stack (with the bytes before each call
// site) to ds1mod.log. That identifies the function that performs a state change, and its callers.
static void HexDump(const wchar_t* label, const BYTE* p, int n)
{
    wchar_t line[512];
    int len = swprintf_s(line, L"  %s:", label);
    for (int i = 0; i < n && len < 480; ++i)
    {
        BYTE b = 0;
        __try { b = p[i]; } __except (EXCEPTION_EXECUTE_HANDLER) { break; }
        len += swprintf_s(line + len, 512 - len, L" %02X", b);
    }
    Log(line);
}

static volatile LONG g_watchHits = 0;
static volatile DWORD64 g_capRcx[4] = {};   // RCX at the last trap of each debug slot (for execute breakpoints: the "this" of the function)
static volatile DWORD64 g_ring[4][64] = {};   // distinct RCX values seen per slot
static volatile LONG g_ringN[4] = {};
extern "C" __declspec(dllexport) unsigned long long DS1Mod_GetCaptureAt(int slot, int idx) { return (slot >= 0 && slot < 4 && idx >= 0 && idx < 64) ? g_ring[slot][idx] : 0; }
extern "C" __declspec(dllexport) unsigned long long DS1Mod_GetCapture(int slot) { return (slot >= 0 && slot < 4) ? g_capRcx[slot] : 0; }

static LONG WatchHandlerBody(EXCEPTION_POINTERS* ep)
{
    if (ep->ExceptionRecord->ExceptionCode != EXCEPTION_SINGLE_STEP) return EXCEPTION_CONTINUE_SEARCH;
    CONTEXT* c = ep->ContextRecord;
    if (!(c->Dr6 & 0xF)) return EXCEPTION_CONTINUE_SEARCH;

    int slot = (c->Dr6 & 1) ? 0 : (c->Dr6 & 2) ? 1 : (c->Dr6 & 4) ? 2 : 3;
    DWORD64 watched = slot == 0 ? c->Dr0 : slot == 1 ? c->Dr1 : slot == 2 ? c->Dr2 : c->Dr3;
    c->Dr6 = 0;
    g_capRcx[slot] = c->Rcx;
    {
        LONG n = g_ringN[slot];
        bool have = false;
        for (LONG i = 0; i < n && i < 64; ++i) if (g_ring[slot][i] == c->Rcx) { have = true; break; }
        if (!have && n < 64) { g_ring[slot][n] = c->Rcx; g_ringN[slot] = n + 1; }
    }
    c->EFlags |= 0x10000;   // RF: resume past an execute breakpoint instead of re-trapping on the same instruction

    DWORD value = 0;
    __try { value = *reinterpret_cast<DWORD*>(watched); } __except (EXCEPTION_EXECUTE_HANDLER) {}

    // Log each distinct (slot, instruction, value) once; the same access repeating every frame is counted, not logged.
    struct Seen { int slot; DWORD64 rip; DWORD value; };
    static Seen seen[256];
    static volatile LONG nSeen = 0;
    LONG n = nSeen;
    for (LONG i = 0; i < n && i < 256; ++i)
        if (seen[i].slot == slot && seen[i].rip == c->Rip && seen[i].value == value) return EXCEPTION_CONTINUE_EXECUTION;
    if (n >= 256) return EXCEPTION_CONTINUE_EXECUTION;
    LONG mine = InterlockedIncrement(&nSeen) - 1;
    if (mine >= 256) return EXCEPTION_CONTINUE_EXECUTION;
    seen[mine] = { slot, c->Rip, value };
    InterlockedIncrement(&g_watchHits);

    wchar_t line[300];
    SYSTEMTIME st;
    GetLocalTime(&st);
    swprintf_s(line, L"=== WATCH HIT %02d:%02d:%02d.%03d slot %d: [0x%llX] value %u (0x%X), thread %lu%s ===",
               st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, slot,
               static_cast<unsigned long long>(watched), value, value, GetCurrentThreadId(),
               GetCurrentThreadId() == g_mainThreadId ? L" (game main thread)" : L"");
    Log(line);
    DescribeAddress(L"write finished before", reinterpret_cast<void*>(c->Rip));
    swprintf_s(line, L"  RAX=%llX RCX=%llX RDX=%llX RBX=%llX RSI=%llX RDI=%llX R8=%llX R9=%llX",
               c->Rax, c->Rcx, c->Rdx, c->Rbx, c->Rsi, c->Rdi, c->R8, c->R9);
    Log(line);
    HexDump(L"code at RIP-48", reinterpret_cast<BYTE*>(c->Rip) - 48, 64);

    auto* sp = reinterpret_cast<void**>(c->Rsp);
    int shown = 0;
    for (int i = 0; i < 400 && shown < 10; ++i)
    {
        void* v = nullptr;
        __try { v = sp[i]; } __except (EXCEPTION_EXECUTE_HANDLER) { break; }
        MEMORY_BASIC_INFORMATION mbi;
        if (v && VirtualQuery(v, &mbi, sizeof(mbi)) &&
            (mbi.Protect & (PAGE_EXECUTE | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY)))
        {
            DescribeAddress(L"stack", v);
            if (shown < 6) HexDump(L"  bytes before it", reinterpret_cast<BYTE*>(v) - 40, 40);
            ++shown;
        }
    }
    return EXCEPTION_CONTINUE_EXECUTION;
}


// Our own reads of the watched memory (value, logging) trip the same watchpoint on this thread.
// Ignore those nested traps, otherwise the handler recurses until the stack is gone.
// (Kept separate from the body: MSVC does not allow __try in a function with a destructor object.)
static LONG CALLBACK WatchHandler(EXCEPTION_POINTERS* ep)
{
    if (ep->ExceptionRecord->ExceptionCode != EXCEPTION_SINGLE_STEP) return EXCEPTION_CONTINUE_SEARCH;
    if (!(ep->ContextRecord->Dr6 & 0xF)) return EXCEPTION_CONTINUE_SEARCH;
    static thread_local bool inHandler = false;
    if (inHandler) { ep->ContextRecord->Dr6 = 0; return EXCEPTION_CONTINUE_EXECUTION; }
    inHandler = true;
    LONG r = WatchHandlerBody(ep);
    inHandler = false;
    return r;
}

extern "C" __declspec(dllexport) int DS1Mod_Watch(int slot, void* addr, int len, int rw)  // rw: 1 = write, 3 = read/write
{
    static bool installed = false;
    if (!installed) { AddVectoredExceptionHandler(1, WatchHandler); installed = true; }
    if (slot < 0 || slot > 3) return -1;

    const DWORD64 lenBits = len == 8 ? 2 : len == 2 ? 1 : len == 1 ? 0 : 3;
    const DWORD me = GetCurrentThreadId(), pid = GetCurrentProcessId();
    int armed = 0;

    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
    if (snap == INVALID_HANDLE_VALUE) return -1;
    THREADENTRY32 te = {};
    te.dwSize = sizeof(te);
    for (BOOL ok = Thread32First(snap, &te); ok; ok = Thread32Next(snap, &te))
    {
        if (te.th32OwnerProcessID != pid || te.th32ThreadID == me) continue;
        HANDLE h = OpenThread(THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT | THREAD_SET_CONTEXT, FALSE, te.th32ThreadID);
        if (!h) continue;
        if (SuspendThread(h) != static_cast<DWORD>(-1))
        {
            CONTEXT ctx = {};   // no heap use while the thread is suspended
            ctx.ContextFlags = CONTEXT_DEBUG_REGISTERS;
            if (GetThreadContext(h, &ctx))
            {
                ctx.Dr7 &= ~((3ULL << (slot * 2)) | (0xFULL << (16 + slot * 4)));
                if (addr)   // addr == nullptr clears the slot (used when a hot-reloaded mod unloads)
                {
                    (&ctx.Dr0)[slot] = reinterpret_cast<DWORD64>(addr);
                    ctx.Dr7 |= (1ULL << (slot * 2)) | (static_cast<DWORD64>(rw & 3) << (16 + slot * 4)) | (lenBits << (18 + slot * 4));
                }
                ctx.Dr6 = 0;
                if (SetThreadContext(h, &ctx)) ++armed;
            }
            ResumeThread(h);
        }
        CloseHandle(h);
    }
    CloseHandle(snap);
    return armed;
}

extern "C" __declspec(dllexport) int DS1Mod_ClearWatch(int slot) { return DS1Mod_Watch(slot, nullptr, 4, 1); }
extern "C" __declspec(dllexport) int DS1Mod_WatchWrite(int slot, void* addr, int len) { return DS1Mod_Watch(slot, addr, len, 1); }

static DWORD WINAPI WorkerThread(LPVOID)
{
    Log(L"WorkerThread started");

    Sleep(1000);
    Log(L"Sleep done, applying heap fix...");

    ApplyHeapFix();
    Log(L"Heap fix applied");

    // Suspend the main thread while patches are written to disk.
    // This prevents the game from reading files (params, FMGs, maps) before
    // the mod patcher has finished writing them. The main thread is resumed
    // immediately after InitModLoader returns.
    HANDLE hMain = OpenThread(THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT, FALSE, g_mainThreadId);
    if (hMain)
    {
        if (SuspendMainThreadSafely(hMain))
        {
            Log(L"Main thread suspended — patching...");
        }
        else
        {
            // Never found a safe moment: run without suspending rather than risk a deadlock.
            Log(L"WARNING: could not suspend the main thread safely — patches may race with game load");
            CloseHandle(hMain);
            hMain = nullptr;
        }
    }
    else
    {
        Log(L"WARNING: Could not open main thread handle — patches may race with game load");
    }

    wchar_t exePath[MAX_PATH];
    GetModuleFileNameW(nullptr, exePath, MAX_PATH);
    wchar_t* lastSlash = wcsrchr(exePath, L'\\');
    if (lastSlash) *lastSlash = L'\0';

    Log(L"Calling InitModLoader...");
    bool ok = InitModLoader(exePath);
    Log(ok ? L"InitModLoader succeeded" : L"InitModLoader FAILED");

    if (hMain)
    {
        ResumeThread(hMain);
        CloseHandle(hMain);
        Log(L"Main thread resumed — game loading proceeds");
    }

    return 0;
}

BOOL WINAPI DllMain(HMODULE hMod, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        // DllMain is called on the main thread — capture its ID so WorkerThread
        // can suspend it during the patch phase.
        g_mainThreadId = GetCurrentThreadId();
        DisableThreadLibraryCalls(hMod);

        // Open log before anything else so DisableArxan() can write to it.
        LogInit();
        AddVectoredExceptionHandler(1, CrashLogger);

        // Install the dearxan entry point hook NOW, before the main thread
        // leaves DllMain and runs the game's entry point. This is the only
        // window where we can intercept it. The hook fires asynchronously once
        // Arxan's own stubs finish; InitModLoader waits on g_arxanReady before
        // loading managed mods.
        DisableArxan();

        CreateThread(nullptr, 0, WorkerThread, nullptr, 0, nullptr);
    }
    return TRUE;
}

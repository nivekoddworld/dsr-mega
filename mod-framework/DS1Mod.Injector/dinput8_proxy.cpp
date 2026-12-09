#define WIN32_LEAN_AND_MEAN
#define DIRECTINPUT_VERSION 0x0800
#include <windows.h>
#include <dinput.h>

using DirectInput8Create_t = HRESULT(WINAPI*)(HINSTANCE, DWORD, REFIID, LPVOID*, LPUNKNOWN);
static DirectInput8Create_t g_realCreate = nullptr;

static void EnsureRealDInput8() {
    if (g_realCreate) return;
    wchar_t sysPath[MAX_PATH];
    GetSystemDirectoryW(sysPath, MAX_PATH);
    wcscat_s(sysPath, MAX_PATH, L"\\dinput8.dll");
    HMODULE real = LoadLibraryW(sysPath);
    if (real)
        g_realCreate = reinterpret_cast<DirectInput8Create_t>(GetProcAddress(real, "DirectInput8Create"));
}

// ── In-process synthetic mouse input ─────────────────────────────────────────
// The game reads its mouse through DirectInput, which reaches us because this DLL is the dinput8 proxy.
// We patch (once per vtable) IDirectInput8::CreateDevice to learn which device objects are the mouse, and
// IDirectInputDevice8::GetDeviceState to add a configurable relative motion to those. Nothing goes through
// the OS input queue: only this process's DirectInput reads are affected.
//   DS1Mod_SetMouseRate(dx, dy)  - counts added to the mouse's lX/lY on EVERY GetDeviceState call (0,0 = off)
//   DS1Mod_GetMouseTotals(&dx,&dy) - running totals of the real mouse lX/lY (excludes injected rate)
//   DS1Mod_GetMouseCalls()       - how many mouse GetDeviceState calls were seen (diagnostic: is the hook live?)

static volatile LONG g_mouseDx = 0, g_mouseDy = 0;
static volatile LONG g_mouseCalls = 0;
// Running totals of the REAL mouse motion (what the user's mouse reported, before any injected rate is added).
// A mod reads these every frame and subtracts the previous reading to get this frame's mouse delta.
static volatile LONG64 g_realDx = 0, g_realDy = 0;
extern "C" __declspec(dllexport) void DS1Mod_GetMouseTotals(long long* dx, long long* dy) { if (dx) *dx = g_realDx; if (dy) *dy = g_realDy; }
extern "C" __declspec(dllexport) void DS1Mod_SetMouseRate(int dx, int dy) { g_mouseDx = dx; g_mouseDy = dy; }
extern "C" __declspec(dllexport) int  DS1Mod_GetMouseCalls() { return g_mouseCalls; }

//   DS1Mod_PressKey(dik, polls)  - hold DirectInput key `dik` (e.g. 0x01 = Escape) down for the next `polls` keyboard reads
static volatile LONG g_keyDik = 0, g_keyPolls = 0;
extern "C" __declspec(dllexport) void DS1Mod_PressKey(int dik, int polls) { g_keyDik = dik; g_keyPolls = polls; }
static const GUID kSysKeyboard   = { 0x6F1D2B61, 0xD5A0, 0x11CF, { 0xBF, 0xC7, 0x44, 0x45, 0x53, 0x54, 0x00, 0x00 } };
static const GUID kSysKeyboardEm = { 0x6F1D2B81, 0xD5A0, 0x11CF, { 0xBF, 0xC7, 0x44, 0x45, 0x53, 0x54, 0x00, 0x00 } };
static void* g_kbDevices[8] = {};
static volatile LONG g_kbDeviceN = 0;
static bool IsKeyboardDevice(void* d) { LONG n = g_kbDeviceN; for (LONG i = 0; i < n && i < 8; ++i) if (g_kbDevices[i] == d) return true; return false; }

static const GUID kSysMouse   = { 0x6F1D2B60, 0xD5A0, 0x11CF, { 0xBF, 0xC7, 0x44, 0x45, 0x53, 0x54, 0x00, 0x00 } };
static const GUID kSysMouseEm = { 0x6F1D2B80, 0xD5A0, 0x11CF, { 0xBF, 0xC7, 0x44, 0x45, 0x53, 0x54, 0x00, 0x00 } };

static void* g_mouseDevices[8] = {};
static volatile LONG g_mouseDeviceN = 0;
static bool IsMouseDevice(void* d) { LONG n = g_mouseDeviceN; for (LONG i = 0; i < n && i < 8; ++i) if (g_mouseDevices[i] == d) return true; return false; }

// vtable slot hooks: [vtable] -> original
struct SlotHook { void** vtable; void* orig; };
static SlotHook g_createHooks[4], g_stateHooks[4];
static int g_createN = 0, g_stateN = 0;

static void* FindOrig(SlotHook* arr, int n, void** vt) { for (int i = 0; i < n; ++i) if (arr[i].vtable == vt) return arr[i].orig; return nullptr; }

static bool PatchSlot(void** vt, int slot, void* hook, SlotHook* arr, int& n) {
    if (FindOrig(arr, n, vt) || n >= 4) return false;
    DWORD old;
    if (!VirtualProtect(&vt[slot], sizeof(void*), PAGE_READWRITE, &old)) return false;
    arr[n].vtable = vt; arr[n].orig = vt[slot]; ++n;
    vt[slot] = hook;
    VirtualProtect(&vt[slot], sizeof(void*), old, &old);
    return true;
}

using GetDeviceState_t = HRESULT(STDMETHODCALLTYPE*)(void* self, DWORD cb, LPVOID data);
static HRESULT STDMETHODCALLTYPE Hook_GetDeviceState(void* self, DWORD cb, LPVOID data) {
    void** vt = *reinterpret_cast<void***>(self);
    auto orig = reinterpret_cast<GetDeviceState_t>(FindOrig(g_stateHooks, g_stateN, vt));
    HRESULT hr = orig ? orig(self, cb, data) : E_FAIL;
    if (SUCCEEDED(hr) && data && IsMouseDevice(self) && (cb == sizeof(DIMOUSESTATE) || cb == sizeof(DIMOUSESTATE2))) {
        InterlockedIncrement(&g_mouseCalls);
        auto* m = reinterpret_cast<DIMOUSESTATE*>(data);   // DIMOUSESTATE2 starts with the same lX, lY, lZ, rgbButtons layout
        InterlockedAdd64(&g_realDx, m->lX);
        InterlockedAdd64(&g_realDy, m->lY);
        m->lX += g_mouseDx;
        m->lY += g_mouseDy;
    }
    if (SUCCEEDED(hr) && data && cb == 256 && g_keyPolls > 0 && IsKeyboardDevice(self)) {
        reinterpret_cast<unsigned char*>(data)[g_keyDik & 0xFF] = 0x80;
        InterlockedDecrement(&g_keyPolls);
    }
    return hr;
}

using CreateDevice_t = HRESULT(STDMETHODCALLTYPE*)(void* self, REFGUID guid, void** ppDev, IUnknown* outer);
static HRESULT STDMETHODCALLTYPE Hook_CreateDevice(void* self, REFGUID guid, void** ppDev, IUnknown* outer) {
    void** vt = *reinterpret_cast<void***>(self);
    auto orig = reinterpret_cast<CreateDevice_t>(FindOrig(g_createHooks, g_createN, vt));
    HRESULT hr = orig ? orig(self, guid, ppDev, outer) : E_FAIL;
    if (SUCCEEDED(hr) && ppDev && *ppDev) {
        void* dev = *ppDev;
        void** dvt = *reinterpret_cast<void***>(dev);
        PatchSlot(dvt, 9 /*GetDeviceState*/, reinterpret_cast<void*>(&Hook_GetDeviceState), g_stateHooks, g_stateN);
        if (guid == kSysKeyboard || guid == kSysKeyboardEm) {
            LONG i = g_kbDeviceN;
            if (i < 8) { g_kbDevices[i] = dev; g_kbDeviceN = i + 1; }
        }
        if (guid == kSysMouse || guid == kSysMouseEm) {
            LONG i = g_mouseDeviceN;
            if (i < 8) { g_mouseDevices[i] = dev; g_mouseDeviceN = i + 1; }
        }
    }
    return hr;
}

extern "C" HRESULT WINAPI DirectInput8Create(HINSTANCE hinst, DWORD dwVersion, REFIID riidltf, LPVOID* ppvOut, LPUNKNOWN punkOuter) {
    EnsureRealDInput8();
    if (!g_realCreate) return E_FAIL;
    HRESULT hr = g_realCreate(hinst, dwVersion, riidltf, ppvOut, punkOuter);
    if (SUCCEEDED(hr) && ppvOut && *ppvOut)
        PatchSlot(*reinterpret_cast<void***>(*ppvOut), 3 /*CreateDevice*/, reinterpret_cast<void*>(&Hook_CreateDevice), g_createHooks, g_createN);
    return hr;
}
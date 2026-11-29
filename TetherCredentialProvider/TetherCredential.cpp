#ifndef WIN32_NO_STATUS
#include <ntstatus.h>
#define WIN32_NO_STATUS
#endif
#include <unknwn.h>
#include <wincrypt.h>
#include <bcrypt.h>
#include <winreg.h>
#include <sddl.h>
<<<<<<< HEAD
=======
#include <aclapi.h>
#pragma comment(lib, "advapi32.lib")
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
#include <vector>
#include <cstring>
#include <cstdarg>
#include "TetherCredential.h"
#include "TetherProvider.h"
#include "guid.h"
#include "TetherCredentialGlobals.h"

#pragma comment(lib, "bcrypt.lib")
#pragma comment(lib, "crypt32.lib")

<<<<<<< HEAD
#define WM_SIGNAL_CREDENTIALS_CHANGED (WM_USER + 101)
#define WM_PROMPT_COOLDOWN_TICK (WM_USER + 102)

=======
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
// Named event consumed by the communication service, which relays an
// UNLOCK_PROMPT frame to the paired phone over the TLS control channel.
static const wchar_t c_wszUnlockPromptEventName[] = L"Global\\TetherUnlockPromptRequested";
static const int c_promptCooldownSeconds = 3;

void WriteDebugLog(const wchar_t* format, ...);

<<<<<<< HEAD
=======
static bool IsHardenedVaultRegistryKey(HKEY key)
{
    if (key == nullptr) return false;

    PACL dacl = nullptr;
    PSECURITY_DESCRIPTOR securityDescriptor = nullptr;
    DWORD status = GetSecurityInfo(
        key,
        SE_REGISTRY_KEY,
        DACL_SECURITY_INFORMATION,
        nullptr,
        nullptr,
        &dacl,
        nullptr,
        &securityDescriptor);

    if (status != ERROR_SUCCESS || securityDescriptor == nullptr || dacl == nullptr)
    {
        if (securityDescriptor != nullptr) LocalFree(securityDescriptor);
        return false;
    }

    SECURITY_DESCRIPTOR_CONTROL control = 0;
    DWORD revision = 0;
    BOOL daclPresent = FALSE;
    BOOL daclDefaulted = FALSE;
    bool valid = GetSecurityDescriptorControl(securityDescriptor, &control, &revision) &&
        (control & SE_DACL_PROTECTED) != 0 &&
        GetSecurityDescriptorDacl(securityDescriptor, &daclPresent, &dacl, &daclDefaulted) &&
        daclPresent && dacl != nullptr;

    BYTE systemSidBuffer[SECURITY_MAX_SID_SIZE] = {};
    BYTE adminsSidBuffer[SECURITY_MAX_SID_SIZE] = {};
    DWORD systemSidSize = sizeof(systemSidBuffer);
    DWORD adminsSidSize = sizeof(adminsSidBuffer);
    PSID systemSid = systemSidBuffer;
    PSID adminsSid = adminsSidBuffer;

    valid = valid &&
        CreateWellKnownSid(WinLocalSystemSid, nullptr, systemSid, &systemSidSize) &&
        CreateWellKnownSid(WinBuiltinAdministratorsSid, nullptr, adminsSid, &adminsSidSize);

    bool systemFullControl = false;
    bool adminsFullControl = false;
    if (valid)
    {
        for (DWORD i = 0; i < dacl->AceCount; ++i)
        {
            void* rawAce = nullptr;
            if (!GetAce(dacl, i, &rawAce) || rawAce == nullptr)
            {
                valid = false;
                break;
            }

            auto* header = static_cast<ACE_HEADER*>(rawAce);
            if ((header->AceFlags & INHERITED_ACE) != 0)
            {
                valid = false;
                break;
            }

            if (header->AceType == ACCESS_ALLOWED_ACE_TYPE)
            {
                auto* ace = static_cast<ACCESS_ALLOWED_ACE*>(rawAce);
                PSID sid = &ace->SidStart;
                if (EqualSid(sid, systemSid))
                {
                    systemFullControl = (ace->Mask & KEY_ALL_ACCESS) == KEY_ALL_ACCESS;
                }
                else if (EqualSid(sid, adminsSid))
                {
                    adminsFullControl = (ace->Mask & KEY_ALL_ACCESS) == KEY_ALL_ACCESS;
                }
                else
                {
                    // No other principal may have an allow ACE on the machine vault.
                    valid = false;
                    break;
                }
            }
            else if (header->AceType != ACCESS_DENIED_ACE_TYPE)
            {
                valid = false;
                break;
            }
        }
    }

    LocalFree(securityDescriptor);
    return valid && systemFullControl && adminsFullControl;
}


static bool IsTrustedKernelObjectOwner(HANDLE hObject)
{
    if (!hObject) return false;
    PSID pOwner = nullptr;
    PSECURITY_DESCRIPTOR pSecDesc = nullptr;
    DWORD dwRes = GetSecurityInfo(hObject, SE_KERNEL_OBJECT, OWNER_SECURITY_INFORMATION, &pOwner, nullptr, nullptr, nullptr, &pSecDesc);
    bool isTrusted = false;
    if (dwRes == ERROR_SUCCESS && pOwner != nullptr)
    {
        if (IsWellKnownSid(pOwner, WinLocalSystemSid) || IsWellKnownSid(pOwner, WinBuiltinAdministratorsSid))
        {
            isTrusted = true;
        }
    }
    if (pSecDesc != nullptr)
    {
        LocalFree(pSecDesc);
    }
    return isTrusted;
}

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
static HBITMAP CreateFallbackLogoBitmap(int cx, int cy)
{
    BITMAPINFO bmi = {};
    bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bmi.bmiHeader.biWidth = cx;
    bmi.bmiHeader.biHeight = -cy;
    bmi.bmiHeader.biPlanes = 1;
    bmi.bmiHeader.biBitCount = 32;
    bmi.bmiHeader.biCompression = BI_RGB;

    void* bits = nullptr;
    HBITMAP hbmp = CreateDIBSection(nullptr, &bmi, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (!hbmp) return nullptr;

    HDC dc = CreateCompatibleDC(nullptr);
    HGDIOBJ old = SelectObject(dc, hbmp);

    RECT rc = { 0, 0, cx, cy };
    HBRUSH bg = CreateSolidBrush(RGB(0x00, 0x78, 0xD4));
    FillRect(dc, &rc, bg);
    DeleteObject(bg);

    int pw = cx / 3;
    int ph = cy / 2;
    RECT prc = { (cx - pw) / 2, (cy - ph) / 2, (cx + pw) / 2, (cy + ph) / 2 };
    HBRUSH wb = CreateSolidBrush(RGB(255, 255, 255));
    FillRect(dc, &prc, wb);
    DeleteObject(wb);

    HBRUSH bb = CreateSolidBrush(RGB(0x00, 0x78, 0xD4));
    RECT slot = { prc.left + pw / 3, prc.top + ph / 10, prc.right - pw / 3, prc.top + ph / 6 };
    FillRect(dc, &slot, bb);
    DeleteObject(bb);

    SelectObject(dc, old);
    DeleteDC(dc);
    return hbmp;
}

<<<<<<< HEAD
CSampleCredential::CSampleCredential() :
=======
CTetherCredential::CTetherCredential() :
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    _cRef(1),
    _pCredProvCredentialEvents(nullptr),
    _pszUserSid(nullptr),
    _pszQualifiedUserName(nullptr),
    _fIsLocalUser(false),
<<<<<<< HEAD
    _fChecked(false),
    _fShowControls(false),
    _dwComboIndex(0),
    _dwSelectedMethod(0),
    _fBypassEnabled(false),
    _pszStoredPasswordHash(nullptr),
    _cpus(CPUS_INVALID),
    _pProvider(nullptr),
    _hWndMessage(nullptr),
    _hAppEvent(nullptr),
    _hScreenEvent(nullptr),
    _hWaitApp(nullptr),
    _hWaitScreen(nullptr),
    _isValid(true)
{
=======
    _cpus(CPUS_INVALID),
    _pProvider(nullptr),
    _hAppEvent(nullptr),
    _hWaitApp(nullptr),
    _pCooldownTimer(nullptr),
    _pStatusTimer(nullptr),
    _isValid(true),
    _dwFallbackAuthType(TAM_PHONE_APP),
    _availableMethods({ TAM_PHONE_APP }),
    _dwSelectedMethodIndex(0)
{
    InitializeCriticalSection(&_csCredentialEvents);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    DllAddRef();
    ZeroMemory(_rgCredProvFieldDescriptors, sizeof(_rgCredProvFieldDescriptors));
    ZeroMemory(_rgFieldStatePairs, sizeof(_rgFieldStatePairs));
    ZeroMemory(_rgFieldStrings, sizeof(_rgFieldStrings));
}

<<<<<<< HEAD
CSampleCredential::~CSampleCredential()
{
    _isValid.store(false);

    if (_hWaitApp)
    {
        UnregisterWait(_hWaitApp);
        _hWaitApp = nullptr;
    }
    if (_hWaitScreen)
    {
        UnregisterWait(_hWaitScreen);
        _hWaitScreen = nullptr;
    }
    Sleep(100);

    if (_hAppEvent) CloseHandle(_hAppEvent);
    if (_hScreenEvent) CloseHandle(_hScreenEvent);
=======
CTetherCredential::~CTetherCredential()
{
    _isValid.store(false);

    if (_pStatusTimer)
    {
        SetThreadpoolTimer(_pStatusTimer, nullptr, 0, 0);
        WaitForThreadpoolTimerCallbacks(_pStatusTimer, TRUE);
        CloseThreadpoolTimer(_pStatusTimer);
        _pStatusTimer = nullptr;
    }

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    if (_pCooldownTimer)
    {
        SetThreadpoolTimer(_pCooldownTimer, nullptr, 0, 0);
        WaitForThreadpoolTimerCallbacks(_pCooldownTimer, TRUE);
        CloseThreadpoolTimer(_pCooldownTimer);
        _pCooldownTimer = nullptr;
    }
<<<<<<< HEAD
    _DestroyMessageWindow();
=======

    if (_hWaitApp)
    {
        UnregisterWaitEx(_hWaitApp, NULL);
        _hWaitApp = nullptr;
    }

    if (_hAppEvent)
    {
        CloseHandle(_hAppEvent);
        _hAppEvent = nullptr;
    }

    EnterCriticalSection(&_csCredentialEvents);
    if (_pCredProvCredentialEvents)
    {
        _pCredProvCredentialEvents->Release();
        _pCredProvCredentialEvents = nullptr;
    }
    LeaveCriticalSection(&_csCredentialEvents);
    DeleteCriticalSection(&_csCredentialEvents);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4

    if (_rgFieldStrings[SFI_PASSWORD])
    {
        size_t len = wcslen(_rgFieldStrings[SFI_PASSWORD]);
        SecureZeroMemory(_rgFieldStrings[SFI_PASSWORD], len * sizeof(WCHAR));
    }
    for (int i = 0; i < ARRAYSIZE(_rgFieldStrings); i++)
    {
        CoTaskMemFree(_rgFieldStrings[i]);
        CoTaskMemFree(_rgCredProvFieldDescriptors[i].pszLabel);
    }
<<<<<<< HEAD
    CoTaskMemFree(_pszStoredPasswordHash);
=======
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    CoTaskMemFree(_pszUserSid);
    CoTaskMemFree(_pszQualifiedUserName);
    DllRelease();
}

<<<<<<< HEAD
LRESULT CALLBACK CSampleCredential::WebAuthMsgProc(HWND hWnd, UINT uMsg, WPARAM wParam, LPARAM lParam)
{
    // WM_NCCREATE carries the lpParam passed to CreateWindowExW ('this'); stashed
    // here so messages that don't route it explicitly (WM_TIMER) can find the owner.
    if (uMsg == WM_NCCREATE)
    {
        CSampleCredential* pThis = reinterpret_cast<CSampleCredential*>(
            reinterpret_cast<LPCREATESTRUCTW>(lParam)->lpCreateParams);
        SetWindowLongPtrW(hWnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(pThis));
        return DefWindowProcW(hWnd, uMsg, wParam, lParam);
    }

    auto pThis = reinterpret_cast<CSampleCredential*>(GetWindowLongPtrW(hWnd, GWLP_USERDATA));

    if (uMsg == WM_SIGNAL_CREDENTIALS_CHANGED)
    {
        if (pThis && pThis->_pProvider)
            pThis->_pProvider->SignalCredentialsChanged();
        return 0;
    }
    if (uMsg == WM_PROMPT_COOLDOWN_TICK)
    {
        if (pThis) pThis->_OnCooldownTick();
        return 0;
    }
    return DefWindowProcW(hWnd, uMsg, wParam, lParam);
}

HRESULT CSampleCredential::Initialize(CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus,
=======
ICredentialProviderCredentialEvents* CTetherCredential::_GetCredentialEventsSafe()
{
    ICredentialProviderCredentialEvents* pEvents = nullptr;
    EnterCriticalSection(&_csCredentialEvents);
    if (_pCredProvCredentialEvents != nullptr)
    {
        pEvents = _pCredProvCredentialEvents;
        pEvents->AddRef();
    }
    LeaveCriticalSection(&_csCredentialEvents);
    return pEvents;
}

HRESULT CTetherCredential::Initialize(CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus,
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    const CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR* rgcpfd,
    const FIELD_STATE_PAIR* rgfsp,
    ICredentialProviderUser* pcpUser)
{
<<<<<<< HEAD
    if (!pcpUser) return E_INVALIDARG;

    HRESULT hr = S_OK;
    _cpus = cpus;

    GUID guidProvider;
    pcpUser->GetProviderID(&guidProvider);
    _fIsLocalUser = (guidProvider == Identity_LocalUserProvider);

    _dwSelectedMethod = 0;
    g_dwSelectedMethod.store(0);

    for (DWORD i = 0; SUCCEEDED(hr) && i < ARRAYSIZE(_rgCredProvFieldDescriptors); i++)
    {
        _rgFieldStatePairs[i] = rgfsp[i];
        hr = FieldDescriptorCopy(rgcpfd[i], &_rgCredProvFieldDescriptors[i]);
    }

    _rgFieldStatePairs[SFI_METHOD_COMBOBOX].cpfs = CPFS_HIDDEN;
    _rgFieldStatePairs[SFI_PASSWORD].cpfs = CPFS_HIDDEN;
    _rgFieldStatePairs[SFI_METHOD_LABEL].cpfs = CPFS_DISPLAY_IN_SELECTED_TILE;
    _rgFieldStatePairs[SFI_SUBMIT_BUTTON].cpfs = CPFS_DISPLAY_IN_SELECTED_TILE;
    _rgFieldStatePairs[SFI_LOGONSTATUS_TEXT].cpfs = CPFS_DISPLAY_IN_SELECTED_TILE;

    if (SUCCEEDED(hr)) hr = SHStrDupW(L"Tether Pro Gateway", &_rgFieldStrings[SFI_LABEL]);
=======
    try
    {
        if (!pcpUser || !rgcpfd || !rgfsp) return E_INVALIDARG;

        HRESULT hr = S_OK;
        _cpus = cpus;

        GUID guidProvider;
        pcpUser->GetProviderID(&guidProvider);
        _fIsLocalUser = (guidProvider == Identity_LocalUserProvider);

        g_dwSelectedMethod.store(0);

        for (DWORD i = 0; SUCCEEDED(hr) && i < ARRAYSIZE(_rgCredProvFieldDescriptors); i++)
        {
            _rgFieldStatePairs[i] = rgfsp[i];
            hr = FieldDescriptorCopy(rgcpfd[i], &_rgCredProvFieldDescriptors[i]);
        }

        _LoadFallbackAuthConfiguration();

    _rgFieldStatePairs[SFI_METHOD_LABEL].cpfs = CPFS_DISPLAY_IN_SELECTED_TILE;
    _rgFieldStatePairs[SFI_SUBMIT_BUTTON].cpfs = CPFS_DISPLAY_IN_SELECTED_TILE;
    _rgFieldStatePairs[SFI_LOGONSTATUS_TEXT].cpfs = CPFS_DISPLAY_IN_SELECTED_TILE;
    _rgFieldStatePairs[SFI_UNLOCK_PROMPT_BUTTON].cpfs = CPFS_HIDDEN;
    _rgFieldStatePairs[SFI_SERVICE_ACTION_BUTTON].cpfs = CPFS_DISPLAY_IN_SELECTED_TILE;

    // Determine initial service and phone connection status synchronously
    bool isServiceRunning = false;
    SC_HANDLE hSCM = OpenSCManagerW(nullptr, nullptr, SC_MANAGER_CONNECT);
    if (hSCM)
    {
        SC_HANDLE hSvc = OpenServiceW(hSCM, L"TetherCommService", SERVICE_QUERY_STATUS);
        if (hSvc)
        {
            SERVICE_STATUS_PROCESS ssp = {};
            DWORD bytesNeeded = 0;
            if (QueryServiceStatusEx(hSvc, SC_STATUS_PROCESS_INFO, reinterpret_cast<LPBYTE>(&ssp), sizeof(ssp), &bytesNeeded))
            {
                isServiceRunning = (ssp.dwCurrentState == SERVICE_RUNNING);
            }
            CloseServiceHandle(hSvc);
        }
        CloseServiceHandle(hSCM);
    }
    _fServiceRunning.store(isServiceRunning);
    _prevServiceRunning.store(isServiceRunning);

    bool isPhoneConnected = false;
    if (isServiceRunning)
    {
        HANDLE hPhone = OpenEventW(SYNCHRONIZE | READ_CONTROL, FALSE, L"Global\\TetherPhoneConnected");
        if (hPhone)
        {
            if (IsTrustedKernelObjectOwner(hPhone))
            {
                isPhoneConnected = (WaitForSingleObject(hPhone, 0) == WAIT_OBJECT_0);
            }
            CloseHandle(hPhone);
        }
    }
    _fPhoneConnected.store(isPhoneConnected);
    _prevPhoneConnected.store(isPhoneConnected);

    PCWSTR pszInitialStatus = !isServiceRunning ? L"Tether service is not running" :
                              (isPhoneConnected ? L"Phone: Connected" : L"Phone: Disconnected");

    if (SUCCEEDED(hr)) hr = SHStrDupW(L"Tether", &_rgFieldStrings[SFI_LABEL]);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    if (SUCCEEDED(hr)) hr = SHStrDupW(L"Sign in using Tether", &_rgFieldStrings[SFI_LARGE_TEXT]);
    if (SUCCEEDED(hr)) hr = SHStrDupW(L"Open the Tether app on your phone and tap 'Unlock PC'", &_rgFieldStrings[SFI_METHOD_LABEL]);
    if (SUCCEEDED(hr)) hr = SHStrDupW(L"Unlock via Phone App", &_rgFieldStrings[SFI_METHOD_COMBOBOX]);
    if (SUCCEEDED(hr)) hr = SHStrDupW(L"", &_rgFieldStrings[SFI_PASSWORD]);
    if (SUCCEEDED(hr)) hr = SHStrDupW(L"Unlock", &_rgFieldStrings[SFI_SUBMIT_BUTTON]);
<<<<<<< HEAD
    if (SUCCEEDED(hr)) hr = SHStrDupW(L"Waiting for the Tether app on your phone...", &_rgFieldStrings[SFI_LOGONSTATUS_TEXT]);
    if (SUCCEEDED(hr)) hr = SHStrDupW(L"Send unlock prompt to phone", &_rgFieldStrings[SFI_UNLOCK_PROMPT_BUTTON]);

    if (SUCCEEDED(hr)) hr = pcpUser->GetStringValue(PKEY_Identity_QualifiedUserName, &_pszQualifiedUserName);
    if (SUCCEEDED(hr)) hr = pcpUser->GetSid(&_pszUserSid);

    _CreateMessageWindow();
    _StartBackgroundIPCListeners();

    return hr;
}

HRESULT CSampleCredential::LoadStoredPasswordHashFromTpm()
{
    HRESULT hr = S_FALSE;
    HKEY hKey;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider", 0, KEY_READ, &hKey) == ERROR_SUCCESS)
    {
        WCHAR szHash[512];
        DWORD dwSize = sizeof(szHash);
        if (RegQueryValueExW(hKey, L"PasswordHash", nullptr, nullptr, (LPBYTE)szHash, &dwSize) == ERROR_SUCCESS)
            hr = SHStrDupW(szHash, &_pszStoredPasswordHash);
        RegCloseKey(hKey);
    }
    if (FAILED(hr))
        hr = SHStrDupW(L"", &_pszStoredPasswordHash);
    return hr;
}

HRESULT CSampleCredential::Advise(ICredentialProviderCredentialEvents* pcpce)
{
    try
    {
        if (_pCredProvCredentialEvents) _pCredProvCredentialEvents->Release();
        return pcpce->QueryInterface(IID_PPV_ARGS(&_pCredProvCredentialEvents));
=======
    if (SUCCEEDED(hr)) hr = SHStrDupW(pszInitialStatus, &_rgFieldStrings[SFI_LOGONSTATUS_TEXT]);
    if (SUCCEEDED(hr)) hr = SHStrDupW(L"Send unlock prompt to phone", &_rgFieldStrings[SFI_UNLOCK_PROMPT_BUTTON]);
    if (SUCCEEDED(hr)) hr = SHStrDupW(!isServiceRunning ? L"Start Tether Service" : L"Restart Tether Service", &_rgFieldStrings[SFI_SERVICE_ACTION_BUTTON]);

    if (isPhoneConnected)
    {
        _rgFieldStatePairs[SFI_UNLOCK_PROMPT_BUTTON].cpfs = CPFS_DISPLAY_IN_SELECTED_TILE;
    }

    // Retrieve user SID and qualified name robustly
    pcpUser->GetSid(&_pszUserSid);
    if (!_pszUserSid)
    {
        PWSTR pszPrimarySid = nullptr;
        if (SUCCEEDED(pcpUser->GetStringValue(PKEY_Identity_PrimarySid, &pszPrimarySid)) && pszPrimarySid)
        {
            _pszUserSid = pszPrimarySid;
        }
    }

    if (FAILED(pcpUser->GetStringValue(PKEY_Identity_QualifiedUserName, &_pszQualifiedUserName)) || !_pszQualifiedUserName)
    {
        pcpUser->GetStringValue(PKEY_Identity_UserName, &_pszQualifiedUserName);
    }

    _StartBackgroundIPCListeners();

    _pStatusTimer = CreateThreadpoolTimer(CTetherCredential::_OnStatusTimerFired, this, nullptr);
    if (_pStatusTimer)
    {
        LONG64 due100ns = -15000000LL; // 1500ms
        FILETIME ftDue = *reinterpret_cast<FILETIME*>(&due100ns);
        SetThreadpoolTimer(_pStatusTimer, &ftDue, 1500, 0);
    }

    return hr;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

<<<<<<< HEAD
HRESULT CSampleCredential::UnAdvise()
{
    try
    {
        if (_pCredProvCredentialEvents) _pCredProvCredentialEvents->Release();
        _pCredProvCredentialEvents = nullptr;
=======
HRESULT CTetherCredential::Advise(ICredentialProviderCredentialEvents* pcpce)
{
    try
    {
        EnterCriticalSection(&_csCredentialEvents);
        if (_pCredProvCredentialEvents)
        {
            _pCredProvCredentialEvents->Release();
            _pCredProvCredentialEvents = nullptr;
        }
        HRESULT hr = E_INVALIDARG;
        if (pcpce)
        {
            hr = pcpce->QueryInterface(IID_PPV_ARGS(&_pCredProvCredentialEvents));
        }
        LeaveCriticalSection(&_csCredentialEvents);
        return hr;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

HRESULT CTetherCredential::UnAdvise()
{
    try
    {
        EnterCriticalSection(&_csCredentialEvents);
        if (_pCredProvCredentialEvents)
        {
            _pCredProvCredentialEvents->Release();
            _pCredProvCredentialEvents = nullptr;
        }
        LeaveCriticalSection(&_csCredentialEvents);
        _pProvider = nullptr;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        return S_OK;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

<<<<<<< HEAD
HRESULT CSampleCredential::SetSelected(BOOL* pbAutoLogon)
{
    try
    {
=======
HRESULT CTetherCredential::SetSelected(BOOL* pbAutoLogon)
{
    try
    {
        if (!pbAutoLogon) return E_POINTER;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        *pbAutoLogon = FALSE;
        return S_OK;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

<<<<<<< HEAD
HRESULT CSampleCredential::SetDeselected()
=======
HRESULT CTetherCredential::SetDeselected()
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
{
    return S_OK;
}

<<<<<<< HEAD
HRESULT CSampleCredential::GetFieldState(DWORD dwFieldID,
=======
HRESULT CTetherCredential::GetFieldState(DWORD dwFieldID,
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    CREDENTIAL_PROVIDER_FIELD_STATE* pcpfs,
    CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE* pcpfis)
{
    try
    {
<<<<<<< HEAD
=======
        if (!pcpfs || !pcpfis) return E_POINTER;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        if (dwFieldID < ARRAYSIZE(_rgFieldStatePairs))
        {
            *pcpfs = _rgFieldStatePairs[dwFieldID].cpfs;
            *pcpfis = _rgFieldStatePairs[dwFieldID].cpfis;
            return S_OK;
        }
        return E_INVALIDARG;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

<<<<<<< HEAD
HRESULT CSampleCredential::GetStringValue(DWORD dwFieldID, PWSTR* ppwsz)
{
    try
    {
=======
HRESULT CTetherCredential::GetStringValue(DWORD dwFieldID, PWSTR* ppwsz)
{
    try
    {
        if (!ppwsz) return E_POINTER;
        *ppwsz = nullptr;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        if (dwFieldID < ARRAYSIZE(_rgCredProvFieldDescriptors))
            return SHStrDupW(_rgFieldStrings[dwFieldID] ? _rgFieldStrings[dwFieldID] : L"", ppwsz);
        return E_INVALIDARG;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

<<<<<<< HEAD
HRESULT CSampleCredential::GetBitmapValue(DWORD dwFieldID, HBITMAP* phbmp)
{
    try
    {
=======
HRESULT CTetherCredential::GetBitmapValue(DWORD dwFieldID, HBITMAP* phbmp)
{
    try
    {
        if (!phbmp) return E_POINTER;
        *phbmp = nullptr;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        if (dwFieldID != SFI_TILEIMAGE)
            return E_INVALIDARG;

        HBITMAP hbmp = LoadBitmap(HINST_THISDLL, MAKEINTRESOURCE(IDB_TILE_IMAGE));
        if (!hbmp)
            hbmp = CreateFallbackLogoBitmap(128, 128);

        if (!hbmp)
            return HRESULT_FROM_WIN32(GetLastError());

        *phbmp = hbmp;
        return S_OK;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

<<<<<<< HEAD
HRESULT CSampleCredential::GetSubmitButtonValue(DWORD dwFieldID, DWORD* pdwAdjacentTo)
{
    try
    {
=======
HRESULT CTetherCredential::GetSubmitButtonValue(DWORD dwFieldID, DWORD* pdwAdjacentTo)
{
    try
    {
        if (!pdwAdjacentTo) return E_POINTER;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        if (dwFieldID == SFI_SUBMIT_BUTTON)
        {
            *pdwAdjacentTo = SFI_METHOD_LABEL;
            return S_OK;
        }
        return E_INVALIDARG;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

<<<<<<< HEAD
HRESULT CSampleCredential::SetStringValue(DWORD dwFieldID, PCWSTR pwz)
=======
HRESULT CTetherCredential::SetStringValue(DWORD dwFieldID, PCWSTR pwz)
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
{
    try
    {
        if (dwFieldID < ARRAYSIZE(_rgCredProvFieldDescriptors) &&
            (_rgCredProvFieldDescriptors[dwFieldID].cpft == CPFT_EDIT_TEXT ||
                _rgCredProvFieldDescriptors[dwFieldID].cpft == CPFT_PASSWORD_TEXT))
        {
<<<<<<< HEAD
            CoTaskMemFree(_rgFieldStrings[dwFieldID]);
            return SHStrDupW(pwz, &_rgFieldStrings[dwFieldID]);
=======
            if (_rgFieldStrings[dwFieldID])
            {
                if (dwFieldID == SFI_PASSWORD)
                {
                    SecureZeroMemory(_rgFieldStrings[dwFieldID], wcslen(_rgFieldStrings[dwFieldID]) * sizeof(WCHAR));
                }
                CoTaskMemFree(_rgFieldStrings[dwFieldID]);
                _rgFieldStrings[dwFieldID] = nullptr;
            }
            return SHStrDupW(pwz ? pwz : L"", &_rgFieldStrings[dwFieldID]);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        }
        return E_INVALIDARG;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

<<<<<<< HEAD
HRESULT CSampleCredential::GetCheckboxValue(DWORD, BOOL*, PWSTR*) { return E_INVALIDARG; }
HRESULT CSampleCredential::SetCheckboxValue(DWORD, BOOL) { return E_INVALIDARG; }

HRESULT CSampleCredential::GetComboBoxValueCount(DWORD dwFieldID, DWORD* pcItems, DWORD* pdwSelectedItem)
=======
HRESULT CTetherCredential::GetCheckboxValue(DWORD, BOOL*, PWSTR*) { return E_INVALIDARG; }
HRESULT CTetherCredential::SetCheckboxValue(DWORD, BOOL) { return E_INVALIDARG; }

HRESULT CTetherCredential::GetComboBoxValueCount(DWORD dwFieldID, DWORD* pcItems, DWORD* pdwSelectedItem)
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
{
    try
    {
        if (dwFieldID == SFI_METHOD_COMBOBOX)
        {
<<<<<<< HEAD
            *pcItems = 1;
            *pdwSelectedItem = 0;
=======
            if (!pcItems || !pdwSelectedItem) return E_POINTER;
            *pcItems = static_cast<DWORD>(_availableMethods.size());
            *pdwSelectedItem = _dwSelectedMethodIndex;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
            return S_OK;
        }
        return E_INVALIDARG;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

<<<<<<< HEAD
HRESULT CSampleCredential::GetComboBoxValueAt(DWORD dwFieldID, DWORD dwItem, PWSTR* ppwszItem)
{
    try
    {
        if (dwFieldID == SFI_METHOD_COMBOBOX && dwItem == 0)
            return SHStrDupW(L"Unlock via Phone App", ppwszItem);
=======
HRESULT CTetherCredential::GetComboBoxValueAt(DWORD dwFieldID, DWORD dwItem, PWSTR* ppwszItem)
{
    try
    {
        if (!ppwszItem) return E_POINTER;
        *ppwszItem = nullptr;
        if (dwFieldID == SFI_METHOD_COMBOBOX && dwItem < _availableMethods.size())
        {
            DWORD method = _availableMethods[dwItem];
            if (method < ARRAYSIZE(s_rgUnlockMethodStrings))
            {
                return SHStrDupW(s_rgUnlockMethodStrings[method], ppwszItem);
            }
            return E_FAIL;
        }
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        return E_INVALIDARG;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

<<<<<<< HEAD
HRESULT CSampleCredential::SetComboBoxSelectedValue(DWORD dwFieldID, DWORD)
=======
HRESULT CTetherCredential::SetComboBoxSelectedValue(DWORD dwFieldID, DWORD dwSelectedItem)
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
{
    try
    {
        if (dwFieldID == SFI_METHOD_COMBOBOX)
        {
<<<<<<< HEAD
            _dwSelectedMethod = 0;
            g_dwSelectedMethod.store(0);
=======
            if (dwSelectedItem >= _availableMethods.size())
            {
                return E_INVALIDARG;
            }

            _dwSelectedMethodIndex = dwSelectedItem;
            DWORD method = _availableMethods[dwSelectedItem];
            g_dwSelectedMethod.store(method);

            ICredentialProviderCredentialEvents* pEvents = _GetCredentialEventsSafe();

            if (method == TAM_PHONE_APP)
            {
                _rgFieldStatePairs[SFI_PASSWORD].cpfs = CPFS_HIDDEN;
                _rgFieldStatePairs[SFI_UNLOCK_PROMPT_BUTTON].cpfs = _fPhoneConnected.load() ? CPFS_DISPLAY_IN_SELECTED_TILE : CPFS_HIDDEN;
                _rgFieldStatePairs[SFI_SERVICE_ACTION_BUTTON].cpfs = CPFS_DISPLAY_IN_SELECTED_TILE;

                CoTaskMemFree(_rgFieldStrings[SFI_METHOD_LABEL]);
                _rgFieldStrings[SFI_METHOD_LABEL] = nullptr;
                SHStrDupW(L"Open the Tether app on your phone and tap 'Unlock PC'", &_rgFieldStrings[SFI_METHOD_LABEL]);

                if (pEvents)
                {
                    pEvents->SetFieldState(this, SFI_PASSWORD, CPFS_HIDDEN);
                    pEvents->SetFieldState(this, SFI_UNLOCK_PROMPT_BUTTON, _rgFieldStatePairs[SFI_UNLOCK_PROMPT_BUTTON].cpfs);
                    pEvents->SetFieldState(this, SFI_SERVICE_ACTION_BUTTON, CPFS_DISPLAY_IN_SELECTED_TILE);
                    pEvents->SetFieldString(this, SFI_METHOD_LABEL, _rgFieldStrings[SFI_METHOD_LABEL]);
                    pEvents->SetFieldComboBoxSelectedItem(this, SFI_METHOD_COMBOBOX, dwSelectedItem);
                }
            }
            else
            {
                _rgFieldStatePairs[SFI_PASSWORD].cpfs = CPFS_DISPLAY_IN_SELECTED_TILE;
                _rgFieldStatePairs[SFI_UNLOCK_PROMPT_BUTTON].cpfs = CPFS_HIDDEN;
                _rgFieldStatePairs[SFI_SERVICE_ACTION_BUTTON].cpfs = CPFS_HIDDEN;

                CoTaskMemFree(_rgFieldStrings[SFI_METHOD_LABEL]);
                _rgFieldStrings[SFI_METHOD_LABEL] = nullptr;
                if (method == TAM_FALLBACK_PIN)
                {
                    SHStrDupW(L"Enter Fallback PIN to unlock PC", &_rgFieldStrings[SFI_METHOD_LABEL]);
                }
                else
                {
                    SHStrDupW(L"Enter Fallback Password to unlock PC", &_rgFieldStrings[SFI_METHOD_LABEL]);
                }

                if (pEvents)
                {
                    pEvents->SetFieldState(this, SFI_PASSWORD, CPFS_DISPLAY_IN_SELECTED_TILE);
                    pEvents->SetFieldInteractiveState(this, SFI_PASSWORD, CPFIS_FOCUSED);
                    pEvents->SetFieldState(this, SFI_UNLOCK_PROMPT_BUTTON, CPFS_HIDDEN);
                    pEvents->SetFieldState(this, SFI_SERVICE_ACTION_BUTTON, CPFS_HIDDEN);
                    pEvents->SetFieldString(this, SFI_METHOD_LABEL, _rgFieldStrings[SFI_METHOD_LABEL]);
                    pEvents->SetFieldComboBoxSelectedItem(this, SFI_METHOD_COMBOBOX, dwSelectedItem);
                }
            }

            if (pEvents)
            {
                pEvents->Release();
            }

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
            return S_OK;
        }
        return E_INVALIDARG;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

<<<<<<< HEAD
HRESULT CSampleCredential::_PackActualPasswordCredential(
=======
HRESULT CTetherCredential::_PackActualPasswordCredential(
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
    CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs,
    PCWSTR pszPassword)
{
<<<<<<< HEAD
    HRESULT hr = E_FAIL;
    *pcpgsr = CPGSR_NO_CREDENTIAL_NOT_FINISHED;

    PWSTR pszDomain = nullptr;
    PWSTR pszUsername = nullptr;

    if (_pszQualifiedUserName)
    {
        if (wcsstr(_pszQualifiedUserName, L"MicrosoftAccount\\") == _pszQualifiedUserName)
        {
            hr = SHStrDupW(L"MicrosoftAccount", &pszDomain);
            if (SUCCEEDED(hr))
            {
                hr = SHStrDupW(_pszQualifiedUserName + 17, &pszUsername);
            }
        }
        else
        {
            const wchar_t* pchWhack = wcschr(_pszQualifiedUserName, L'\\');
            if (pchWhack)
            {
                size_t lenDomain = pchWhack - _pszQualifiedUserName;
                pszDomain = (PWSTR)CoTaskMemAlloc((lenDomain + 1) * sizeof(WCHAR));
                if (pszDomain)
                {
                    wcsncpy_s(pszDomain, lenDomain + 1, _pszQualifiedUserName, lenDomain);
                    hr = SHStrDupW(pchWhack + 1, &pszUsername);
                }
                else hr = E_OUTOFMEMORY;
            }
            else
            {
                const wchar_t* pchAt = wcschr(_pszQualifiedUserName, L'@');
                if (pchAt)
                {
                    size_t lenUser = pchAt - _pszQualifiedUserName;
                    pszUsername = (PWSTR)CoTaskMemAlloc((lenUser + 1) * sizeof(WCHAR));
                    if (pszUsername)
                    {
                        wcsncpy_s(pszUsername, lenUser + 1, _pszQualifiedUserName, lenUser);
                        hr = SHStrDupW(pchAt + 1, &pszDomain);
                    }
                    else hr = E_OUTOFMEMORY;
                }
                else
                {
                    WCHAR computerName[MAX_COMPUTERNAME_LENGTH + 1];
                    DWORD size = ARRAYSIZE(computerName);
                    if (!GetComputerNameW(computerName, &size))
                        wcscpy_s(computerName, L".");

                    hr = SHStrDupW(computerName, &pszDomain);
                    if (SUCCEEDED(hr))
                    {
                        hr = SHStrDupW(_pszQualifiedUserName, &pszUsername);
                    }
                }
            }
        }
    }

    if (SUCCEEDED(hr) && pszUsername)
    {
        PWSTR pwzProtectedPassword = nullptr;
        hr = ProtectIfNecessaryAndCopyPassword(pszPassword, _cpus, &pwzProtectedPassword);
        if (SUCCEEDED(hr))
        {
            KERB_INTERACTIVE_UNLOCK_LOGON kiul;
            ZeroMemory(&kiul, sizeof(kiul));
            hr = KerbInteractiveUnlockLogonInit(pszDomain, pszUsername, pwzProtectedPassword, _cpus, &kiul);
            if (SUCCEEDED(hr))
            {
                hr = KerbInteractiveUnlockLogonPack(kiul, &pcpcs->rgbSerialization, &pcpcs->cbSerialization);
                if (SUCCEEDED(hr))
                {
                    ULONG ulAuthPackage = 0;
                    hr = RetrieveNegotiateAuthPackage(&ulAuthPackage);
                    if (SUCCEEDED(hr))
                    {
                        pcpcs->ulAuthenticationPackage = ulAuthPackage;
                        pcpcs->clsidCredentialProvider = CLSID_CSample;
                        *pcpgsr = CPGSR_RETURN_CREDENTIAL_FINISHED;
                        hr = S_OK;
                    }
                }
            }
            CoTaskMemFree(pwzProtectedPassword);
        }
        CoTaskMemFree(pszDomain);
        CoTaskMemFree(pszUsername);
    }
    return hr;
}

HRESULT CSampleCredential::_GetStoredPasswordAndPack(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
    CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs)
{
    HRESULT hr = E_FAIL;
    HKEY hKey = nullptr;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider\\Secrets", 0, KEY_READ, &hKey) != ERROR_SUCCESS)
    {
        RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider", 0, KEY_READ, &hKey);
    }

    if (hKey != nullptr)
    {
        BYTE encryptedData[2048];
        DWORD dwSize = sizeof(encryptedData);
        DWORD dwType = 0;
        if (RegQueryValueExW(hKey, L"EncryptedPassword", nullptr, &dwType, encryptedData, &dwSize) == ERROR_SUCCESS)
        {
            DATA_BLOB dataIn = { dwSize, encryptedData };
            DATA_BLOB dataOut = { 0 };

            BYTE entropyBytes[] = "Tether_System_Bound_Vault_v1";
            DATA_BLOB entropyBlob = { sizeof(entropyBytes) - 1, entropyBytes };

            if (CryptUnprotectData(&dataIn, nullptr, &entropyBlob, nullptr, nullptr,
                CRYPTPROTECT_UI_FORBIDDEN | CRYPTPROTECT_LOCAL_MACHINE, &dataOut))
            {
                size_t passwordLen = 0;
                const WCHAR* pChars = reinterpret_cast<const WCHAR*>(dataOut.pbData);
                size_t maxChars = dataOut.cbData / sizeof(WCHAR);

                while (passwordLen < maxChars && pChars[passwordLen] != L'\0')
                {
                    passwordLen++;
                }

                PWSTR pszDecryptedPassword = (PWSTR)CoTaskMemAlloc((passwordLen + 1) * sizeof(WCHAR));
                if (pszDecryptedPassword)
                {
                    CopyMemory(pszDecryptedPassword, dataOut.pbData, passwordLen * sizeof(WCHAR));
                    pszDecryptedPassword[passwordLen] = L'\0';

                    hr = _PackActualPasswordCredential(pcpgsr, pcpcs, pszDecryptedPassword);

                    SecureZeroMemory(pszDecryptedPassword, (passwordLen + 1) * sizeof(WCHAR));
                    CoTaskMemFree(pszDecryptedPassword);
                }
                SecureZeroMemory(dataOut.pbData, dataOut.cbData);
                LocalFree(dataOut.pbData);
=======
    try
    {
        if (!pcpgsr || !pcpcs) return E_POINTER;
        HRESULT hr = E_FAIL;
        *pcpgsr = CPGSR_NO_CREDENTIAL_NOT_FINISHED;

        PWSTR pszDomain = nullptr;
        PWSTR pszUsername = nullptr;
        PWSTR pwzProtectedPassword = nullptr;
        KERB_INTERACTIVE_UNLOCK_LOGON kiul;
        ZeroMemory(&kiul, sizeof(kiul));

        try
        {
            if (_pszQualifiedUserName)
            {
                if (wcsstr(_pszQualifiedUserName, L"MicrosoftAccount\\") == _pszQualifiedUserName)
                {
                    hr = SHStrDupW(L"MicrosoftAccount", &pszDomain);
                    if (SUCCEEDED(hr))
                    {
                        hr = SHStrDupW(_pszQualifiedUserName + 17, &pszUsername);
                    }
                }
                else
                {
                    const wchar_t* pchWhack = wcschr(_pszQualifiedUserName, L'\\');
                    if (pchWhack)
                    {
                        size_t lenDomain = pchWhack - _pszQualifiedUserName;
                        pszDomain = (PWSTR)CoTaskMemAlloc((lenDomain + 1) * sizeof(WCHAR));
                        if (pszDomain)
                        {
                            wcsncpy_s(pszDomain, lenDomain + 1, _pszQualifiedUserName, lenDomain);
                            hr = SHStrDupW(pchWhack + 1, &pszUsername);
                        }
                        else hr = E_OUTOFMEMORY;
                    }
                    else
                    {
                        const wchar_t* pchAt = wcschr(_pszQualifiedUserName, L'@');
                        if (pchAt)
                        {
                            size_t lenUser = pchAt - _pszQualifiedUserName;
                            pszUsername = (PWSTR)CoTaskMemAlloc((lenUser + 1) * sizeof(WCHAR));
                            if (pszUsername)
                            {
                                wcsncpy_s(pszUsername, lenUser + 1, _pszQualifiedUserName, lenUser);
                                hr = SHStrDupW(pchAt + 1, &pszDomain);
                            }
                            else hr = E_OUTOFMEMORY;
                        }
                        else
                        {
                            WCHAR computerName[MAX_COMPUTERNAME_LENGTH + 1];
                            DWORD size = ARRAYSIZE(computerName);
                            if (!GetComputerNameW(computerName, &size))
                                wcscpy_s(computerName, L".");

                            hr = SHStrDupW(computerName, &pszDomain);
                            if (SUCCEEDED(hr))
                            {
                                hr = SHStrDupW(_pszQualifiedUserName, &pszUsername);
                            }
                        }
                    }
                }
            }

            if (SUCCEEDED(hr) && pszUsername)
            {
                hr = ProtectIfNecessaryAndCopyPassword(pszPassword, _cpus, &pwzProtectedPassword);
                if (SUCCEEDED(hr))
                {
                    hr = KerbInteractiveUnlockLogonInit(pszDomain, pszUsername, pwzProtectedPassword, _cpus, &kiul);
                    if (SUCCEEDED(hr))
                    {
                        hr = KerbInteractiveUnlockLogonPack(kiul, &pcpcs->rgbSerialization, &pcpcs->cbSerialization);
                        if (SUCCEEDED(hr))
                        {
                            ULONG ulAuthPackage = 0;
                            hr = RetrieveNegotiateAuthPackage(&ulAuthPackage);
                            if (SUCCEEDED(hr))
                            {
                                pcpcs->ulAuthenticationPackage = ulAuthPackage;
                                pcpcs->clsidCredentialProvider = CLSID_TetherProvider;
                                *pcpgsr = CPGSR_RETURN_CREDENTIAL_FINISHED;
                                hr = S_OK;
                            }
                        }
                    }
                }
            }
        }
        catch (...)
        {
            hr = E_UNEXPECTED;
        }

        if (pwzProtectedPassword)
        {
            SecureZeroMemory(pwzProtectedPassword, wcslen(pwzProtectedPassword) * sizeof(WCHAR));
            CoTaskMemFree(pwzProtectedPassword);
            pwzProtectedPassword = nullptr;
        }
        SecureZeroMemory(&kiul, sizeof(kiul));
        if (pszDomain) { CoTaskMemFree(pszDomain); pszDomain = nullptr; }
        if (pszUsername) { CoTaskMemFree(pszUsername); pszUsername = nullptr; }

        if (FAILED(hr))
        {
            if (pcpcs->rgbSerialization)
            {
                SecureZeroMemory(pcpcs->rgbSerialization, pcpcs->cbSerialization);
                CoTaskMemFree(pcpcs->rgbSerialization);
                pcpcs->rgbSerialization = nullptr;
                pcpcs->cbSerialization = 0;
            }
            *pcpgsr = CPGSR_NO_CREDENTIAL_NOT_FINISHED;
        }

        return hr;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

HRESULT CTetherCredential::_GetStoredPasswordAndPack(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
    CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs)
{
    try
    {
        if (!pcpgsr || !pcpcs) return E_POINTER;
        HRESULT hr = E_FAIL;

        // Verify VaultDaclVersion == 2 before accessing Secrets
        HKEY hRoot = nullptr;
        DWORD dwVaultDaclVer = 0;
        DWORD dwVerSize = sizeof(dwVaultDaclVer);
        if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider", 0, KEY_READ | KEY_WOW64_64KEY, &hRoot) != ERROR_SUCCESS)
        {
            WriteDebugLog(L"CTetherCredential::_GetStoredPasswordAndPack: Hardened vault root is unavailable.");
            return E_ACCESSDENIED;
        }
        DWORD markerType = 0;
        LONG markerResult = RegQueryValueExW(hRoot, L"VaultDaclVersion", nullptr, &markerType, reinterpret_cast<LPBYTE>(&dwVaultDaclVer), &dwVerSize);
        RegCloseKey(hRoot);
        if (markerResult != ERROR_SUCCESS || markerType != REG_DWORD || dwVerSize != sizeof(DWORD))
        {
            WriteDebugLog(L"CTetherCredential::_GetStoredPasswordAndPack: Vault DACL marker is malformed.");
            return E_ACCESSDENIED;
        }
        if (dwVaultDaclVer < 2)
        {
            WriteDebugLog(L"CTetherCredential::_GetStoredPasswordAndPack: Rejected insecure or legacy vault (VaultDaclVersion < 2).");
            return E_ACCESSDENIED;
        }

        HKEY hKey = nullptr;
        if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider\\Secrets", 0, KEY_READ | READ_CONTROL | KEY_WOW64_64KEY, &hKey) != ERROR_SUCCESS)
        {
            WriteDebugLog(L"CTetherCredential::_GetStoredPasswordAndPack: Hardened vault Secrets key is unavailable; legacy inherited-DACL locations are not read.");
            return E_ACCESSDENIED;
        }
        if (!IsHardenedVaultRegistryKey(hKey))
        {
            RegCloseKey(hKey);
            WriteDebugLog(L"CTetherCredential::_GetStoredPasswordAndPack: Vault Secrets DACL is not protected for SYSTEM/Administrators.");
            return E_ACCESSDENIED;
        }

        if (hKey != nullptr)
        {
            BYTE encryptedData[2048];
            ZeroMemory(encryptedData, sizeof(encryptedData));
            DWORD dwSize = sizeof(encryptedData);
            DWORD dwType = 0;
            LONG payloadResult = RegQueryValueExW(hKey, L"EncryptedPassword", nullptr, &dwType, encryptedData, &dwSize);
            if (payloadResult == ERROR_SUCCESS && dwType == REG_BINARY && dwSize > 0 && dwSize <= sizeof(encryptedData))
            {
                DATA_BLOB dataIn = { dwSize, encryptedData };
                DATA_BLOB dataOut = { 0 };

                BYTE entropyBytes[] = "Tether_System_Bound_Vault_v1";
                DATA_BLOB entropyBlob = { sizeof(entropyBytes) - 1, entropyBytes };

                if (CryptUnprotectData(&dataIn, nullptr, &entropyBlob, nullptr, nullptr,
                    CRYPTPROTECT_UI_FORBIDDEN | CRYPTPROTECT_LOCAL_MACHINE, &dataOut))
                {
                    size_t passwordLen = 0;
                    const WCHAR* pChars = reinterpret_cast<const WCHAR*>(dataOut.pbData);
                    size_t maxChars = dataOut.cbData / sizeof(WCHAR);

                    while (passwordLen < maxChars && pChars[passwordLen] != L'\0')
                    {
                        passwordLen++;
                    }

                    PWSTR pszDecryptedPassword = (PWSTR)CoTaskMemAlloc((passwordLen + 1) * sizeof(WCHAR));
                    if (pszDecryptedPassword)
                    {
                        CopyMemory(pszDecryptedPassword, dataOut.pbData, passwordLen * sizeof(WCHAR));
                        pszDecryptedPassword[passwordLen] = L'\0';

                        hr = _PackActualPasswordCredential(pcpgsr, pcpcs, pszDecryptedPassword);

                        SecureZeroMemory(pszDecryptedPassword, (passwordLen + 1) * sizeof(WCHAR));
                        CoTaskMemFree(pszDecryptedPassword);
                    }
                    SecureZeroMemory(dataOut.pbData, dataOut.cbData);
                    LocalFree(dataOut.pbData);
                }
            }
            SecureZeroMemory(encryptedData, sizeof(encryptedData));
            RegCloseKey(hKey);
        }
        return hr;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

bool CTetherCredential::_IsEncryptedPasswordBlobPresent()
{
    HKEY hRoot = nullptr;
    DWORD dwVaultDaclVer = 0;
    DWORD dwVerSize = sizeof(dwVaultDaclVer);
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider", 0, KEY_READ | KEY_WOW64_64KEY, &hRoot) != ERROR_SUCCESS)
    {
        return false;
    }
    DWORD markerType = 0;
    LONG markerResult = RegQueryValueExW(hRoot, L"VaultDaclVersion", nullptr, &markerType, reinterpret_cast<LPBYTE>(&dwVaultDaclVer), &dwVerSize);
    RegCloseKey(hRoot);
    if (markerResult != ERROR_SUCCESS || markerType != REG_DWORD || dwVerSize != sizeof(DWORD))
    {
        return false;
    }
    if (dwVaultDaclVer < 2)
    {
        return false;
    }

    HKEY hKey = nullptr;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider\\Secrets", 0, KEY_READ | READ_CONTROL | KEY_WOW64_64KEY, &hKey) != ERROR_SUCCESS)
    {
        return false;
    }
    if (!IsHardenedVaultRegistryKey(hKey))
    {
        RegCloseKey(hKey);
        return false;
    }

    DWORD dwType = 0;
    LONG res = RegQueryValueExW(hKey, L"EncryptedPassword", nullptr, &dwType, nullptr, nullptr);
    RegCloseKey(hKey);

    return (res == ERROR_SUCCESS && dwType == REG_BINARY);
}

void CTetherCredential::_LoadFallbackAuthConfiguration()
{
    _availableMethods.clear();
    _availableMethods.push_back(TAM_PHONE_APP);
    _dwSelectedMethodIndex = 0;
    _dwFallbackAuthType = TAM_PHONE_APP;

    HKEY hRoot = nullptr;
    DWORD dwVaultDaclVer = 0;
    DWORD dwVerSize = sizeof(dwVaultDaclVer);
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider", 0, KEY_READ | KEY_WOW64_64KEY, &hRoot) == ERROR_SUCCESS)
    {
        RegQueryValueExW(hRoot, L"VaultDaclVersion", nullptr, nullptr, reinterpret_cast<LPBYTE>(&dwVaultDaclVer), &dwVerSize);
        RegCloseKey(hRoot);
    }
    if (dwVaultDaclVer < 2)
    {
        WriteDebugLog(L"_LoadFallbackAuthConfiguration: Insecure vault DACL version (%u), skipping fallback auth.", dwVaultDaclVer);
        return;
    }

    HKEY hKey = nullptr;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider\\Secrets", 0, KEY_READ | KEY_WOW64_64KEY, &hKey) == ERROR_SUCCESS)
    {
        DWORD dwType = 0;
        DWORD dwTypeSize = sizeof(dwType);
        // Check FallbackAuthType first, fallback to MasterAuthType
        if (RegQueryValueExW(hKey, L"FallbackAuthType", nullptr, nullptr, reinterpret_cast<LPBYTE>(&dwType), &dwTypeSize) != ERROR_SUCCESS ||
            (dwType != TAM_FALLBACK_PIN && dwType != TAM_FALLBACK_PASSWORD))
        {
            dwTypeSize = sizeof(dwType);
            RegQueryValueExW(hKey, L"MasterAuthType", nullptr, nullptr, reinterpret_cast<LPBYTE>(&dwType), &dwTypeSize);
        }

        if (dwType == TAM_FALLBACK_PIN || dwType == TAM_FALLBACK_PASSWORD)
        {
            DWORD dwPayloadSize = 0;
            // Check FallbackAuthPayload first, fallback to MasterAuthPayload
            if (RegQueryValueExW(hKey, L"FallbackAuthPayload", nullptr, nullptr, nullptr, &dwPayloadSize) != ERROR_SUCCESS || dwPayloadSize < 59)
            {
                RegQueryValueExW(hKey, L"MasterAuthPayload", nullptr, nullptr, nullptr, &dwPayloadSize);
            }

            if (dwPayloadSize >= 59)
            {
                _dwFallbackAuthType = dwType;
                _availableMethods.push_back(dwType);
                WriteDebugLog(L"_LoadFallbackAuthConfiguration: Registered fallback auth method %u. Total methods=%u", dwType, (DWORD)_availableMethods.size());
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
            }
        }
        RegCloseKey(hKey);
    }
<<<<<<< HEAD
    return hr;
}

HRESULT CSampleCredential::_GetManualPasswordAndPack(
    CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
    CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs)
{
    if (!_rgFieldStrings[SFI_PASSWORD] || wcslen(_rgFieldStrings[SFI_PASSWORD]) == 0)
        return S_FALSE;

    HRESULT hrPack = _PackActualPasswordCredential(pcpgsr, pcpcs, _rgFieldStrings[SFI_PASSWORD]);
    size_t len = wcslen(_rgFieldStrings[SFI_PASSWORD]);
    SecureZeroMemory(_rgFieldStrings[SFI_PASSWORD], len * sizeof(WCHAR));
    if (SUCCEEDED(hrPack) && *pcpgsr == CPGSR_RETURN_CREDENTIAL_FINISHED)
    {
        g_fAutoLogonReady.store(false);
        return S_OK;
    }
    return E_FAIL;
}

bool CSampleCredential::_IsEncryptedPasswordBlobPresent()
{
    const wchar_t* subKeys[] =
    {
        L"SOFTWARE\\Tether\\CredentialProvider\\Secrets",
        L"SOFTWARE\\Tether\\CredentialProvider"
    };

    for (const wchar_t* subKey : subKeys)
    {
        HKEY hKey = nullptr;
        if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, subKey, 0, KEY_READ, &hKey) != ERROR_SUCCESS)
            continue;

        DWORD dwType = 0;
        LONG res = RegQueryValueExW(hKey, L"EncryptedPassword", nullptr, &dwType, nullptr, nullptr);
        RegCloseKey(hKey);

        if (res == ERROR_SUCCESS && dwType == REG_BINARY)
            return true;
    }
    return false;
}

HRESULT CSampleCredential::GetSerialization(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
=======
}

HRESULT CTetherCredential::GetSerialization(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs,
    PWSTR* ppwszOptionalStatusText,
    CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon)
{
    try
    {
        if (!pcpgsr || !pcpcs || !ppwszOptionalStatusText || !pcpsiOptionalStatusIcon)
            return E_INVALIDARG;

    *pcpgsr = CPGSR_NO_CREDENTIAL_NOT_FINISHED;
    *ppwszOptionalStatusText = nullptr;
    *pcpsiOptionalStatusIcon = CPSI_NONE;
    ZeroMemory(pcpcs, sizeof(*pcpcs));

    PWSTR pszCurrentTileSid = nullptr;
    if (FAILED(GetUserSid(&pszCurrentTileSid)) || !pszCurrentTileSid)
    {
        SHStrDupW(L"Security Error: Failed to resolve local identity scope context.", ppwszOptionalStatusText);
        *pcpsiOptionalStatusIcon = CPSI_ERROR;
        CoTaskMemFree(pszCurrentTileSid);
        return S_FALSE;
    }

    // Check target user SID if configured in registry secrets to prevent cross-tile starvation
    HKEY hKeyVault = nullptr;
    WCHAR szTargetSid[128] = { 0 };
    DWORD dwTargetSidLen = sizeof(szTargetSid);
<<<<<<< HEAD
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider\\Secrets", 0, KEY_READ, &hKeyVault) == ERROR_SUCCESS ||
        RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider", 0, KEY_READ, &hKeyVault) == ERROR_SUCCESS)
=======
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider\\Secrets", 0, KEY_READ | KEY_WOW64_64KEY, &hKeyVault) == ERROR_SUCCESS ||
        RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider", 0, KEY_READ | KEY_WOW64_64KEY, &hKeyVault) == ERROR_SUCCESS)
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    {
        RegQueryValueExW(hKeyVault, L"TargetUserSid", nullptr, nullptr, (LPBYTE)szTargetSid, &dwTargetSidLen);
        RegCloseKey(hKeyVault);
    }

    if (szTargetSid[0] != L'\0' && _wcsicmp(szTargetSid, pszCurrentTileSid) != 0)
    {
        WriteDebugLog(L"GetSerialization: tile SID (%ls) does not match target SID (%ls). Skipping tile.", pszCurrentTileSid, szTargetSid);
        CoTaskMemFree(pszCurrentTileSid);
        return S_FALSE; // Not for this user; preserve trigger flag for targeted user tile
    }
    CoTaskMemFree(pszCurrentTileSid);

<<<<<<< HEAD
=======
    DWORD selectedMethod = g_dwSelectedMethod.load();
    if (selectedMethod == TAM_FALLBACK_PIN || selectedMethod == TAM_FALLBACK_PASSWORD)
    {
        // 1. Rate limiting check
        HKEY hKeyParams = nullptr;
        DWORD failedAttempts = 0;
        ULONGLONG lockoutUntil = 0;
        if (RegCreateKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider", 0, nullptr, 0,
            KEY_READ | KEY_WRITE | KEY_WOW64_64KEY, nullptr, &hKeyParams, nullptr) == ERROR_SUCCESS)
        {
            DWORD dwSize = sizeof(failedAttempts);
            if (RegQueryValueExW(hKeyParams, L"FallbackAuthFailedAttempts", nullptr, nullptr, reinterpret_cast<LPBYTE>(&failedAttempts), &dwSize) != ERROR_SUCCESS)
            {
                dwSize = sizeof(failedAttempts);
                RegQueryValueExW(hKeyParams, L"MasterAuthFailedAttempts", nullptr, nullptr, reinterpret_cast<LPBYTE>(&failedAttempts), &dwSize);
            }
            dwSize = sizeof(lockoutUntil);
            if (RegQueryValueExW(hKeyParams, L"FallbackAuthLockoutUntil", nullptr, nullptr, reinterpret_cast<LPBYTE>(&lockoutUntil), &dwSize) != ERROR_SUCCESS)
            {
                dwSize = sizeof(lockoutUntil);
                RegQueryValueExW(hKeyParams, L"MasterAuthLockoutUntil", nullptr, nullptr, reinterpret_cast<LPBYTE>(&lockoutUntil), &dwSize);
            }
        }

        FILETIME ftNow;
        GetSystemTimeAsFileTime(&ftNow);
        ULONGLONG now = (((ULONGLONG)ftNow.dwHighDateTime) << 32) | ftNow.dwLowDateTime;

        if (now < lockoutUntil)
        {
            DWORD secRemaining = static_cast<DWORD>((lockoutUntil - now + 9999999ULL) / 10000000ULL);
            WCHAR szRateLimitMsg[128];
            swprintf_s(szRateLimitMsg, L"Too many incorrect attempts. Please wait %u seconds.", secRemaining);
            SHStrDupW(szRateLimitMsg, ppwszOptionalStatusText);
            *pcpsiOptionalStatusIcon = CPSI_ERROR;
            if (hKeyParams) RegCloseKey(hKeyParams);
            return S_FALSE;
        }

        // 2. Validate user input
        PCWSTR pszEntered = _rgFieldStrings[SFI_PASSWORD];
        if (!pszEntered || pszEntered[0] == L'\0')
        {
            SHStrDupW(selectedMethod == TAM_FALLBACK_PIN ? L"Please enter your Fallback PIN." : L"Please enter your Fallback Password.", ppwszOptionalStatusText);
            *pcpsiOptionalStatusIcon = CPSI_WARNING;
            if (hKeyParams) RegCloseKey(hKeyParams);
            return S_FALSE;
        }

        // 3. Read and unprotect FallbackAuthPayload from Secrets
        bool verified = false;
        HKEY hKeySecrets = nullptr;
        if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider\\Secrets", 0, KEY_READ | KEY_WOW64_64KEY, &hKeySecrets) == ERROR_SUCCESS)
        {
            BYTE encryptedPayload[4096];
            DWORD dwEncSize = sizeof(encryptedPayload);
            DWORD dwType = 0;
            // Try FallbackAuthPayload first, then MasterAuthPayload
            if (RegQueryValueExW(hKeySecrets, L"FallbackAuthPayload", nullptr, &dwType, encryptedPayload, &dwEncSize) != ERROR_SUCCESS)
            {
                dwEncSize = sizeof(encryptedPayload);
                RegQueryValueExW(hKeySecrets, L"MasterAuthPayload", nullptr, &dwType, encryptedPayload, &dwEncSize);
            }

            if (dwEncSize > 0)
            {
                DATA_BLOB dataIn = { dwEncSize, encryptedPayload };
                DATA_BLOB dataOut = { 0 };
                BYTE entropyBytes[] = "Tether_System_Bound_Vault_v1";
                DATA_BLOB entropyBlob = { sizeof(entropyBytes) - 1, entropyBytes };

                if (CryptUnprotectData(&dataIn, nullptr, &entropyBlob, nullptr, nullptr,
                    CRYPTPROTECT_UI_FORBIDDEN | CRYPTPROTECT_LOCAL_MACHINE, &dataOut))
                {
                    verified = VerifyFallbackCredentialPBKDF2(pszEntered, dataOut.pbData, dataOut.cbData, selectedMethod);
                    SecureZeroMemory(dataOut.pbData, dataOut.cbData);
                    LocalFree(dataOut.pbData);
                }
                SecureZeroMemory(encryptedPayload, sizeof(encryptedPayload));
            }
            RegCloseKey(hKeySecrets);
        }

        // Wipe entered credential string in-place
        if (_rgFieldStrings[SFI_PASSWORD])
        {
            SecureZeroMemory(_rgFieldStrings[SFI_PASSWORD], wcslen(_rgFieldStrings[SFI_PASSWORD]) * sizeof(WCHAR));
            CoTaskMemFree(_rgFieldStrings[SFI_PASSWORD]);
            _rgFieldStrings[SFI_PASSWORD] = nullptr;
            SHStrDupW(L"", &_rgFieldStrings[SFI_PASSWORD]);
        }

        if (!verified)
        {
            failedAttempts++;
            DWORD delaySeconds = (failedAttempts >= 5) ? 30 : ((failedAttempts == 4) ? 15 : ((failedAttempts == 3) ? 5 : ((failedAttempts == 2) ? 3 : 1)));
            lockoutUntil = now + (static_cast<ULONGLONG>(delaySeconds) * 10000000ULL);

            if (hKeyParams)
            {
                RegSetValueExW(hKeyParams, L"FallbackAuthFailedAttempts", 0, REG_DWORD, reinterpret_cast<const BYTE*>(&failedAttempts), sizeof(failedAttempts));
                RegSetValueExW(hKeyParams, L"FallbackAuthLockoutUntil", 0, REG_QWORD, reinterpret_cast<const BYTE*>(&lockoutUntil), sizeof(lockoutUntil));
                RegSetValueExW(hKeyParams, L"MasterAuthFailedAttempts", 0, REG_DWORD, reinterpret_cast<const BYTE*>(&failedAttempts), sizeof(failedAttempts));
                RegSetValueExW(hKeyParams, L"MasterAuthLockoutUntil", 0, REG_QWORD, reinterpret_cast<const BYTE*>(&lockoutUntil), sizeof(lockoutUntil));
                RegCloseKey(hKeyParams);
            }

            WriteDebugLog(L"GetSerialization: Fallback credential verification failed (attempt #%u, lockout %u s).", failedAttempts, delaySeconds);
            SHStrDupW(selectedMethod == TAM_FALLBACK_PIN ? L"Incorrect Fallback PIN." : L"Incorrect Fallback Password.", ppwszOptionalStatusText);
            *pcpsiOptionalStatusIcon = CPSI_ERROR;
            return S_FALSE;
        }

        // Reset rate-limiting state on success
        failedAttempts = 0;
        lockoutUntil = 0;
        if (hKeyParams)
        {
            RegSetValueExW(hKeyParams, L"FallbackAuthFailedAttempts", 0, REG_DWORD, reinterpret_cast<const BYTE*>(&failedAttempts), sizeof(failedAttempts));
            RegSetValueExW(hKeyParams, L"FallbackAuthLockoutUntil", 0, REG_QWORD, reinterpret_cast<const BYTE*>(&lockoutUntil), sizeof(lockoutUntil));
            RegSetValueExW(hKeyParams, L"MasterAuthFailedAttempts", 0, REG_DWORD, reinterpret_cast<const BYTE*>(&failedAttempts), sizeof(failedAttempts));
            RegSetValueExW(hKeyParams, L"MasterAuthLockoutUntil", 0, REG_QWORD, reinterpret_cast<const BYTE*>(&lockoutUntil), sizeof(lockoutUntil));
            RegCloseKey(hKeyParams);
        }

        WriteDebugLog(L"GetSerialization: Fallback credential successfully verified. Unlocking session...");
        HRESULT hr = _GetStoredPasswordAndPack(pcpgsr, pcpcs);
        if (SUCCEEDED(hr) && *pcpgsr == CPGSR_RETURN_CREDENTIAL_FINISHED)
        {
            WriteDebugLog(L"GetSerialization: Successfully packaged stored credentials via fallback auth.");
            return S_OK;
        }

        WriteDebugLog(L"GetSerialization: Failed to unpack stored credentials (hr=0x%08X).", hr);
        SHStrDupW(L"Failed to unlock: Stored Windows logon credentials missing or corrupted.", ppwszOptionalStatusText);
        *pcpsiOptionalStatusIcon = CPSI_ERROR;
        return S_FALSE;
    }

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    bool isTriggered = _fInstancePhoneAppTriggered.exchange(false) || g_fPhoneAppTriggered.load();
    if (!isTriggered)
    {
        SHStrDupW(L"Open the Tether app on your phone and tap 'Unlock PC'.", ppwszOptionalStatusText);
        *pcpsiOptionalStatusIcon = CPSI_WARNING;
        return S_FALSE;
    }

    HRESULT hr = _GetStoredPasswordAndPack(pcpgsr, pcpcs);
    g_fPhoneAppTriggered.store(false);
    g_fAutoLogonReady.store(false);
    _fInstanceAutoLogonReady.store(false);

    if (SUCCEEDED(hr) && *pcpgsr == CPGSR_RETURN_CREDENTIAL_FINISHED)
    {
        WriteDebugLog(L"GetSerialization: Successfully packaged credentials for logon.");
        return S_OK;
    }

    WriteDebugLog(L"GetSerialization: _GetStoredPasswordAndPack failed (hr=0x%08X).", hr);
    SHStrDupW(L"Tether App error: Local authentication credentials missing or corrupted.", ppwszOptionalStatusText);
    *pcpsiOptionalStatusIcon = CPSI_ERROR;
    return S_FALSE;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

<<<<<<< HEAD
HRESULT CSampleCredential::ReportResult(NTSTATUS ntsStatus, NTSTATUS ntsSubstatus,
=======
HRESULT CTetherCredential::ReportResult(NTSTATUS ntsStatus, NTSTATUS ntsSubstatus,
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    PWSTR* ppwszOptionalStatusText,
    CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon)
{
    try
    {
<<<<<<< HEAD
=======
        if (!ppwszOptionalStatusText || !pcpsiOptionalStatusIcon)
            return E_POINTER;

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        *ppwszOptionalStatusText = nullptr;
        *pcpsiOptionalStatusIcon = CPSI_NONE;

        if (ntsStatus == STATUS_LOGON_FAILURE)
        {
            SHStrDupW(L"Tether login failed.", ppwszOptionalStatusText);
            *pcpsiOptionalStatusIcon = CPSI_ERROR;
        }
        else if (ntsStatus == STATUS_ACCOUNT_RESTRICTION && ntsSubstatus == STATUS_ACCOUNT_DISABLED)
        {
            SHStrDupW(L"Your Tether account is disabled. Contact support.", ppwszOptionalStatusText);
            *pcpsiOptionalStatusIcon = CPSI_WARNING;
        }
        return S_OK;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

<<<<<<< HEAD
HRESULT CSampleCredential::GetUserSid(PWSTR* ppszSid)
{
    if (_pszUserSid)
=======
HRESULT CTetherCredential::GetUserSid(PWSTR* ppszSid)
{
    if (!ppszSid) return E_POINTER;
    *ppszSid = nullptr;

    if (_pszUserSid && _pszUserSid[0] != L'\0')
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    {
        return SHStrDupW(_pszUserSid, ppszSid);
    }

<<<<<<< HEAD
    if (_pszQualifiedUserName && _pszQualifiedUserName[0] != L'\0')
    {
        DWORD cbSid = 0;
        DWORD cchDomain = 0;
        SID_NAME_USE sidType;
        LookupAccountNameW(nullptr, _pszQualifiedUserName, nullptr, &cbSid, nullptr, &cchDomain, &sidType);
        if (cbSid > 0)
        {
            BYTE* pSid = (BYTE*)LocalAlloc(LPTR, cbSid);
            WCHAR* pDomain = (WCHAR*)LocalAlloc(LPTR, (cchDomain > 0 ? cchDomain : 1) * sizeof(WCHAR));
            if (pSid && pDomain)
            {
                if (LookupAccountNameW(nullptr, _pszQualifiedUserName, pSid, &cbSid, pDomain, &cchDomain, &sidType))
                {
                    LPWSTR pStrSid = nullptr;
                    if (ConvertSidToStringSidW(pSid, &pStrSid) && pStrSid)
                    {
                        HRESULT hr = SHStrDupW(pStrSid, ppszSid);
                        LocalFree(pStrSid);
                        LocalFree(pSid);
                        LocalFree(pDomain);
                        return hr;
                    }
                }
            }
            if (pSid) LocalFree(pSid);
            if (pDomain) LocalFree(pDomain);
        }
    }

    return E_UNEXPECTED;
}

static bool ConstantTimeWcsEquals(PCWSTR a, PCWSTR b)
{
    if (!a || !b) return false;
    size_t lenA = wcslen(a);
    size_t lenB = wcslen(b);
    size_t maxLen = (lenA > lenB) ? lenA : lenB;

    int diff = (int)(lenA ^ lenB);
    for (size_t i = 0; i < maxLen; i++)
    {
        WCHAR ca = (i < lenA) ? a[i] : 0;
        WCHAR cb = (i < lenB) ? b[i] : 0;
        diff |= (ca ^ cb);
    }
    return diff == 0;
}

static bool DerivePbkdf2Key(LPCWSTR algId, const BYTE* password, DWORD cbPassword, const BYTE* salt, DWORD cbSalt, DWORD iterations, BYTE* derivedKey, DWORD cbDerivedKey)
{
    BCRYPT_ALG_HANDLE hAlg = nullptr;
    if (BCryptOpenAlgorithmProvider(&hAlg, algId, nullptr, BCRYPT_ALG_HANDLE_HMAC_FLAG) != 0)
        return false;

    NTSTATUS status = BCryptDeriveKeyPBKDF2(hAlg, (PUCHAR)password, cbPassword, (PUCHAR)salt, cbSalt, iterations, derivedKey, cbDerivedKey, 0);
    BCryptCloseAlgorithmProvider(hAlg, 0);
    return status == 0;
}

HRESULT CSampleCredential::_VerifySaltedPassword(PCWSTR pwzEnteredPassword)
{
    HKEY hKey = nullptr;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider\\Secrets", 0, KEY_READ, &hKey) != ERROR_SUCCESS)
    {
        if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider", 0, KEY_READ, &hKey) != ERROR_SUCCESS)
            return E_FAIL;
    }

    WCHAR szAlgorithm[64] = L"sha256-v1";
    DWORD dwSize = sizeof(szAlgorithm);
    DWORD dwType = 0;
    RegQueryValueExW(hKey, L"HashAlgorithm", nullptr, &dwType, (LPBYTE)szAlgorithm, &dwSize);

    WCHAR szStoredHash[256];
    dwSize = sizeof(szStoredHash);
    if (RegQueryValueExW(hKey, L"PasswordHash", nullptr, &dwType, (LPBYTE)szStoredHash, &dwSize) != ERROR_SUCCESS || dwType != REG_SZ)
    {
        RegCloseKey(hKey);
        return E_FAIL;
    }

    BYTE salt[64];
    dwSize = sizeof(salt);
    if (RegQueryValueExW(hKey, L"PasswordSalt", nullptr, &dwType, salt, &dwSize) != ERROR_SUCCESS || dwType != REG_BINARY)
    {
        RegCloseKey(hKey);
        return E_FAIL;
    }
    DWORD saltLen = dwSize;
    RegCloseKey(hKey);

    int cchPassword = (int)wcslen(pwzEnteredPassword);
    int cbNeeded = WideCharToMultiByte(CP_UTF8, 0, pwzEnteredPassword, cchPassword, nullptr, 0, nullptr, nullptr);
    if (cbNeeded <= 0) return E_FAIL;

    std::vector<BYTE> passwordBytes(cbNeeded);
    if (WideCharToMultiByte(CP_UTF8, 0, pwzEnteredPassword, cchPassword, (LPSTR)passwordBytes.data(), (int)passwordBytes.size(), nullptr, nullptr) == 0)
        return E_FAIL;

    if (wcscmp(szAlgorithm, L"pbkdf2-sha256-600k") == 0)
    {
        BYTE derived[32];
        if (!DerivePbkdf2Key(BCRYPT_SHA256_ALGORITHM, passwordBytes.data(), (DWORD)passwordBytes.size(), salt, saltLen, 600000, derived, sizeof(derived)))
            return E_FAIL;

        WCHAR computedHex[65];
        for (int i = 0; i < 32; i++)
            swprintf_s(&computedHex[i * 2], 3, L"%02x", derived[i]);
        computedHex[64] = 0;

        return ConstantTimeWcsEquals(computedHex, szStoredHash) ? S_OK : E_FAIL;
    }
    else if (wcscmp(szAlgorithm, L"pbkdf2-sha512-210k") == 0)
    {
        BYTE derived[64];
        if (!DerivePbkdf2Key(BCRYPT_SHA512_ALGORITHM, passwordBytes.data(), (DWORD)passwordBytes.size(), salt, saltLen, 210000, derived, sizeof(derived)))
            return E_FAIL;

        WCHAR computedHex[129];
        for (int i = 0; i < 64; i++)
            swprintf_s(&computedHex[i * 2], 3, L"%02x", derived[i]);
        computedHex[128] = 0;

        return ConstantTimeWcsEquals(computedHex, szStoredHash) ? S_OK : E_FAIL;
    }
    else
    {
        std::vector<BYTE> combined;
        combined.reserve(saltLen + cbNeeded);
        combined.insert(combined.end(), salt, salt + saltLen);
        combined.insert(combined.end(), passwordBytes.begin(), passwordBytes.end());

        HCRYPTPROV hProv;
        if (!CryptAcquireContextW(&hProv, nullptr, nullptr, PROV_RSA_AES, CRYPT_VERIFYCONTEXT))
            return E_FAIL;
        HCRYPTHASH hHash;
        if (!CryptCreateHash(hProv, CALG_SHA_256, 0, 0, &hHash))
        {
            CryptReleaseContext(hProv, 0);
            return E_FAIL;
        }
        if (!CryptHashData(hHash, combined.data(), (DWORD)combined.size(), 0))
        {
            CryptDestroyHash(hHash);
            CryptReleaseContext(hProv, 0);
            return E_FAIL;
        }
        BYTE hash[32];
        DWORD cbHash = 32;
        if (!CryptGetHashParam(hHash, HP_HASHVAL, hash, &cbHash, 0))
        {
            CryptDestroyHash(hHash);
            CryptReleaseContext(hProv, 0);
            return E_FAIL;
        }
        CryptDestroyHash(hHash);
        CryptReleaseContext(hProv, 0);

        WCHAR computedHex[65];
        for (int i = 0; i < 32; i++)
            swprintf_s(&computedHex[i * 2], 3, L"%02x", hash[i]);
        computedHex[64] = 0;

        bool isOk = ConstantTimeWcsEquals(computedHex, szStoredHash);
        if (isOk)
        {
            BYTE newDerived[32];
            if (DerivePbkdf2Key(BCRYPT_SHA256_ALGORITHM, passwordBytes.data(), (DWORD)passwordBytes.size(), salt, saltLen, 600000, newDerived, sizeof(newDerived)))
            {
                WCHAR newHex[65];
                for (int i = 0; i < 32; i++)
                    swprintf_s(&newHex[i * 2], 3, L"%02x", newDerived[i]);
                newHex[64] = 0;

                HKEY hWriteKey = nullptr;
                if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider\\Secrets", 0, KEY_SET_VALUE, &hWriteKey) == ERROR_SUCCESS ||
                    RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Tether\\CredentialProvider", 0, KEY_SET_VALUE, &hWriteKey) == ERROR_SUCCESS)
                {
                    RegSetValueExW(hWriteKey, L"PasswordHash", 0, REG_SZ, (LPBYTE)newHex, (DWORD)((wcslen(newHex) + 1) * sizeof(WCHAR)));
                    const WCHAR* newAlg = L"pbkdf2-sha256-600k";
                    RegSetValueExW(hWriteKey, L"HashAlgorithm", 0, REG_SZ, (LPBYTE)newAlg, (DWORD)((wcslen(newAlg) + 1) * sizeof(WCHAR)));
                    RegCloseKey(hWriteKey);
                }
            }
        }
        return isOk ? S_OK : E_FAIL;
    }
}

HRESULT CSampleCredential::_VerifyTpmPassword(PCWSTR) { return E_NOTIMPL; }

HRESULT CSampleCredential::CommandLinkClicked(DWORD dwFieldID)
{
    try
    {
        if (dwFieldID != SFI_UNLOCK_PROMPT_BUTTON)
            return E_INVALIDARG;

=======
    return E_FAIL;
}

void CTetherCredential::_CheckStatusAndRefreshUi()
{
    if (!_isValid.load() || _fServiceActionInProgress.load()) return;

    bool isServiceRunning = false;
    SC_HANDLE hSCM = OpenSCManagerW(nullptr, nullptr, SC_MANAGER_CONNECT);
    if (hSCM)
    {
        SC_HANDLE hSvc = OpenServiceW(hSCM, L"TetherCommService", SERVICE_QUERY_STATUS);
        if (hSvc)
        {
            SERVICE_STATUS_PROCESS ssp = {};
            DWORD bytesNeeded = 0;
            if (QueryServiceStatusEx(hSvc, SC_STATUS_PROCESS_INFO, reinterpret_cast<LPBYTE>(&ssp), sizeof(ssp), &bytesNeeded))
            {
                isServiceRunning = (ssp.dwCurrentState == SERVICE_RUNNING);
            }
            CloseServiceHandle(hSvc);
        }
        CloseServiceHandle(hSCM);
    }
    _fServiceRunning.store(isServiceRunning);

    bool isPhoneConnected = false;
    if (isServiceRunning)
    {
        HANDLE hPhone = OpenEventW(SYNCHRONIZE | READ_CONTROL, FALSE, L"Global\\TetherPhoneConnected");
        if (hPhone)
        {
            if (IsTrustedKernelObjectOwner(hPhone))
            {
                isPhoneConnected = (WaitForSingleObject(hPhone, 0) == WAIT_OBJECT_0);
            }
            else
            {
                WriteDebugLog(L"SECURITY WARNING: Global\\TetherPhoneConnected has untrusted owner! Discarding.");
            }
            CloseHandle(hPhone);
        }
    }
    _fPhoneConnected.store(isPhoneConnected);

    bool prevRunning = _prevServiceRunning.exchange(isServiceRunning);
    bool prevConnected = _prevPhoneConnected.exchange(isPhoneConnected);
    bool statusChanged = (prevRunning != isServiceRunning) || (prevConnected != isPhoneConnected);

    ICredentialProviderCredentialEvents* pEvents = _GetCredentialEventsSafe();
    if (!pEvents) return;

    DWORD currentMethod = g_dwSelectedMethod.load();

    if (statusChanged)
    {
        if (!isServiceRunning)
        {
            _SetStatusText(L"Tether service is not running");
            CoTaskMemFree(_rgFieldStrings[SFI_SERVICE_ACTION_BUTTON]);
            SHStrDupW(L"Start Tether Service", &_rgFieldStrings[SFI_SERVICE_ACTION_BUTTON]);
            pEvents->SetFieldString(this, SFI_SERVICE_ACTION_BUTTON, L"Start Tether Service");
            pEvents->SetFieldInteractiveState(this, SFI_SERVICE_ACTION_BUTTON, CPFIS_NONE);
            if (currentMethod == TAM_PHONE_APP)
            {
                pEvents->SetFieldState(this, SFI_SERVICE_ACTION_BUTTON, CPFS_DISPLAY_IN_SELECTED_TILE);
            }

            _rgFieldStatePairs[SFI_UNLOCK_PROMPT_BUTTON].cpfs = CPFS_HIDDEN;
            pEvents->SetFieldState(this, SFI_UNLOCK_PROMPT_BUTTON, CPFS_HIDDEN);
        }
        else if (!isPhoneConnected)
        {
            _SetStatusText(L"Phone: Disconnected");
            CoTaskMemFree(_rgFieldStrings[SFI_SERVICE_ACTION_BUTTON]);
            SHStrDupW(L"Restart Tether Service", &_rgFieldStrings[SFI_SERVICE_ACTION_BUTTON]);
            pEvents->SetFieldString(this, SFI_SERVICE_ACTION_BUTTON, L"Restart Tether Service");
            pEvents->SetFieldInteractiveState(this, SFI_SERVICE_ACTION_BUTTON, CPFIS_NONE);
            if (currentMethod == TAM_PHONE_APP)
            {
                pEvents->SetFieldState(this, SFI_SERVICE_ACTION_BUTTON, CPFS_DISPLAY_IN_SELECTED_TILE);
            }

            _rgFieldStatePairs[SFI_UNLOCK_PROMPT_BUTTON].cpfs = CPFS_HIDDEN;
            pEvents->SetFieldState(this, SFI_UNLOCK_PROMPT_BUTTON, CPFS_HIDDEN);
        }
        else
        {
            _SetStatusText(L"Phone: Connected");
            CoTaskMemFree(_rgFieldStrings[SFI_SERVICE_ACTION_BUTTON]);
            SHStrDupW(L"Restart Tether Service", &_rgFieldStrings[SFI_SERVICE_ACTION_BUTTON]);
            pEvents->SetFieldString(this, SFI_SERVICE_ACTION_BUTTON, L"Restart Tether Service");
            pEvents->SetFieldInteractiveState(this, SFI_SERVICE_ACTION_BUTTON, CPFIS_NONE);
            if (currentMethod == TAM_PHONE_APP)
            {
                pEvents->SetFieldState(this, SFI_SERVICE_ACTION_BUTTON, CPFS_DISPLAY_IN_SELECTED_TILE);
                _rgFieldStatePairs[SFI_UNLOCK_PROMPT_BUTTON].cpfs = CPFS_DISPLAY_IN_SELECTED_TILE;
                pEvents->SetFieldState(this, SFI_UNLOCK_PROMPT_BUTTON, CPFS_DISPLAY_IN_SELECTED_TILE);
            }
        }
    }

    if (currentMethod == TAM_PHONE_APP && isServiceRunning && isPhoneConnected)
    {
        long long nowMs = GetTickCount64();
        long long endMs = _promptCooldownEndMs.load(std::memory_order_acquire);
        if (nowMs >= endMs)
        {
            pEvents->SetFieldInteractiveState(this, SFI_UNLOCK_PROMPT_BUTTON, CPFIS_NONE);
        }
        else
        {
            pEvents->SetFieldInteractiveState(this, SFI_UNLOCK_PROMPT_BUTTON, CPFIS_DISABLED);
        }
    }

    pEvents->Release();
}

void CTetherCredential::_PerformServiceActionAsync()
{
    struct ActionContext
    {
        CTetherCredential* pThis;
    };

    auto* ctx = new (std::nothrow) ActionContext{ this };
    if (!ctx) return;

    this->AddRef();

    BOOL queued = QueueUserWorkItem([](PVOID param) -> DWORD
    {
        auto* c = reinterpret_cast<ActionContext*>(param);
        if (c)
        {
            CTetherCredential* pThis = c->pThis;
            try
            {
                if (pThis && pThis->_isValid.load())
                {
                    SC_HANDLE hSCM = OpenSCManagerW(nullptr, nullptr, SC_MANAGER_CONNECT);
                    if (hSCM)
                    {
                        SC_HANDLE hSvc = OpenServiceW(hSCM, L"TetherCommService", SERVICE_QUERY_STATUS | SERVICE_START | SERVICE_STOP);
                        if (hSvc)
                        {
                            SERVICE_STATUS_PROCESS ssp = {};
                            DWORD bytesNeeded = 0;
                            if (QueryServiceStatusEx(hSvc, SC_STATUS_PROCESS_INFO, reinterpret_cast<LPBYTE>(&ssp), sizeof(ssp), &bytesNeeded))
                            {
                                if (ssp.dwCurrentState != SERVICE_STOPPED && ssp.dwCurrentState != SERVICE_STOP_PENDING)
                                {
                                    SERVICE_STATUS stopStatus = {};
                                    ControlService(hSvc, SERVICE_CONTROL_STOP, &stopStatus);
                                    for (int i = 0; i < 20; i++)
                                    {
                                        if (!pThis->_isValid.load()) break;
                                        Sleep(250);
                                        if (QueryServiceStatusEx(hSvc, SC_STATUS_PROCESS_INFO, reinterpret_cast<LPBYTE>(&ssp), sizeof(ssp), &bytesNeeded))
                                        {
                                            if (ssp.dwCurrentState == SERVICE_STOPPED) break;
                                        }
                                    }
                                }
                            }

                            if (pThis->_isValid.load())
                            {
                                StartServiceW(hSvc, 0, nullptr);
                                for (int i = 0; i < 20; i++)
                                {
                                    if (!pThis->_isValid.load()) break;
                                    Sleep(250);
                                    if (QueryServiceStatusEx(hSvc, SC_STATUS_PROCESS_INFO, reinterpret_cast<LPBYTE>(&ssp), sizeof(ssp), &bytesNeeded))
                                    {
                                        if (ssp.dwCurrentState == SERVICE_RUNNING) break;
                                    }
                                }
                            }

                            CloseServiceHandle(hSvc);
                        }
                        CloseServiceHandle(hSCM);
                    }

                    if (pThis->_isValid.load())
                    {
                        pThis->_fServiceActionInProgress.store(false);
                        pThis->_CheckStatusAndRefreshUi();
                    }
                }
            }
            catch (...)
            {
            }

            if (pThis)
            {
                pThis->Release();
            }
            delete c;
        }
        return 0;
    }, ctx, WT_EXECUTEDEFAULT);

    if (!queued)
    {
        this->Release();
        delete ctx;
    }
}

void CALLBACK CTetherCredential::_OnStatusTimerFired(PTP_CALLBACK_INSTANCE, PVOID lpParameter, PTP_TIMER)
{
    CTetherCredential* pThis = reinterpret_cast<CTetherCredential*>(lpParameter);
    if (!pThis || !pThis->_isValid.load()) return;
    pThis->_CheckStatusAndRefreshUi();
}

HRESULT CTetherCredential::CommandLinkClicked(DWORD dwFieldID)
{
    try
    {
        if (dwFieldID == SFI_SERVICE_ACTION_BUTTON)
        {
            if (_fServiceActionInProgress.exchange(true))
                return S_OK;

            bool isRestart = _fServiceRunning.load();
            _SetStatusText(isRestart ? L"Restarting Tether service..." : L"Starting Tether service...");
            if (_pCredProvCredentialEvents)
            {
                _pCredProvCredentialEvents->SetFieldInteractiveState(this, SFI_SERVICE_ACTION_BUTTON, CPFIS_DISABLED);
            }
            _PerformServiceActionAsync();
            return S_OK;
        }

        if (dwFieldID != SFI_UNLOCK_PROMPT_BUTTON)
            return E_INVALIDARG;

        if (!_fPhoneConnected.load())
            return S_OK;

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    // 5s cooldown gate: a press inside the window is ignored, the countdown
    // just restarts the displayed seconds via the still-running timer.
    long long nowMs = GetTickCount64();
    long long endMs = _promptCooldownEndMs.load(std::memory_order_acquire);
    if (nowMs < endMs)
    {
        WriteDebugLog(L"CommandLinkClicked: prompt button pressed during %lld ms cooldown; ignored.", endMs - nowMs);
        return S_OK;
    }

<<<<<<< HEAD
    // Ask the service to relay an unlock prompt to the phone. Use OpenEvent
    // first so we never clobber the service-owned DACL with ours.
    HANDLE hEvt = OpenEventW(EVENT_MODIFY_STATE, FALSE, c_wszUnlockPromptEventName);
    if (!hEvt)
    {
        PSECURITY_DESCRIPTOR pSD = nullptr;
        if (ConvertStringSecurityDescriptorToSecurityDescriptorW(
            L"D:P(A;;GA;;;SY)(A;;GA;;;BA)", SDDL_REVISION_1, &pSD, nullptr))
        {
            SECURITY_ATTRIBUTES sa = { sizeof(SECURITY_ATTRIBUTES), pSD, FALSE };
            hEvt = CreateEventW(&sa, TRUE, FALSE, c_wszUnlockPromptEventName);
            LocalFree(pSD);
        }
=======
    // Ask the service to relay an unlock prompt to the phone.
    HANDLE hEvt = nullptr;
    PSECURITY_DESCRIPTOR pSD = nullptr;
    if (ConvertStringSecurityDescriptorToSecurityDescriptorW(
        L"D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GR;;;AU)", SDDL_REVISION_1, &pSD, nullptr))
    {
        SECURITY_ATTRIBUTES sa = { sizeof(SECURITY_ATTRIBUTES), pSD, FALSE };
        hEvt = CreateEventW(&sa, TRUE, FALSE, c_wszUnlockPromptEventName);
        DWORD dwErr = GetLastError();
        if (hEvt && dwErr == ERROR_ALREADY_EXISTS)
        {
            if (!IsTrustedKernelObjectOwner(hEvt))
            {
                WriteDebugLog(L"CommandLinkClicked: untrusted owner on existing prompt event. Discarding.");
                CloseHandle(hEvt);
                hEvt = nullptr;
            }
            else
            {
                SetKernelObjectSecurity(hEvt, DACL_SECURITY_INFORMATION, pSD);
            }
        }
        LocalFree(pSD);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    }
    if (hEvt)
    {
        // Leave signaled; the service consumes (resets) it in its wait callback.
        SetEvent(hEvt);
        CloseHandle(hEvt);
        WriteDebugLog(L"CommandLinkClicked: signaled unlock prompt request event.");
    }
    else
    {
        WriteDebugLog(L"CommandLinkClicked: could not open/create prompt event (%u).", GetLastError());
    }

    _BeginUnlockPromptCooldown();
    return S_OK;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

<<<<<<< HEAD
void CSampleCredential::_SetStatusText(PCWSTR pszStatus)
{
    CoTaskMemFree(_rgFieldStrings[SFI_LOGONSTATUS_TEXT]);
    if (FAILED(SHStrDupW(pszStatus, &_rgFieldStrings[SFI_LOGONSTATUS_TEXT])))
        _rgFieldStrings[SFI_LOGONSTATUS_TEXT] = nullptr;

    if (_pCredProvCredentialEvents)
        _pCredProvCredentialEvents->SetFieldString(this, SFI_LOGONSTATUS_TEXT, pszStatus);
}

void CSampleCredential::_BeginUnlockPromptCooldown()
{
    _promptCooldownEndMs.store(GetTickCount64() + c_promptCooldownSeconds * 1000LL, std::memory_order_release);

    if (_pCredProvCredentialEvents)
    {
        // Disable the button and announce the countdown; both field updates are
        // refreshed by the WM_PROMPT_COOLDOWN_TICK posts from the pool timer.
        _pCredProvCredentialEvents->SetFieldInteractiveState(this, SFI_UNLOCK_PROMPT_BUTTON, CPFIS_DISABLED);
        wchar_t statusText[64];
        swprintf_s(statusText, L"Unlock prompt sent - resend available in %d s", c_promptCooldownSeconds);
        _SetStatusText(statusText);
    }

    // SetTimer is unreliable here: ticks are only delivered if the thread that
    // created the window keeps pumping its queue, which LogonUI does not
    // guarantee for credential callbacks. Use a threadpool timer instead - it
    // fires on a pool thread and hops to the window thread via PostMessage,
    // the same pattern the unlock-refresh path uses.
    if (!_pCooldownTimer)
        _pCooldownTimer = CreateThreadpoolTimer(CSampleCredential::_OnCooldownTimerFired, this, nullptr);
    if (_pCooldownTimer)
    {
        // Negative FILETIME = due time relative to now, in 100ns units (-1s).
        LONG64 due100ns = -10000000LL;
        FILETIME ftDue = *reinterpret_cast<FILETIME*>(&due100ns);
        // msPeriod = 1000: re-fire every second until the countdown ends.
=======
void CTetherCredential::_SetStatusText(PCWSTR pszStatus)
{
    if (!pszStatus) return;

    if (_rgFieldStrings[SFI_LOGONSTATUS_TEXT] && wcscmp(_rgFieldStrings[SFI_LOGONSTATUS_TEXT], pszStatus) == 0)
    {
        return; // Text hasn't changed; avoid redundant redraw
    }

    CoTaskMemFree(_rgFieldStrings[SFI_LOGONSTATUS_TEXT]);
    _rgFieldStrings[SFI_LOGONSTATUS_TEXT] = nullptr;
    SHStrDupW(pszStatus, &_rgFieldStrings[SFI_LOGONSTATUS_TEXT]);

    ICredentialProviderCredentialEvents* pEvents = _GetCredentialEventsSafe();
    if (pEvents)
    {
        pEvents->SetFieldString(this, SFI_LOGONSTATUS_TEXT, pszStatus);
        pEvents->Release();
    }
}

void CTetherCredential::_BeginUnlockPromptCooldown()
{
    _promptCooldownEndMs.store(GetTickCount64() + c_promptCooldownSeconds * 1000LL, std::memory_order_release);

    ICredentialProviderCredentialEvents* pEvents = _GetCredentialEventsSafe();
    if (pEvents)
    {
        pEvents->SetFieldInteractiveState(this, SFI_UNLOCK_PROMPT_BUTTON, CPFIS_DISABLED);
        pEvents->Release();
    }
    wchar_t statusText[64];
    swprintf_s(statusText, L"Unlock prompt sent - resend available in %d s", c_promptCooldownSeconds);
    _SetStatusText(statusText);

    if (!_pCooldownTimer)
        _pCooldownTimer = CreateThreadpoolTimer(CTetherCredential::_OnCooldownTimerFired, this, nullptr);
    if (_pCooldownTimer)
    {
        LONG64 due100ns = -10000000LL;
        FILETIME ftDue = *reinterpret_cast<FILETIME*>(&due100ns);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        SetThreadpoolTimer(_pCooldownTimer, &ftDue, 1000, 0);
    }
}

<<<<<<< HEAD
void CALLBACK CSampleCredential::_OnCooldownTimerFired(PTP_CALLBACK_INSTANCE, PVOID lpParameter, PTP_TIMER)
{
    CSampleCredential* pThis = reinterpret_cast<CSampleCredential*>(lpParameter);
    if (!pThis || !pThis->_isValid.load()) return;

    if (pThis->_hWndMessage)
        PostMessageW(pThis->_hWndMessage, WM_PROMPT_COOLDOWN_TICK, 0, reinterpret_cast<LPARAM>(pThis));
}

void CSampleCredential::_OnCooldownTick()
=======
void CALLBACK CTetherCredential::_OnCooldownTimerFired(PTP_CALLBACK_INSTANCE, PVOID lpParameter, PTP_TIMER)
{
    CTetherCredential* pThis = reinterpret_cast<CTetherCredential*>(lpParameter);
    if (!pThis || !pThis->_isValid.load()) return;
    pThis->_OnCooldownTick();
}

void CTetherCredential::_OnCooldownTick()
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
{
    long long nowMs = GetTickCount64();
    long long endMs = _promptCooldownEndMs.load(std::memory_order_acquire);

    if (nowMs >= endMs)
    {
        if (_pCooldownTimer)
        {
            SetThreadpoolTimer(_pCooldownTimer, nullptr, 0, 0); // stop firing
            CloseThreadpoolTimer(_pCooldownTimer);
            _pCooldownTimer = nullptr;
        }
<<<<<<< HEAD
        if (_pCredProvCredentialEvents)
        {
            _pCredProvCredentialEvents->SetFieldInteractiveState(this, SFI_UNLOCK_PROMPT_BUTTON, CPFIS_NONE);
            _SetStatusText(L"Waiting for the Tether app on your phone...");
        }
=======
        ICredentialProviderCredentialEvents* pEvents = _GetCredentialEventsSafe();
        if (pEvents)
        {
            pEvents->SetFieldInteractiveState(this, SFI_UNLOCK_PROMPT_BUTTON, CPFIS_NONE);
            pEvents->Release();
        }
        _SetStatusText(_fPhoneConnected.load() ? L"Phone: Connected" : L"Phone: Disconnected");
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        return;
    }

    wchar_t statusText[64];
    swprintf_s(statusText, L"Unlock prompt sent - resend available in %d s", (int)((endMs - nowMs + 999) / 1000));
    _SetStatusText(statusText);
}

<<<<<<< HEAD
HRESULT CSampleCredential::GetFieldOptions(DWORD dwFieldID, CREDENTIAL_PROVIDER_CREDENTIAL_FIELD_OPTIONS* pcpcfo)
{
    try
    {
        *pcpcfo = CPCFO_NONE;
        if (dwFieldID == SFI_TILEIMAGE)
            *pcpcfo = CPCFO_ENABLE_TOUCH_KEYBOARD_AUTO_INVOKE;
=======
HRESULT CTetherCredential::GetFieldOptions(DWORD dwFieldID, CREDENTIAL_PROVIDER_CREDENTIAL_FIELD_OPTIONS* pcpcfo)
{
    try
    {
        if (!pcpcfo) return E_POINTER;
        *pcpcfo = CPCFO_NONE;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        return S_OK;
    }
    catch (...)
    {
        return E_UNEXPECTED;
    }
}

<<<<<<< HEAD
void CALLBACK CSampleCredential::_OnAppEventSignaled(PVOID lpParameter, BOOLEAN)
{
    CSampleCredential* pThis = reinterpret_cast<CSampleCredential*>(lpParameter);
    if (!pThis || !pThis->_isValid.load()) return;

    WriteDebugLog(L"CSampleCredential::_OnAppEventSignaled for instance %p", pThis);
=======
void CALLBACK CTetherCredential::_OnAppEventSignaled(PVOID lpParameter, BOOLEAN)
{
    CTetherCredential* pThis = reinterpret_cast<CTetherCredential*>(lpParameter);
    if (!pThis || !pThis->_isValid.load()) return;

    WriteDebugLog(L"CTetherCredential::_OnAppEventSignaled for instance %p", pThis);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    pThis->_fInstancePhoneAppTriggered.store(true);
    pThis->_fInstanceAutoLogonReady.store(true);
    g_fPhoneAppTriggered.store(true);
    g_fAutoLogonReady.store(true);

    if (pThis->_hAppEvent) ResetEvent(pThis->_hAppEvent);
<<<<<<< HEAD
    if (pThis->_hWndMessage)
    {
        PostMessageW(pThis->_hWndMessage, WM_SIGNAL_CREDENTIALS_CHANGED, 0, reinterpret_cast<LPARAM>(pThis));
    }
}

void CALLBACK CSampleCredential::_OnScreenEventSignaled(PVOID lpParameter, BOOLEAN)
{
    CSampleCredential* pThis = reinterpret_cast<CSampleCredential*>(lpParameter);
    if (!pThis || !pThis->_isValid.load()) return;

    if (pThis->_hWndMessage && !g_fPhoneScreenTriggered.load())
    {
        g_fPhoneScreenTriggered.store(true);
        g_fAutoLogonReady.store(true);
        if (pThis->_hScreenEvent) ResetEvent(pThis->_hScreenEvent);
        PostMessageW(pThis->_hWndMessage, WM_SIGNAL_CREDENTIALS_CHANGED, 0, reinterpret_cast<LPARAM>(pThis));
    }
}

void CSampleCredential::_StartBackgroundIPCListeners()
{
    if (g_fAutoLogonReady.load() || g_fPhoneAppTriggered.load())
        return;

    PSECURITY_DESCRIPTOR pSD = nullptr;
    // D:P(A;;GA;;;SY)(A;;GA;;;BA) -> Protected DACL, Grant Generic All to SYSTEM and Builtin Admins only
    if (ConvertStringSecurityDescriptorToSecurityDescriptorW(
        L"D:P(A;;GA;;;SY)(A;;GA;;;BA)",
=======
    if (pThis->_pProvider)
    {
        pThis->_pProvider->SignalCredentialsChanged();
    }
}

void CTetherCredential::_StartBackgroundIPCListeners()
{
    PSECURITY_DESCRIPTOR pSD = nullptr;
    if (ConvertStringSecurityDescriptorToSecurityDescriptorW(
        L"D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GR;;;AU)",
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        SDDL_REVISION_1,
        &pSD,
        nullptr))
    {
        SECURITY_ATTRIBUTES sa = { sizeof(SECURITY_ATTRIBUTES), pSD, FALSE };
        _hAppEvent = CreateEventW(&sa, TRUE, FALSE, L"Global\\TetherPhoneAppUnlocked");
        DWORD dwErr = GetLastError();
<<<<<<< HEAD
        LocalFree(pSD);

        if (_hAppEvent != nullptr)
        {
            if (dwErr == ERROR_ALREADY_EXISTS)
            {
                WriteDebugLog(L"Opened existing global event with secure attributes: TetherPhoneAppUnlocked");
=======
        if (_hAppEvent)
        {
            if (dwErr == ERROR_ALREADY_EXISTS)
            {
                if (!IsTrustedKernelObjectOwner(_hAppEvent))
                {
                    WriteDebugLog(L"SECURITY WARNING: Existing TetherPhoneAppUnlocked event has untrusted owner! Discarding.");
                    CloseHandle(_hAppEvent);
                    _hAppEvent = nullptr;
                }
                else
                {
                    SetKernelObjectSecurity(_hAppEvent, DACL_SECURITY_INFORMATION, pSD);
                    WriteDebugLog(L"Opened existing global event with verified owner: TetherPhoneAppUnlocked");
                }
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
            }
            else
            {
                WriteDebugLog(L"Created secure global event: TetherPhoneAppUnlocked");
            }
        }
<<<<<<< HEAD
        else
        {
            WriteDebugLog(L"CreateEventW failed (%u)", dwErr);
        }
    }
    else
    {
        WriteDebugLog(L"ConvertStringSecurityDescriptorToSecurityDescriptorW failed (%u)", GetLastError());
    }

    if (_hAppEvent == nullptr)
    {
        _hAppEvent = OpenEventW(EVENT_MODIFY_STATE | SYNCHRONIZE, FALSE, L"Global\\TetherPhoneAppUnlocked");
=======
        LocalFree(pSD);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    }

    if (_hAppEvent)
    {
        RegisterWaitForSingleObject(&_hWaitApp, _hAppEvent,
<<<<<<< HEAD
            CSampleCredential::_OnAppEventSignaled, this,
            INFINITE, WT_EXECUTEDEFAULT);
    }
}

void CALLBACK CSampleCredential::_OnIPCEventSignaled(PVOID lpParameter, BOOLEAN)
{
    CSampleCredential* pThis = reinterpret_cast<CSampleCredential*>(lpParameter);
    if (pThis && pThis->_pProvider && pThis->_isValid.load())
    {
        g_fAutoLogonReady.store(true);
        pThis->_pProvider->SignalCredentialsChanged();
    }
}

void CSampleCredential::_CreateMessageWindow()
{
    WNDCLASSEXW wcex = { sizeof(wcex) };
    wcex.lpfnWndProc = CSampleCredential::WebAuthMsgProc;
    wcex.hInstance = HINST_THISDLL;
    wcex.lpszClassName = L"TetherMessageWindowPool";
    RegisterClassExW(&wcex);
    _hWndMessage = CreateWindowExW(0, wcex.lpszClassName, nullptr, 0, 0, 0, 0, 0,
        HWND_MESSAGE, nullptr, HINST_THISDLL, this);
}

void WriteDebugLog(const wchar_t* format, ...)
{
    wchar_t buf[1024];
    va_list args;
    va_start(args, format);
    vswprintf_s(buf, sizeof(buf) / sizeof(wchar_t), format, args);
    va_end(args);
    OutputDebugStringW(buf);
    OutputDebugStringW(L"\n");

    // Persistent file logging to %ProgramData%\Tether\logs\credential-provider.log
    WCHAR szPath[MAX_PATH];
    DWORD dwEnvLen = GetEnvironmentVariableW(L"ProgramData", szPath, MAX_PATH);
    if (dwEnvLen > 0 && dwEnvLen < MAX_PATH)
    {
        PathAppendW(szPath, L"Tether");
        CreateDirectoryW(szPath, NULL);
        PathAppendW(szPath, L"logs");
        CreateDirectoryW(szPath, NULL);
        PathAppendW(szPath, L"credential-provider.log");

        HANDLE hFile = CreateFileW(szPath, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                                   NULL, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
        if (hFile != INVALID_HANDLE_VALUE)
        {
            // Limit log file size to ~5 MB
            LARGE_INTEGER fileSize;
            if (GetFileSizeEx(hFile, &fileSize) && fileSize.QuadPart > 5 * 1024 * 1024)
            {
                CloseHandle(hFile);
                hFile = CreateFileW(szPath, GENERIC_WRITE, FILE_SHARE_READ, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
            }

            if (hFile != INVALID_HANDLE_VALUE)
            {
                SYSTEMTIME st;
                GetLocalTime(&st);
                char line[2048];
                int n = sprintf_s(line, "[%04u-%02u-%02u %02u:%02u:%02u.%03u] %ls\r\n",
                                  st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, buf);
                if (n > 0)
                {
                    DWORD written = 0;
                    WriteFile(hFile, line, (DWORD)n, &written, NULL);
                }
                CloseHandle(hFile);
            }
        }
    }
}

void CSampleCredential::_DestroyMessageWindow()
{
    if (_hWndMessage)
    {
        DestroyWindow(_hWndMessage);
        _hWndMessage = nullptr;
        UnregisterClassW(L"TetherMessagePool", HINST_THISDLL);
    }
}
=======
            CTetherCredential::_OnAppEventSignaled, this,
            INFINITE, WT_EXECUTEDEFAULT);
    }
}
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4

<<<<<<< HEAD
#pragma once

#include <windows.h>
#include <strsafe.h>
#include <shlguid.h>
#include <propkey.h>
#include <atomic>
#include "common.h"
#include "dll.h"
#include "resource.h"
#include "TetherCredentialGlobals.h"

class CSampleProvider;

class CSampleCredential : public ICredentialProviderCredential2,
    public ICredentialProviderCredentialWithFieldOptions
{
public:
    IFACEMETHODIMP_(ULONG) AddRef() { return ++_cRef; }
    IFACEMETHODIMP_(ULONG) Release()
    {
        long cRef = --_cRef;
        if (!cRef) delete this;
        return cRef;
    }
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv)
    {
        static const QITAB qit[] = {
            QITABENT(CSampleCredential, ICredentialProviderCredential),
            QITABENT(CSampleCredential, ICredentialProviderCredential2),
            QITABENT(CSampleCredential, ICredentialProviderCredentialWithFieldOptions),
            {0},
        };
        return QISearch(this, qit, riid, ppv);
    }

    void SetProvider(CSampleProvider* pProvider) { _pProvider = pProvider; }

    IFACEMETHODIMP Advise(ICredentialProviderCredentialEvents* pcpce);
    IFACEMETHODIMP UnAdvise();
    IFACEMETHODIMP SetSelected(BOOL* pbAutoLogon);
    IFACEMETHODIMP SetDeselected();
    IFACEMETHODIMP GetFieldState(DWORD dwFieldID, CREDENTIAL_PROVIDER_FIELD_STATE* pcpfs, CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE* pcpfis);
    IFACEMETHODIMP GetStringValue(DWORD dwFieldID, PWSTR* ppwsz);
    IFACEMETHODIMP GetBitmapValue(DWORD dwFieldID, HBITMAP* phbmp);
    IFACEMETHODIMP GetCheckboxValue(DWORD dwFieldID, BOOL* pbChecked, PWSTR* ppwszLabel);
    IFACEMETHODIMP GetComboBoxValueCount(DWORD dwFieldID, DWORD* pcItems, DWORD* pdwSelectedItem);
    IFACEMETHODIMP GetComboBoxValueAt(DWORD dwFieldID, DWORD dwItem, PWSTR* ppwszItem);
    IFACEMETHODIMP GetSubmitButtonValue(DWORD dwFieldID, DWORD* pdwAdjacentTo);
    IFACEMETHODIMP SetStringValue(DWORD dwFieldID, PCWSTR pwz);
    IFACEMETHODIMP SetCheckboxValue(DWORD dwFieldID, BOOL bChecked);
    IFACEMETHODIMP SetComboBoxSelectedValue(DWORD dwFieldID, DWORD dwSelectedItem);
    IFACEMETHODIMP CommandLinkClicked(DWORD dwFieldID);
    IFACEMETHODIMP GetSerialization(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
        CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs,
        PWSTR* ppwszOptionalStatusText,
        CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon);
    IFACEMETHODIMP ReportResult(NTSTATUS ntsStatus, NTSTATUS ntsSubstatus,
        PWSTR* ppwszOptionalStatusText,
        CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon);

    IFACEMETHODIMP GetUserSid(PWSTR* ppszSid);

    IFACEMETHODIMP GetFieldOptions(DWORD dwFieldID, CREDENTIAL_PROVIDER_CREDENTIAL_FIELD_OPTIONS* pcpcfo);

public:
    HRESULT Initialize(CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus,
        const CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR* rgcpfd,
        const FIELD_STATE_PAIR* rgfsp,
        ICredentialProviderUser* pcpUser);
    HRESULT LoadStoredPasswordHashFromTpm();
    CSampleCredential();

private:
    virtual ~CSampleCredential();

    void _StartBackgroundIPCListeners();
    static void CALLBACK _OnIPCEventSignaled(PVOID lpParameter, BOOLEAN TimerOrWaitFired);
    static void CALLBACK _OnAppEventSignaled(PVOID lpParameter, BOOLEAN TimerOrWaitFired);
    static void CALLBACK _OnScreenEventSignaled(PVOID lpParameter, BOOLEAN TimerOrWaitFired);
    static LRESULT CALLBACK WebAuthMsgProc(HWND hWnd, UINT uMsg, WPARAM wParam, LPARAM lParam);
    void _CreateMessageWindow();
    void _DestroyMessageWindow();
    void _BeginUnlockPromptCooldown();
    static void CALLBACK _OnCooldownTimerFired(PTP_CALLBACK_INSTANCE Instance, PVOID lpParameter, PTP_TIMER Timer);
    void _OnCooldownTick();
    void _SetStatusText(PCWSTR pszStatus);

    HRESULT _PackActualPasswordCredential(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
        CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs,
        PCWSTR pszPassword);
    HRESULT _GetStoredPasswordAndPack(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
        CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs);
    HRESULT _GetManualPasswordAndPack(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
        CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs);
    HRESULT _VerifySaltedPassword(PCWSTR pwzEnteredPassword);
    bool _IsEncryptedPasswordBlobPresent();

private:
    long                                    _cRef;
    CREDENTIAL_PROVIDER_USAGE_SCENARIO      _cpus;
    CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR    _rgCredProvFieldDescriptors[SFI_NUM_FIELDS];
    FIELD_STATE_PAIR                        _rgFieldStatePairs[SFI_NUM_FIELDS];
    PWSTR                                   _rgFieldStrings[SFI_NUM_FIELDS];
    PWSTR                                   _pszUserSid;
    PWSTR                                   _pszQualifiedUserName;
    ICredentialProviderCredentialEvents* _pCredProvCredentialEvents;

    BOOL                                    _fChecked;
    DWORD                                   _dwComboIndex;
    bool                                    _fShowControls;
    bool                                    _fIsLocalUser;
    DWORD                                   _dwSelectedMethod;
    bool                                    _fBypassEnabled;
    PWSTR                                   _pszStoredPasswordHash;

    HRESULT                                 _VerifyTpmPassword(PCWSTR pwzEnteredPassword);
    CSampleProvider* _pProvider;

    HANDLE                                  _hAppEvent;
    HANDLE                                  _hScreenEvent;
    HANDLE                                  _hWaitApp;
    HANDLE                                  _hWaitScreen;
    HWND                                    _hWndMessage;

    PTP_TIMER                               _pCooldownTimer{ nullptr };

    std::atomic<bool>                       _isValid{ true };
    std::atomic<bool>                       _fInstancePhoneAppTriggered{ false };
    std::atomic<bool>                       _fInstanceAutoLogonReady{ false };
    std::atomic<long long>                  _promptCooldownEndMs{ 0 };
=======
#pragma once

#include <windows.h>
#include <strsafe.h>
#include <shlguid.h>
#include <propkey.h>
#include <atomic>
#include "common.h"
#include "dll.h"
#include "resource.h"
#include "TetherCredentialGlobals.h"

class CTetherProvider;
typedef CTetherProvider CSampleProvider;

class CTetherCredential : public ICredentialProviderCredential2,
    public ICredentialProviderCredentialWithFieldOptions
{
public:
    IFACEMETHODIMP_(ULONG) AddRef() { return ++_cRef; }
    IFACEMETHODIMP_(ULONG) Release()
    {
        long cRef = --_cRef;
        if (!cRef) delete this;
        return cRef;
    }
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv)
    {
        static const QITAB qit[] = {
            QITABENT(CTetherCredential, ICredentialProviderCredential),
            QITABENT(CTetherCredential, ICredentialProviderCredential2),
            QITABENT(CTetherCredential, ICredentialProviderCredentialWithFieldOptions),
            {0},
        };
        return QISearch(this, qit, riid, ppv);
    }

    void SetProvider(CTetherProvider* pProvider) { _pProvider = pProvider; }

    IFACEMETHODIMP Advise(ICredentialProviderCredentialEvents* pcpce);
    IFACEMETHODIMP UnAdvise();
    IFACEMETHODIMP SetSelected(BOOL* pbAutoLogon);
    IFACEMETHODIMP SetDeselected();
    IFACEMETHODIMP GetFieldState(DWORD dwFieldID, CREDENTIAL_PROVIDER_FIELD_STATE* pcpfs, CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE* pcpfis);
    IFACEMETHODIMP GetStringValue(DWORD dwFieldID, PWSTR* ppwsz);
    IFACEMETHODIMP GetBitmapValue(DWORD dwFieldID, HBITMAP* phbmp);
    IFACEMETHODIMP GetCheckboxValue(DWORD dwFieldID, BOOL* pbChecked, PWSTR* ppwszLabel);
    IFACEMETHODIMP GetComboBoxValueCount(DWORD dwFieldID, DWORD* pcItems, DWORD* pdwSelectedItem);
    IFACEMETHODIMP GetComboBoxValueAt(DWORD dwFieldID, DWORD dwItem, PWSTR* ppwszItem);
    IFACEMETHODIMP GetSubmitButtonValue(DWORD dwFieldID, DWORD* pdwAdjacentTo);
    IFACEMETHODIMP SetStringValue(DWORD dwFieldID, PCWSTR pwz);
    IFACEMETHODIMP SetCheckboxValue(DWORD dwFieldID, BOOL bChecked);
    IFACEMETHODIMP SetComboBoxSelectedValue(DWORD dwFieldID, DWORD dwSelectedItem);
    IFACEMETHODIMP CommandLinkClicked(DWORD dwFieldID);
    IFACEMETHODIMP GetSerialization(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
        CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs,
        PWSTR* ppwszOptionalStatusText,
        CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon);
    IFACEMETHODIMP ReportResult(NTSTATUS ntsStatus, NTSTATUS ntsSubstatus,
        PWSTR* ppwszOptionalStatusText,
        CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon);

    IFACEMETHODIMP GetUserSid(PWSTR* ppszSid);

    IFACEMETHODIMP GetFieldOptions(DWORD dwFieldID, CREDENTIAL_PROVIDER_CREDENTIAL_FIELD_OPTIONS* pcpcfo);

public:
    HRESULT Initialize(CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus,
        const CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR* rgcpfd,
        const FIELD_STATE_PAIR* rgfsp,
        ICredentialProviderUser* pcpUser);
    CTetherCredential();

private:
    virtual ~CTetherCredential();

    void _StartBackgroundIPCListeners();
    static void CALLBACK _OnAppEventSignaled(PVOID lpParameter, BOOLEAN TimerOrWaitFired);
    void _BeginUnlockPromptCooldown();
    static void CALLBACK _OnCooldownTimerFired(PTP_CALLBACK_INSTANCE Instance, PVOID lpParameter, PTP_TIMER Timer);
    static void CALLBACK _OnStatusTimerFired(PTP_CALLBACK_INSTANCE Instance, PVOID lpParameter, PTP_TIMER Timer);
    void _OnCooldownTick();
    void _SetStatusText(PCWSTR pszStatus);
    void _CheckStatusAndRefreshUi();
    void _PerformServiceActionAsync();
    ICredentialProviderCredentialEvents* _GetCredentialEventsSafe();

    HRESULT _PackActualPasswordCredential(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
        CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs,
        PCWSTR pszPassword);
    HRESULT _GetStoredPasswordAndPack(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
        CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs);
    bool _IsEncryptedPasswordBlobPresent();
    void _LoadFallbackAuthConfiguration();

private:
    std::atomic<long>                       _cRef;
    CREDENTIAL_PROVIDER_USAGE_SCENARIO      _cpus;
    CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR    _rgCredProvFieldDescriptors[SFI_NUM_FIELDS];
    FIELD_STATE_PAIR                        _rgFieldStatePairs[SFI_NUM_FIELDS];
    PWSTR                                   _rgFieldStrings[SFI_NUM_FIELDS];
    PWSTR                                   _pszUserSid;
    PWSTR                                   _pszQualifiedUserName;

    CRITICAL_SECTION                        _csCredentialEvents;
    ICredentialProviderCredentialEvents*    _pCredProvCredentialEvents;

    bool                                    _fIsLocalUser;
    CTetherProvider*                        _pProvider;

    HANDLE                                  _hAppEvent{ nullptr };
    HANDLE                                  _hWaitApp{ nullptr };

    PTP_TIMER                               _pCooldownTimer{ nullptr };
    PTP_TIMER                               _pStatusTimer{ nullptr };

    std::atomic<bool>                       _isValid{ true };
    std::atomic<bool>                       _fInstancePhoneAppTriggered{ false };
    std::atomic<bool>                       _fInstanceAutoLogonReady{ false };
    std::atomic<long long>                  _promptCooldownEndMs{ 0 };
    std::atomic<bool>                       _fPhoneConnected{ false };
    std::atomic<bool>                       _fServiceRunning{ false };
    std::atomic<bool>                       _prevServiceRunning{ false };
    std::atomic<bool>                       _prevPhoneConnected{ false };
    std::atomic<bool>                       _fServiceActionInProgress{ false };

    DWORD                                   _dwFallbackAuthType{ 0 };
    std::vector<DWORD>                      _availableMethods;
    DWORD                                   _dwSelectedMethodIndex{ 0 };
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
};
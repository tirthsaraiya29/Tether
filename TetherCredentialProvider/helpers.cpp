#include "helpers.h"
#include <intsafe.h>
#include <vector>
#include <bcrypt.h>
#pragma comment(lib, "shlwapi.lib")
#pragma comment(lib, "secur32.lib")
#pragma comment(lib, "credui.lib")
#pragma comment(lib, "bcrypt.lib")
HRESULT FieldDescriptorCoAllocCopy(
    _In_ const CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR &rcpfd,
    _Outptr_result_nullonfailure_ CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR **ppcpfd
    )
{
    HRESULT hr;
    *ppcpfd = nullptr;
    DWORD cbStruct = sizeof(**ppcpfd);
    CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR *pcpfd = (CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR*)CoTaskMemAlloc(cbStruct);
    if (pcpfd)
    {
        pcpfd->dwFieldID = rcpfd.dwFieldID;
        pcpfd->cpft = rcpfd.cpft;
        pcpfd->guidFieldType = rcpfd.guidFieldType;
        if (rcpfd.pszLabel)
        {
            hr = SHStrDupW(rcpfd.pszLabel, &pcpfd->pszLabel);
        }
        else
        {
            pcpfd->pszLabel = nullptr;
            hr = S_OK;
        }
    }
    else
    {
        hr = E_OUTOFMEMORY;
    }
    if (SUCCEEDED(hr))
    {
        *ppcpfd = pcpfd;
    }
    else
    {
        CoTaskMemFree(pcpfd);   
    }
    return hr;
}
HRESULT FieldDescriptorCopy(
    _In_ const CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR &rcpfd,
    _Out_ CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR *pcpfd
    )
{
    HRESULT hr;
    CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR cpfd;
    cpfd.dwFieldID = rcpfd.dwFieldID;
    cpfd.cpft = rcpfd.cpft;
    cpfd.guidFieldType = rcpfd.guidFieldType;
    if (rcpfd.pszLabel)
    {
        hr = SHStrDupW(rcpfd.pszLabel, &cpfd.pszLabel);
    }
    else
    {
        cpfd.pszLabel = nullptr;
        hr = S_OK;
    }
    if (SUCCEEDED(hr))
    {
        *pcpfd = cpfd;
    }
    return hr;
}
HRESULT UnicodeStringInitWithString(
    _In_ PWSTR pwz,
    _Out_ UNICODE_STRING *pus
    )
{
    HRESULT hr;
    if (pwz)
    {
        size_t lenString = wcslen(pwz);
        USHORT usCharCount;
        hr = SizeTToUShort(lenString, &usCharCount);
        if (SUCCEEDED(hr))
        {
            USHORT usSize;
            hr = SizeTToUShort(sizeof(wchar_t), &usSize);
            if (SUCCEEDED(hr))
            {
                hr = UShortMult(usCharCount, usSize, &(pus->Length)); 
                if (SUCCEEDED(hr))
                {
                    pus->MaximumLength = pus->Length;
                    pus->Buffer = pwz;
                    hr = S_OK;
                }
                else
                {
                    hr = HRESULT_FROM_WIN32(ERROR_ARITHMETIC_OVERFLOW);
                }
            }
        }
    }
    else
    {
        hr = E_INVALIDARG;
    }
    return hr;
}
static void _UnicodeStringPackedUnicodeStringCopy(
    __in const UNICODE_STRING& rus,
    __in PWSTR pwzBuffer,
    __out UNICODE_STRING *pus
    )
{
    pus->Length = rus.Length;
    pus->MaximumLength = rus.Length;
    pus->Buffer = pwzBuffer;
    CopyMemory(pus->Buffer, rus.Buffer, pus->Length);
}
HRESULT KerbInteractiveUnlockLogonInit(
    _In_ PWSTR pwzDomain,
    _In_ PWSTR pwzUsername,
    _In_ PWSTR pwzPassword,
    _In_ CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus,
    _Out_ KERB_INTERACTIVE_UNLOCK_LOGON *pkiul
    )
{
    KERB_INTERACTIVE_UNLOCK_LOGON kiul;
    ZeroMemory(&kiul, sizeof(kiul));
    KERB_INTERACTIVE_LOGON *pkil = &kiul.Logon;
    HRESULT hr = UnicodeStringInitWithString(pwzDomain, &pkil->LogonDomainName);
    if (SUCCEEDED(hr))
    {
        hr = UnicodeStringInitWithString(pwzUsername, &pkil->UserName);
        if (SUCCEEDED(hr))
        {
            hr = UnicodeStringInitWithString(pwzPassword, &pkil->Password);
            if (SUCCEEDED(hr))
            {
                switch (cpus)
                {
                case CPUS_UNLOCK_WORKSTATION:
                    pkil->MessageType = KerbWorkstationUnlockLogon;
                    hr = S_OK;
                    break;
                case CPUS_LOGON:
                    pkil->MessageType = KerbInteractiveLogon;
                    hr = S_OK;
                    break;
                case CPUS_CREDUI:
                    pkil->MessageType = (KERB_LOGON_SUBMIT_TYPE)0; 
                    hr = S_OK;
                    break;
                default:
                    hr = E_FAIL;
                    break;
                }
                if (SUCCEEDED(hr))
                {
                    CopyMemory(pkiul, &kiul, sizeof(*pkiul));
                }
            }
        }
    }
    return hr;
}
HRESULT KerbInteractiveUnlockLogonPack(
    _In_ const KERB_INTERACTIVE_UNLOCK_LOGON &rkiulIn,
    _Outptr_result_bytebuffer_(*pcb) BYTE **prgb,
    _Out_ DWORD *pcb
    )
{
    HRESULT hr;
    const KERB_INTERACTIVE_LOGON *pkilIn = &rkiulIn.Logon;
    DWORD cb = sizeof(rkiulIn) +
        pkilIn->LogonDomainName.Length +
        pkilIn->UserName.Length +
        pkilIn->Password.Length;
    KERB_INTERACTIVE_UNLOCK_LOGON *pkiulOut = (KERB_INTERACTIVE_UNLOCK_LOGON*)CoTaskMemAlloc(cb);
    if (pkiulOut)
    {
        ZeroMemory(&pkiulOut->LogonId, sizeof(pkiulOut->LogonId));
        BYTE *pbBuffer = (BYTE*)pkiulOut + sizeof(*pkiulOut);
        KERB_INTERACTIVE_LOGON *pkilOut = &pkiulOut->Logon;
        pkilOut->MessageType = pkilIn->MessageType;
        _UnicodeStringPackedUnicodeStringCopy(pkilIn->LogonDomainName, (PWSTR)pbBuffer, &pkilOut->LogonDomainName);
        pkilOut->LogonDomainName.Buffer = (PWSTR)(pbBuffer - (BYTE*)pkiulOut);
        pbBuffer += pkilOut->LogonDomainName.Length;
        _UnicodeStringPackedUnicodeStringCopy(pkilIn->UserName, (PWSTR)pbBuffer, &pkilOut->UserName);
        pkilOut->UserName.Buffer = (PWSTR)(pbBuffer - (BYTE*)pkiulOut);
        pbBuffer += pkilOut->UserName.Length;
        _UnicodeStringPackedUnicodeStringCopy(pkilIn->Password, (PWSTR)pbBuffer, &pkilOut->Password);
        pkilOut->Password.Buffer = (PWSTR)(pbBuffer - (BYTE*)pkiulOut);
        *prgb = (BYTE*)pkiulOut;
        *pcb = cb;
        hr = S_OK;
    }
    else
    {
        hr = E_OUTOFMEMORY;
    }
    return hr;
}
static HRESULT _LsaInitString(
    __out PSTRING pszDestinationString,
    __in PCSTR pszSourceString
    )
{
    size_t cchLength = strlen(pszSourceString);
    USHORT usLength;
    HRESULT hr = SizeTToUShort(cchLength, &usLength);
    if (SUCCEEDED(hr))
    {
        pszDestinationString->Buffer = (PCHAR)pszSourceString;
        pszDestinationString->Length = usLength;
        pszDestinationString->MaximumLength = pszDestinationString->Length+1;
        hr = S_OK;
    }
    return hr;
}
HRESULT RetrieveNegotiateAuthPackage(_Out_ ULONG *pulAuthPackage)
{
    HRESULT hr;
    HANDLE hLsa;
    NTSTATUS status = LsaConnectUntrusted(&hLsa);
    if (SUCCEEDED(HRESULT_FROM_NT(status)))
    {
        ULONG ulAuthPackage;
        LSA_STRING lsaszKerberosName;
        _LsaInitString(&lsaszKerberosName, NEGOSSP_NAME_A);
        status = LsaLookupAuthenticationPackage(hLsa, &lsaszKerberosName, &ulAuthPackage);
        if (SUCCEEDED(HRESULT_FROM_NT(status)))
        {
            *pulAuthPackage = ulAuthPackage;
            hr = S_OK;
        }
        else
        {
            hr = HRESULT_FROM_NT(status);
        }
        LsaDeregisterLogonProcess(hLsa);
    }
    else
    {
        hr = HRESULT_FROM_NT(status);
    }
    return hr;
}
static HRESULT _ProtectAndCopyString(
    _In_ PCWSTR pwzToProtect,
    _Outptr_result_nullonfailure_ PWSTR *ppwzProtected
    )
{
    *ppwzProtected = nullptr;
    PWSTR pwzToProtectCopy;
    HRESULT hr = SHStrDupW(pwzToProtect, &pwzToProtectCopy);
    if (SUCCEEDED(hr))
    {
        DWORD cchProtected = 0;
        if (!CredProtectW(FALSE, pwzToProtectCopy, (DWORD)wcslen(pwzToProtectCopy)+1, nullptr, &cchProtected, nullptr))
        {
            DWORD dwErr = GetLastError();
            if ((ERROR_INSUFFICIENT_BUFFER == dwErr) && (0 < cchProtected))
            {
                PWSTR pwzProtected = (PWSTR)CoTaskMemAlloc(cchProtected * sizeof(wchar_t));
                if (pwzProtected)
                {
                    if (CredProtectW(FALSE, pwzToProtectCopy, (DWORD)wcslen(pwzToProtectCopy)+1, pwzProtected, &cchProtected, nullptr))
                    {
                        *ppwzProtected = pwzProtected;
                        hr = S_OK;
                    }
                    else
                    {
                        SecureZeroMemory(pwzProtected, cchProtected * sizeof(wchar_t));
                        CoTaskMemFree(pwzProtected);
                        dwErr = GetLastError();
                        hr = HRESULT_FROM_WIN32(dwErr);
                    }
                }
                else
                {
                    hr = E_OUTOFMEMORY;
                }
            }
            else
            {
                hr = HRESULT_FROM_WIN32(dwErr);
            }
        }
        else
        {
            hr = E_UNEXPECTED;
        }
        if (pwzToProtectCopy)
        {
            SecureZeroMemory(pwzToProtectCopy, wcslen(pwzToProtectCopy) * sizeof(wchar_t));
            CoTaskMemFree(pwzToProtectCopy);
        }
    }
    return hr;
}
HRESULT ProtectIfNecessaryAndCopyPassword(
    _In_ PCWSTR pwzPassword,
    _In_ CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus,
    _Outptr_result_nullonfailure_ PWSTR *ppwzProtectedPassword
    )
{
    *ppwzProtectedPassword = nullptr;
    HRESULT hr;
    if (pwzPassword && *pwzPassword)
    {
        PWSTR pwzPasswordCopy;
        hr = SHStrDupW(pwzPassword, &pwzPasswordCopy);
        if (SUCCEEDED(hr))
        {
            bool bCredAlreadyEncrypted = false;
            CRED_PROTECTION_TYPE protectionType;
            if (CredIsProtectedW(pwzPasswordCopy, &protectionType))
            {
                if (CredUnprotected != protectionType)
                {
                    bCredAlreadyEncrypted = true;
                }
            }
            if (CPUS_CREDUI == cpus || bCredAlreadyEncrypted)
            {
                hr = SHStrDupW(pwzPasswordCopy, ppwzProtectedPassword);
            }
            else
            {
                hr = _ProtectAndCopyString(pwzPasswordCopy, ppwzProtectedPassword);
            }
            if (pwzPasswordCopy)
            {
                SecureZeroMemory(pwzPasswordCopy, wcslen(pwzPasswordCopy) * sizeof(wchar_t));
                CoTaskMemFree(pwzPasswordCopy);
            }
        }
    }
    else
    {
        hr = SHStrDupW(L"", ppwzProtectedPassword);
    }
    return hr;
}
void KerbInteractiveUnlockLogonUnpackInPlace(
    _Inout_updates_bytes_(cb) KERB_INTERACTIVE_UNLOCK_LOGON *pkiul,
    DWORD cb
    )
{
    if (sizeof(*pkiul) <= cb)
    {
        KERB_INTERACTIVE_LOGON *pkil = &pkiul->Logon;
        if (((ULONG_PTR)pkil->LogonDomainName.Buffer + pkil->LogonDomainName.MaximumLength <= cb) &&
            ((ULONG_PTR)pkil->UserName.Buffer + pkil->UserName.MaximumLength <= cb) &&
            ((ULONG_PTR)pkil->Password.Buffer + pkil->Password.MaximumLength <= cb))
        {
            pkil->LogonDomainName.Buffer = pkil->LogonDomainName.Buffer
                ? (PWSTR)((BYTE*)pkiul + (ULONG_PTR)pkil->LogonDomainName.Buffer)
                : nullptr;
            pkil->UserName.Buffer = pkil->UserName.Buffer
                ? (PWSTR)((BYTE*)pkiul + (ULONG_PTR)pkil->UserName.Buffer)
                : nullptr;
            pkil->Password.Buffer = pkil->Password.Buffer
                ? (PWSTR)((BYTE*)pkiul + (ULONG_PTR)pkil->Password.Buffer)
                : nullptr;
        }
    }
}
HRESULT KerbInteractiveUnlockLogonRepackNative(
    _In_reads_bytes_(cbWow) BYTE *rgbWow,
    _In_ DWORD cbWow,
    _Outptr_result_bytebuffer_(*pcbNative) BYTE **prgbNative,
    _Out_ DWORD *pcbNative
    )
{
    HRESULT hr = E_OUTOFMEMORY;
    PWSTR pszDomainUsername = nullptr;
    DWORD cchDomainUsername = 0;
    PWSTR pszPassword = nullptr;
    DWORD cchPassword = 0;
    *prgbNative = nullptr;
    *pcbNative = 0;
    CredUnPackAuthenticationBufferW(CRED_PACK_WOW_BUFFER, rgbWow, cbWow, pszDomainUsername, &cchDomainUsername, nullptr, nullptr, pszPassword, &cchPassword);
    if (ERROR_INSUFFICIENT_BUFFER == GetLastError())
    {
        pszDomainUsername = (PWSTR) LocalAlloc(0, cchDomainUsername * sizeof(wchar_t));
        if (pszDomainUsername)
        {
            pszPassword = (PWSTR) LocalAlloc(0, cchPassword * sizeof(wchar_t));
            if (pszPassword)
            {
                if (CredUnPackAuthenticationBufferW(CRED_PACK_WOW_BUFFER, rgbWow, cbWow, pszDomainUsername, &cchDomainUsername, nullptr, nullptr, pszPassword, &cchPassword))
                {
                    hr = S_OK;
                }
                else
                {
                    hr = GetLastError();
                }
            }
        }
    }
    if (SUCCEEDED(hr))
    {
        hr = E_OUTOFMEMORY;
        CredPackAuthenticationBufferW(0, pszDomainUsername, pszPassword, *prgbNative, pcbNative);
        if (ERROR_INSUFFICIENT_BUFFER == GetLastError())
        {
            *prgbNative = (BYTE*) LocalAlloc(LMEM_ZEROINIT, *pcbNative);
            if (*prgbNative)
            {
                if (CredPackAuthenticationBufferW(0, pszDomainUsername, pszPassword, *prgbNative, pcbNative))
                {
                    hr = S_OK;
                }
                else
                {
                    LocalFree(*prgbNative);
                }
            }
        }
    }
    LocalFree(pszDomainUsername);
    if (pszPassword)
    {
        SecureZeroMemory(pszPassword, cchPassword * sizeof(wchar_t));
        LocalFree(pszPassword);
    }
    return hr;
}
HRESULT DomainUsernameStringAlloc(
    _In_ PCWSTR pwszDomain,
    _In_ PCWSTR pwszUsername,
    _Outptr_result_nullonfailure_ PWSTR *ppwszDomainUsername
    )
{
    HRESULT hr;
    *ppwszDomainUsername = nullptr;
    size_t cchDomain = wcslen(pwszDomain);
    size_t cchUsername = wcslen(pwszUsername);
    size_t cbLen = sizeof(wchar_t) * (cchDomain + 1 + cchUsername +1);
    PWSTR pwszDest = (PWSTR)HeapAlloc(GetProcessHeap(), 0, cbLen);
    if (pwszDest)
    {
        hr = StringCbPrintfW(pwszDest, cbLen, L"%s\\%s", pwszDomain, pwszUsername);
        if (SUCCEEDED(hr))
        {
            *ppwszDomainUsername = pwszDest;
        }
        else
        {
            HeapFree(GetProcessHeap(), 0, pwszDest);
        }
    }
    else
    {
        hr = E_OUTOFMEMORY;
    }
    return hr;
}
HRESULT SplitDomainAndUsername(PCWSTR pszQualifiedUserName,
    PWSTR* ppszDomain, PWSTR* ppszUsername)
{
    if (!pszQualifiedUserName || !ppszDomain || !ppszUsername)
        return E_INVALIDARG;
    *ppszDomain = nullptr;
    *ppszUsername = nullptr;
    const wchar_t* pchAt = wcschr(pszQualifiedUserName, L'@');
    if (pchAt)
    {
        size_t lenUser = pchAt - pszQualifiedUserName;
        PWSTR user = (PWSTR)CoTaskMemAlloc((lenUser + 1) * sizeof(WCHAR));
        if (!user) return E_OUTOFMEMORY;
        wcsncpy_s(user, lenUser + 1, pszQualifiedUserName, lenUser);
        PWSTR domain = (PWSTR)CoTaskMemAlloc((wcslen(pchAt + 1) + 1) * sizeof(WCHAR));
        if (!domain) { CoTaskMemFree(user); return E_OUTOFMEMORY; }
        wcscpy_s(domain, wcslen(pchAt + 1) + 1, pchAt + 1);
        *ppszDomain = domain;
        *ppszUsername = user;
        return S_OK;
    }
    const wchar_t* pchWhack = wcschr(pszQualifiedUserName, L'\\');
    if (pchWhack)
    {
        size_t lenDomain = pchWhack - pszQualifiedUserName;
        PWSTR domain = (PWSTR)CoTaskMemAlloc((lenDomain + 1) * sizeof(WCHAR));
        if (!domain) return E_OUTOFMEMORY;
        wcsncpy_s(domain, lenDomain + 1, pszQualifiedUserName, lenDomain);
        PWSTR user = (PWSTR)CoTaskMemAlloc((wcslen(pchWhack + 1) + 1) * sizeof(WCHAR));
        if (!user) { CoTaskMemFree(domain); return E_OUTOFMEMORY; }
        wcscpy_s(user, wcslen(pchWhack + 1) + 1, pchWhack + 1);
        *ppszDomain = domain;
        *ppszUsername = user;
        return S_OK;
    }
    WCHAR computerName[MAX_COMPUTERNAME_LENGTH + 1];
    DWORD size = ARRAYSIZE(computerName);
    if (!GetComputerNameW(computerName, &size))
        wcscpy_s(computerName, L".");
    HRESULT hr = SHStrDupW(computerName, ppszDomain);
    if (SUCCEEDED(hr))
        hr = SHStrDupW(pszQualifiedUserName, ppszUsername);
    return hr;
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
bool VerifyFallbackCredentialPBKDF2(_In_ PCWSTR pszEnteredCredential, _In_reads_bytes_(cbPayload) const BYTE* pbPayload, _In_ DWORD cbPayload, _In_ DWORD dwExpectedType)
{
    if (pszEnteredCredential == nullptr || pbPayload == nullptr || cbPayload < 59)
        return false;
    const bool legacySha256 = pbPayload[0] == 'T' && pbPayload[1] == 'M' &&
        pbPayload[2] == 'A' && pbPayload[3] == 'P';
    const bool currentSha512 = pbPayload[0] == 'T' && pbPayload[1] == 'M' &&
        pbPayload[2] == 'A' && pbPayload[3] == '2';
    if (!legacySha256 && !currentSha512)
        return false;
    const BYTE expectedHashLength = legacySha256 ? 32 : 64;
    const DWORD expectedPayloadLength = legacySha256 ? 59 : 91;
    if (cbPayload != expectedPayloadLength)
        return false;
    BYTE bType = pbPayload[4];
    if (dwExpectedType != 0 && bType != static_cast<BYTE>(dwExpectedType))
        return false;
    BYTE bSaltLen = pbPayload[5];
    if (bSaltLen != 16)
        return false;
    const BYTE* pbSalt = pbPayload + 6;
    DWORD dwIterations = 0;
    memcpy(&dwIterations, pbPayload + 6 + bSaltLen, sizeof(dwIterations));
    const DWORD minimumIterations = legacySha256 ? 100000 : 600000;
    if (dwIterations < minimumIterations || dwIterations > 2000000)
        return false;
    BYTE bHashLen = pbPayload[6 + bSaltLen + 4];
    if (bHashLen != expectedHashLength)
        return false;
    const BYTE* pbStoredHash = pbPayload + 6 + bSaltLen + 4 + 1;
    int cbUtf8 = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, pszEnteredCredential, -1, nullptr, 0, nullptr, nullptr);
    if (cbUtf8 <= 1)
        return false;
    std::vector<char> utf8Buffer(static_cast<size_t>(cbUtf8), 0);
    if (WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, pszEnteredCredential, -1,
        utf8Buffer.data(), cbUtf8, nullptr, nullptr) == 0)
    {
        SecureZeroMemory(utf8Buffer.data(), utf8Buffer.size());
        return false;
    }
    DWORD dwPasswordLen = static_cast<DWORD>(cbUtf8 - 1);
    BCRYPT_ALG_HANDLE hAlg = nullptr;
    const LPCWSTR algorithm = legacySha256 ? BCRYPT_SHA256_ALGORITHM : BCRYPT_SHA512_ALGORITHM;
    NTSTATUS status = BCryptOpenAlgorithmProvider(&hAlg, algorithm, nullptr, BCRYPT_ALG_HANDLE_HMAC_FLAG);
    if (!BCRYPT_SUCCESS(status))
    {
        SecureZeroMemory(utf8Buffer.data(), utf8Buffer.size());
        return false;
    }
    BYTE derivedKey[64] = { 0 };
    status = BCryptDeriveKeyPBKDF2(
        hAlg,
        reinterpret_cast<PUCHAR>(utf8Buffer.data()),
        dwPasswordLen,
        const_cast<PUCHAR>(pbSalt),
        bSaltLen,
        dwIterations,
        derivedKey,
        expectedHashLength,
        0
    );
    BCryptCloseAlgorithmProvider(hAlg, 0);
    SecureZeroMemory(utf8Buffer.data(), utf8Buffer.size());
    if (!BCRYPT_SUCCESS(status))
    {
        SecureZeroMemory(derivedKey, sizeof(derivedKey));
        return false;
    }
    BYTE difference = 0;
    for (DWORD i = 0; i < expectedHashLength; ++i)
        difference |= static_cast<BYTE>(derivedKey[i] ^ pbStoredHash[i]);
    SecureZeroMemory(derivedKey, sizeof(derivedKey));
    return difference == 0;
}

<<<<<<< HEAD
// CSampleCredentialGlobals.cpp
#include "TetherCredentialGlobals.h"

std::atomic<DWORD> g_dwSelectedMethod{ 0 };
std::atomic<bool> g_fBypassTriggered{ false };
std::atomic<bool> g_fPhoneAppTriggered{ false };
std::atomic<bool> g_fPhoneScreenTriggered{ false };
=======
// TetherCredentialGlobals.cpp
#include "TetherCredentialGlobals.h"

std::atomic<DWORD> g_dwSelectedMethod{ 0 };
std::atomic<bool> g_fBypassTriggered{ false };
std::atomic<bool> g_fPhoneAppTriggered{ false };
std::atomic<bool> g_fPhoneScreenTriggered{ false };
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
std::atomic<bool> g_fAutoLogonReady{ false };
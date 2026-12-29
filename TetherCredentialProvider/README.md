# Windows Credential Provider

## Purpose

This directory implements Tether's native Windows Credential Provider integration. It is the component Windows LogonUI loads to display a Tether credential tile and participate in supported sign-in/unlock scenarios. This is a sensitive OS integration point: defects can affect the ability to sign in to Windows, not merely the Tether application UI.

## Main components

- **TetherProvider.cpp / TetherProvider.h** — implement the COM Credential Provider object, enumerate credential tiles, expose supported fields, and coordinate credential object creation for Windows logon scenarios.
- **TetherCredential.cpp / TetherCredential.h** — implement the individual credential tile, its field state, user interaction, serialization, and authentication hand-off. Keep secrets short-lived and clear sensitive buffers.
- **Dll.cpp / Dll.h** — DLL entry and COM server lifecycle integration.
- **TetherCredentialGlobals.cpp / TetherCredentialGlobals.h** — shared provider/credential state. Keep global lifetime and synchronization explicit; avoid cross-user or cross-session state leakage.
- **helpers.cpp / helpers.h** — native helper functions used by the provider. Preserve safe string handling, error propagation, and resource ownership.
- **common.h, framework.h, guid.cpp, guid.h, resource.h, resources.rc** — shared native declarations, framework inclusion, COM identifiers, resource identifiers, and compiled resource definitions.
- **TetherCredentialProvider.vcxproj / .filters** — Visual C++ build inputs and IDE organization. Verify source inclusion and configuration for every supported architecture/build configuration.
- **register.reg / Unregister.reg** — registry registration and removal data. These files affect whether LogonUI can discover the provider and must remain paired and reversible.
- **tethercredentialprovider.def** — exported symbol definition used by the native DLL.
- **tether.ico / tileimage.bmp** — branding resources used by the credential tile.

## Security and recovery rules

Credential Provider code executes inside a critical Windows sign-in path. Never assume the communication service is running, the network is available, or the phone is reachable. Preserve the ordinary Windows credential providers and the user's ability to recover through supported local authentication. Tether failure must not create a lockout.

Validate all data crossing process boundaries. Do not log PINs, passwords, serialized credentials, private keys, or full authentication payloads. Ensure COM references, buffers, handles, and asynchronous operations have correct ownership and teardown. Registry changes must be reversible and must not disable unrelated sign-in providers.

## Validation

Build the native project with the supported Visual Studio toolchain and run Tether.NativeTests. Test install, registration, unregistration, provider enumeration, supported logon scenarios, phone unavailable, service unavailable, network loss, malformed IPC response, cancellation, and recovery through ordinary Windows sign-in on a disposable VM. Never validate a Credential Provider change only on the developer's primary machine.
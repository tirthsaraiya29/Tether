# Tether Code Signing, Manifest Detached Signature & Authenticode Architecture

## 1. Overview & Security Invariants

Tether enforces cryptographic authenticity and integrity across all update channels. An update compromises the entire workstation if tampered with because:
1. `Tether.Updater.exe` runs with elevated administrative privileges (`Verb = "runas"` / `requireAdministrator`).
2. The updater overwrites core system binaries and installs the Windows Credential Provider DLL into `%SystemRoot%\System32\TetherCredentialProvider.dll`, which runs directly inside `Winlogon.exe` (Session 0 LogonUI).

To eliminate local privilege escalation (LPE) and remote tampering:
- **Raw Manifest Detached Signature Verification (F2.1):** Every update manifest (`update-manifest.json`) MUST be accompanied by a detached cryptographic signature (`update-manifest.json.sig`). Raw bytes are verified against `AuthenticodeVerifier.PinnedManifestPublicKey` *prior* to JSON deserialization or trusting any manifest entries.
- **Fail-Closed Enforcement (F2.2):** Missing, forged, or invalid signatures abort execution immediately (exit code `14`), preventing any file replacement, service manipulation, or UI prompts.
- **Payload Hash Pre-Verification (F2.3):** Staged payload archives and files are checked for exact SHA-256 match against the authenticated manifest before extraction or execution.
- **Pinned Publisher Identity Verification (F2.4):** PE Authenticode verification enforces exact Distinguished Name / Organization matching (`ExpectedPublisherSubject = "CN=Tether Project, O=Tether, C=US"`) or pinned certificate thumbprint / public key, completely eliminating loose substring matching.

---

## 2. Production Code Signing Prerequisites

For official production releases:

### 2.1 Authenticode Code Signing Certificate
- **Type:** Extended Validation (EV) Code Signing Certificate issued by a Microsoft Trusted Root Certification Authority (e.g., DigiCert, Sectigo).
- **Subject Distinguished Name:**
  - `CN = Tether Project`
  - `O = Tether`
  - `C = US`
  - `ExpectedPublisherSubject = "CN=Tether Project, O=Tether, C=US"`
- **Hardware Security Module (HSM):**
  - EV code signing certificates require private key storage in a FIPS 140-2 Level 2+ physical hardware security module / cryptographic token, or cloud HSM (such as Azure Trusted Signing / Google Cloud KMS).
  - Private keys are non-exportable and never stored on local development disks or in Git.
- **Timestamping Authority:**
  - RFC 3161 compliant timestamp server (e.g., `http://timestamp.digicert.com` or `http://timestamp.sectigo.com`).
  - Algorithm: SHA-256 (`/tr http://timestamp.digicert.com /td sha256`).

### Post-quantum migration status

The updater now includes a strict raw FIPS 204 ML-DSA-65 detached-signature verifier and selects it for the exact 3309-byte signature encoding. The pinned production ML-DSA-65 public-key constant is intentionally empty until the release key is generated and its private half is placed in approved offline/HSM custody. Consequently, ML-DSA-65 signatures currently fail closed without a provisioned pin, while the existing pinned ECDSA P-256 verifier remains enabled for legacy release compatibility. This branch does not yet have a provisioned production PQ release key or a completed key-rotation ceremony. Do not describe update-manifest signing as post-quantum until the public pin, private-key custody, release pipeline, and signed production artifacts are all in place.

### Migration behavior and release assets

During the migration window, publish both detached assets over the exact same raw manifest bytes:

- `update-manifest.json.sig` — legacy ECDSA P-256 signature for already-installed clients.
- `update-manifest.json.ml-dsa-65.sig` — raw 3309-byte FIPS 204 ML-DSA-65 signature for clients with the PQ public-key pin provisioned.

The desktop updater selects the legacy asset while `PinnedManifestMlDsa65PublicKey` is empty. Once the ML-DSA-65 public key is pinned in the binary, the PQ asset becomes mandatory; if it is missing or invalid, update verification fails closed and does not fall back to ECDSA. Older clients continue to use the legacy asset. Do not provision the pin until the matching private key is available in the approved signing system and the release pipeline can produce the PQ asset.

The ML-DSA-65 verifier accepts the raw FIPS 204 signature bytes, not Base64 text. The pinned public key is the raw 1952-byte FIPS 204 encoding represented as Base64 in source. Never put the private seed in Git, build artifacts, repository variables, or ordinary environment files.

### 2.2 Manifest Signing Keypair (ECDSA P-256)
- **Algorithm:** ECDSA with NIST P-256 curve (`SHA256withECDSA`).
- **Pinned Public Key (SPKI Base64):**
  ```
  MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEBOKjo1fTCzu80u60neU94VHRXMQHvUPtFX2Cnl+zyJp2GIKrS3Zw3Ignio5Tdwba/jHl3vD6AJPt3RsQF0Db9Q==
  ```
  Embedded in `shared/Tether.Shared/Security/AuthenticodeVerifier.cs` as `PinnedManifestPublicKey`.
- **Private Key Storage:**
  - Kept in secure CI/CD secrets vault or hardware signing enclave.
  - Generates detached signature `update-manifest.json.sig` over raw `update-manifest.json` bytes.

---

## 3. Release Pipeline Signing Procedure

1. **Build Binaries:**
   ```powershell
   dotnet build Tether.slnx -c Release -v q --nologo
   ```
2. **Sign Native and Managed PE Binaries:**
   ```powershell
   signtool sign /sha1 <THUMBPRINT> /tr http://timestamp.digicert.com /td sha256 /fd sha256 `
       bin\Release\net10.0-windows\Tether.DesktopUI.exe `
       bin\Release\net10.0-windows\Tether.Updater.exe `
       bin\Release\net10.0-windows\TetherCredentialProvider.dll
   ```
3. **Assemble Payload Archive:**
   Compress release binaries into `update_payload.zip`. Compute its SHA-256:
   ```powershell
   $payloadHash = (Get-FileHash -Algorithm SHA256 .\update_payload.zip).Hash.ToLowerInvariant()
   ```
4. **Generate `update-manifest.json`:**
   Populate file hashes, file sizes, and top-level `payloadSha256`.
5. **Generate Detached Signature `update-manifest.json.sig`:**
   Sign `update-manifest.json` bytes using ECDSA P-256 private key:
   ```powershell
   # OpenSSL or .NET ECDsa tool
   openssl dgst -sha256 -sign manifest_privkey.pem -out update-manifest.json.sig update-manifest.json
   ```
6. **Publish Release Assets to GitHub:**
   - `update-manifest.json`
   - `update-manifest.json.sig`
   - `update_payload.zip`
   - `Tether-Setup-<version>.exe`

---

## 4. Development & Test Mock Semantics

In developer environments and CI test runners where official EV hardware tokens are physically unavailable:
- **`UpdateEnvironment.IsDebugOrDevEnvironment()`:**
  Detects debug configurations, `TETHER_DEV=1`, `TETHER_DEBUG=1`, `TETHER_SKIP_UPDATES=1`, attached debuggers, or compilation under bin/Debug. In this mode, background update checks are suppressed to prevent interference.
- **Fail-Closed Staging & Pinning Verification:**
  When testing Authenticode or manifest signature verification programmatically:
  - Unit tests use programmatic `ECDsa.Create(ECCurve.NamedCurves.nistP256)` instances to sign test manifests and verify both valid and tampered scenarios (see `SecurityRemediationRegressionTests.cs`).
  - Unit tests pass `pinnedThumbprint` to test `VerifyFileAuthenticode` without requiring public CA trust anchors.
- **External Blocker Note (F2.5):**
  Official Authenticode signing requires the production EV hardware token. Local builds of `Tether.DesktopUI.exe` and `Tether.Updater.exe` remain unsigned during local development. In production deployments, unsigned binaries fail closed.

---

## 5. Key Rotation, Revocation, Emergency Recovery & Preflight

- **Key Rotation:** Before retiring an active ML-DSA-65 or ECDSA P-256 manifest-signing key, generate the replacement key in the approved offline/HSM custody boundary, embed both current and next public-key pins in a transitional updater release, dual-sign manifests during the overlap window, and remove the retired pin in the subsequent release.
- **Key Revocation & Emergency Recovery:** If a manifest-signing key is compromised, revoke it immediately in the HSM/signing service, publish an emergency update signed by the pre-pinned backup/next key (or instruct users to install the signed installer from the verified GitHub Release), and never ship an unsigned manifest or empty-pin fallback.
- **Safe Preflight / Test Path:** CI and local tests use ephemeral programmatic `MlDsa65ManifestSignature.GenerateSeed()` / `ECDsa.Create()` keys passed explicitly to verification helpers; `AuthenticodeVerifier.PinnedManifestMlDsa65PublicKey` remains empty in source until production custody is provisioned, keeping the production PQ manifest-signing gate closed.

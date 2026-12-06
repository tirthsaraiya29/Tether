# MSI Windows GitHub Actions runner

This repository can use the MSI as an optional, repository-scoped Windows self-hosted runner for trusted Windows CI and selected CodeQL languages. GitHub-hosted runners remain the fallback.

## Runner identity

Configure the MSI with these values:

- Runner name: `msi-windows-runner`
- Labels: `msi`, `ci`, `codeql` (GitHub also adds `self-hosted`, `windows`, and `x64`)
- Work directory: `_work`
- Maximum parallel jobs: 1
- Repository: `https://github.com/tirthsaraiya29/Tether`

The workflows specifically require the runner name and the `msi`, `windows`, and `x64` labels. Do not rename it or remove those labels without updating both workflow router jobs.

## Runner-status credential

The GitHub Actions default `GITHUB_TOKEN` cannot list repository self-hosted runners because GitHub requires repository administrator access for that endpoint. Create a **fine-grained personal access token** scoped only to `tirthsaraiya29/Tether`, with **Repository permissions → Administration: Read-only** and no other write permissions. Add it as the repository Actions secret `RUNNER_STATUS_TOKEN` under **Settings → Secrets and variables → Actions**. The token is used only by the small GitHub-hosted routing jobs to read runner status; it is never passed to the MSI job. If the secret is absent, expired, or the API request fails, workflows safely keep the GitHub-hosted fallback. Rotate or revoke the token if it is exposed.

## Windows prerequisites

Install and keep updated:

1. Windows 11 x64, fully patched.
2. Git for Windows (includes Git Bash; useful for local maintenance).
3. .NET 10 SDK (x64).
4. Visual Studio 2022 Build Tools with **Desktop development with C++**, MSBuild, the MSVC v143 x64/x86 build tools, and a Windows 10/11 SDK.
5. PowerShell 7 is recommended; Windows PowerShell 5.1 is sufficient for the runner service.
6. At least 15 GB free disk space for checkout, SDKs, build output, and temporary files.

The CI workflow installs/selects .NET 10 and resolves MSBuild using `microsoft/setup-msbuild`. The MSI must have the Visual Studio C++ toolchain and Windows SDK because the Windows job builds the Credential Provider and native regression harness.

Android and Linux jobs remain on their existing GitHub-hosted Linux runners. The release workflow is deliberately not routed to the MSI because it handles release-signing material.

## Install the GitHub runner

1. On GitHub, open **Tether → Settings → Actions → Runners → New self-hosted runner**.
2. Select **Windows** and **x64**.
3. On the MSI, create `C:\actions-runner` and open an elevated PowerShell window.
4. Download and extract the runner archive using the exact commands shown by GitHub. Runner versions and download hashes change; use GitHub's current generated commands rather than pinning an old archive URL.
5. In `C:\actions-runner`, configure it with the short-lived token shown by GitHub:

```powershell
.\config.cmd --url https://github.com/tirthsaraiya29/Tether --token <ONE_HOUR_REGISTRATION_TOKEN> --name msi-windows-runner --labels msi,ci,codeql --work _work
```

6. When prompted, install the runner as a Windows service. Use the dedicated runner service identity offered by the configuration process; do not run build jobs as your everyday administrator account.
7. Start the service if it is not already running. Confirm it appears as **Idle** under **Tether → Actions → Runners**.
8. Remove the registration token from terminal history or notes. It is short-lived, but should still be treated as a credential.

If you configured the runner with `--unattended`, install and start the service from an elevated PowerShell window:

```powershell
.\svc.cmd install
.\svc.cmd start
.\svc.cmd status
```

Do not run `run.cmd` interactively at the same time as the Windows service.

## How workflow routing works

Each applicable workflow has a small GitHub-hosted Ubuntu routing job. It calls the repository runners API using the `RUNNER_STATUS_TOKEN` secret with read-only repository Administration permission, and selects the MSI only when all of these are true:

- The registered runner name is exactly `msi-windows-runner`.
- Its status is `online`.
- It is not busy.
- It has the `msi`, `windows`, and `x64` labels.
- The event is not a fork pull request or a reusable release-workflow call.

If any check fails, the workflow uses its original GitHub-hosted runner. If `RUNNER_STATUS_TOKEN` is not configured or its API request fails, the router also defaults to the hosted runner. The check is a point-in-time availability decision; if the MSI disconnects after routing, GitHub may re-queue the job and the workflow can fail. It does not silently migrate an already-assigned job to another OS.

### Workload placement

| Workload | MSI when available | Fallback / unchanged runner |
|---|---|---|
| Windows service, desktop, Credential Provider and native tests | MSI Windows x64 | `windows-2025` |
| CodeQL C/C++ | MSI Windows x64 | `ubuntu-latest` |
| CodeQL C# | MSI Windows x64 | `ubuntu-latest` |
| CodeQL Kotlin/Java | Not routed to MSI | `ubuntu-latest` |
| Linux daemon and ARM64 Linux | Not routed to MSI | Existing Ubuntu runners |
| Android build and tests | Not routed to MSI | Existing Ubuntu runner |
| Versioned release/signing workflow | Not routed to MSI | Existing hosted Windows/Linux runners |

Kotlin/Java CodeQL remains on Linux because that job uses the existing Linux/Gradle build path. This avoids adding Android SDK and Gradle setup overhead to the MSI's 8 GB RAM environment.

## Security requirements

GitHub recommends self-hosted runners primarily for private repositories because public-repository fork workflows can execute hostile code on a persistent machine. These workflows explicitly keep fork pull requests on GitHub-hosted runners. Since Tether is public, allow MSI execution only for pushes and same-repository pull requests from people who already have trusted write access; do not grant repository write access casually.

- Keep the runner registered at the **repository** level for Tether only.
- Never use it for fork pull requests or workflows that execute untrusted code.
- Do not enable `pull_request_target` jobs that check out or execute pull-request head code on this runner.
- Do not store production credentials, signing keys, personal browser profiles, SSH keys, or unrelated secrets on the MSI.
- Do not run the runner service as an administrator or as your everyday Windows account.
- Keep Windows, Visual Studio Build Tools, the .NET SDK, and the runner patched.
- Keep concurrency at one job. Do not add parallel runner processes on this 8 GB machine.
- Restrict local logon and remote access to the runner account; use full-disk encryption and a screen lock.
- Review workflow changes before merging. A workflow running on a self-hosted runner can execute repository-controlled scripts on that machine.
- If compromise is suspected, stop the service, remove the runner from GitHub, rotate credentials that may have been exposed, and rebuild the runner environment.

## Troubleshooting

Check service state:

```powershell
Get-Service | Where-Object { $_.Name -like 'actions.runner*' }
```

Check the runner in GitHub under **Actions → Runners**. If it is offline, confirm Windows is awake, the service is running, and outbound HTTPS (TCP 443) is allowed. Do not expose inbound ports or configure router port forwarding for the runner.

If the MSI is online but jobs still use hosted runners, verify the exact runner name and labels, and inspect the `Select trusted Windows runner` job logs. The router intentionally falls back when the runner is busy.

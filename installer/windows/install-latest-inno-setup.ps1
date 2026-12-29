$ErrorActionPreference = "Stop"

$releaseApi = "https://api.github.com/repos/jrsoftware/issrc/releases/latest"
$release = Invoke-RestMethod -Uri $releaseApi -Headers @{
  Accept = "application/vnd.github+json"
  "X-GitHub-Api-Version" = "2022-11-28"
  "User-Agent" = "Tether-Versioned-Release"
}

if ($release.draft -or $release.prerelease) {
  throw "GitHub returned a draft or prerelease instead of the latest stable Inno Setup release."
}
if ($release.tag_name -notmatch '^is-(?<version>[0-9]+_[0-9]+_[0-9]+)$') {
  throw "Unexpected official Inno Setup release tag: '$($release.tag_name)'."
}

$innoVersion = $Matches.version.Replace("_", ".")
$assetName = "innosetup-$innoVersion-x64.exe"
$asset = @($release.assets | Where-Object { $_.name -ceq $assetName })
if ($asset.Count -ne 1) {
  throw "Expected exactly one x64 installer asset '$assetName' in release '$($release.tag_name)'; found $($asset.Count)."
}
if ($asset[0].state -ne "uploaded" -or $asset[0].size -lt 1MB -or
    $asset[0].digest -notmatch '^sha256:[0-9a-fA-F]{64}$' -or
    [string]::IsNullOrWhiteSpace($asset[0].browser_download_url)) {
  throw "The official Inno Setup x64 asset is incomplete or has no verifiable SHA-256 digest."
}

Write-Host "Selected latest stable official Inno Setup release: $innoVersion ($($release.html_url))"
$installer = Join-Path $env:RUNNER_TEMP $assetName
Invoke-WebRequest -Uri $asset[0].browser_download_url -OutFile $installer
if (!(Test-Path $installer) -or (Get-Item $installer).Length -ne [long]$asset[0].size) {
  throw "Official Inno Setup $innoVersion installer download is missing or has an unexpected size."
}

$expectedSha256 = $asset[0].digest.Substring("sha256:".Length).ToLowerInvariant()
$actualSha256 = (Get-FileHash -Path $installer -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actualSha256 -ne $expectedSha256) {
  throw "Inno Setup installer SHA-256 mismatch. Expected $expectedSha256, received $actualSha256."
}

$signature = Get-AuthenticodeSignature -FilePath $installer
if ($signature.Status -ne "Valid" -or $signature.SignerCertificate.Subject -notmatch "CN=Pyrsys B\.V\.") {
  throw "Inno Setup installer Authenticode verification failed or publisher was unexpected: $($signature.Status); $($signature.SignerCertificate.Subject)"
}

$install = Start-Process -FilePath $installer -ArgumentList @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-") -Wait -PassThru
if ($install.ExitCode -ne 0) { throw "Inno Setup $innoVersion installation failed with exit code $($install.ExitCode)." }

$iscc = @(
  "$env:ProgramFiles\Inno Setup 7\ISCC.exe",
  "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($iscc)) { throw "Inno Setup 7 ISCC.exe was not found after installing $innoVersion." }

# Some official builds report 0.0.0.0 in PE metadata. Verify the installed
# product version through its uninstall registration instead.
$uninstallRoots = @(
  "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*",
  "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*"
)
$installedEntries = foreach ($root in $uninstallRoots) {
  Get-ItemProperty -Path $root -ErrorAction SilentlyContinue |
    Where-Object { $_.DisplayName -like "Inno Setup 7*" }
}
$installedVersion = @($installedEntries | Where-Object { $_.DisplayVersion -eq $innoVersion })
if ($installedVersion.Count -lt 1) {
  $reported = @($installedEntries | ForEach-Object { "$($_.DisplayName) $($_.DisplayVersion)" }) -join "; "
  throw "Installed Inno Setup version does not match latest release $innoVersion. Registry reports: $reported"
}

# Verify the compiler executable is present. Do not invoke ISCC with /?:
# Inno Setup reports usage on stderr and PowerShell treats native stderr as a
# terminating error under ErrorActionPreference=Stop, even when ISCC is healthy.
if (!(Test-Path -LiteralPath $iscc -PathType Leaf)) {
  throw "The installed Inno Setup compiler executable is missing: $iscc"
}
$fileVersion = (Get-Item -LiteralPath $iscc).VersionInfo.ProductVersion
if ($fileVersion -and $fileVersion -ne "0.0.0.0" -and
    $fileVersion -notmatch "^$([regex]::Escape($innoVersion))(?:\.|$)") {
  throw "ISCC.exe file metadata reports unexpected version '$fileVersion' (expected $innoVersion)."
}

Write-Host "Verified Inno Setup compiler: $iscc"
Write-Host "Verified release version: $innoVersion"
Write-Host "Verified installer SHA-256: $actualSha256"
Add-Content -Path $env:GITHUB_ENV -Value "TETHER_ISCC=$iscc" -Encoding utf8

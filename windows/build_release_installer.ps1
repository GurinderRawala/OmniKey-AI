# Production packaging is fail-closed: no unsigned-release switch is provided.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$CertificateThumbprint,
    [Parameter(Mandatory)][string]$VelopackExecutable,
    [string]$PreviousReleaseDirectory,
    [string]$ReleaseNotesPath
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$version = ([xml](Get-Content "$PSScriptRoot/OmniKey.Windows.csproj" -Raw)).Project.PropertyGroup.Version
if ($CertificateThumbprint -notmatch '\A[0-9a-fA-F]{40}\z') { throw 'A SHA-1 certificate thumbprint is required to select the signing identity.' }
$certificate = Get-Item "Cert:/CurrentUser/My/$CertificateThumbprint" -ErrorAction SilentlyContinue
if (-not $certificate -or -not $certificate.HasPrivateKey -or $certificate.NotAfter -le (Get-Date) -or $certificate.NotBefore -gt (Get-Date)) {
    throw 'No valid Windows code-signing identity with a private key is available. No installer was produced.'
}
if (-not ($certificate.EnhancedKeyUsageList.ObjectId.Value -contains '1.3.6.1.5.5.7.3.3')) { throw 'The selected identity does not permit code signing.' }
if (-not (Test-Path -LiteralPath $VelopackExecutable -PathType Leaf)) { throw 'Install vpk 1.2.161 and pass its executable path.' }
$toolVersion = (& $VelopackExecutable --version | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $toolVersion -notmatch '\b1\.2\.161\b') { throw 'The packaging CLI must match Velopack 1.2.161.' }
if (-not (Get-Command signtool.exe -ErrorAction SilentlyContinue)) { throw 'Install the Windows SDK signing tools and put signtool.exe on PATH.' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path $output) {
    if (@(Get-ChildItem $output -Force).Count -gt 0) { throw 'Use an empty output directory. Existing artifacts are never deleted.' }
} else { New-Item -ItemType Directory $output | Out-Null }
$publish = Join-Path $output 'publish'
$releases = Join-Path $output 'releases'
New-Item -ItemType Directory $releases | Out-Null
# Preserve prior packages so Velopack can generate deltas against the previous full release.
if ($PreviousReleaseDirectory) {
    $previous = Get-Item -LiteralPath $PreviousReleaseDirectory
    foreach ($file in Get-ChildItem $previous.FullName -File) {
        if ($file.Name -match '\.(nupkg|json)$') { Copy-Item -LiteralPath $file.FullName -Destination $releases }
    }
}
$publishArgs = @('publish', "$PSScriptRoot/OmniKey.Windows.csproj", '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:PublishSingleFile=false', '-o', $publish)
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }
$signing = "/sha1 $CertificateThumbprint /s My /fd SHA256 /tr https://timestamp.digicert.com /td SHA256"
$packArgs = @('pack', '--packId', 'OmniKeyAI', '--packVersion', $version, '--packDir', $publish, '--mainExe', 'OmniKey.Windows.exe', '--packTitle', 'OmniKey AI', '--packAuthors', 'OmniKey AI', '--runtime', 'win-x64', '--channel', 'win', '--outputDir', $releases, '--icon', "$PSScriptRoot/app.ico", '--shortcuts', 'StartMenuRoot', '--signParams', $signing)
if ($ReleaseNotesPath) { $packArgs += @('--releaseNotes', (Resolve-Path -LiteralPath $ReleaseNotesPath).Path) }
& $VelopackExecutable @packArgs
if ($LASTEXITCODE -ne 0) { throw "Velopack packaging failed ($LASTEXITCODE). Do not publish partial output." }
. "$PSScriptRoot/verify_release_artifacts.ps1"
Test-OmniKeyReleaseArtifacts -ReleaseDirectory $releases -Version $version -CertificateThumbprint $CertificateThumbprint
Write-Output "Signed Windows $version artifacts staged at $releases. NOT PUBLISHED."
Write-Output 'Run controlled fresh-install and two-version upgrade/relaunch tests before publishing this directory atomically.'

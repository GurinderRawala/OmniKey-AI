# Production packaging is fail-closed: no unsigned-release switch is provided.
[CmdletBinding(DefaultParameterSetName = 'CertificateStore')]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory, ParameterSetName = 'CertificateStore')][string]$CertificateThumbprint,
    [Parameter(Mandatory, ParameterSetName = 'Azure')][string]$AzureSigningMetadataPath,
    [Parameter(Mandatory, ParameterSetName = 'Azure')][string]$ExpectedSignerSubject,
    [Parameter(Mandatory)][string]$VelopackExecutable,
    [string]$PreviousReleaseDirectory,
    [string]$ReleaseNotesPath
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$version = ([xml](Get-Content "$PSScriptRoot/OmniKey.Windows.csproj" -Raw)).Project.PropertyGroup.Version
$verification = @{}
if ($PSCmdlet.ParameterSetName -eq 'Azure') {
    $metadataPath = (Resolve-Path -LiteralPath $AzureSigningMetadataPath).Path
    $json = Get-Content -LiteralPath $metadataPath -Raw
    if ([string]::IsNullOrWhiteSpace($json) -or -not $json.TrimStart().StartsWith('{')) { throw 'Azure signing metadata must be a JSON object.' }
    $metadata = $json | ConvertFrom-Json
    if ($metadata -isnot [pscustomobject]) { throw 'Azure signing metadata must be a JSON object.' }
    foreach ($field in @('Endpoint','CodeSigningAccountName','CertificateProfileName')) {
        if (-not $metadata.PSObject.Properties[$field] -or $metadata.$field -isnot [string] -or [string]::IsNullOrWhiteSpace($metadata.$field)) {
            throw "Azure signing metadata requires a nonempty string: $field."
        }
    }
    $endpoint = $null
    if (-not [Uri]::TryCreate([string]$metadata.Endpoint, [UriKind]::Absolute, [ref]$endpoint) -or
        $endpoint.Scheme -ne 'https' -or $endpoint.DnsSafeHost -notmatch '\A[a-z0-9]+\.codesigning\.azure\.net\z' -or
        $endpoint.Port -ne 443 -or $endpoint.UserInfo -or $endpoint.Query -or $endpoint.Fragment -or $endpoint.AbsolutePath -ne '/') {
        throw 'Azure signing requires an official HTTPS Artifact Signing endpoint.'
    }
    if ([string]$metadata.CodeSigningAccountName -notmatch '\A[a-zA-Z][a-zA-Z0-9-]{2,23}\z' -or
        [string]$metadata.CertificateProfileName -notmatch '\A[a-zA-Z][a-zA-Z0-9-]{4,99}\z') {
        throw 'Azure signing account/profile metadata is invalid.'
    }
    if ([string]::IsNullOrWhiteSpace($ExpectedSignerSubject) -or $ExpectedSignerSubject -notmatch '\ACN=') {
        throw 'Supply the exact verified certificate subject from the Azure Public Trust profile.'
    }
    $signArgs = @('--azureTrustedSignFile', $metadataPath)
    $verification.ExpectedSignerSubject = $ExpectedSignerSubject
} else {
    if ($CertificateThumbprint -notmatch '\A[0-9a-fA-F]{40}\z') { throw 'A SHA-1 certificate thumbprint is required to select the signing identity.' }
    $certificate = Get-Item "Cert:/CurrentUser/My/$CertificateThumbprint" -ErrorAction SilentlyContinue
    if (-not $certificate -or -not $certificate.HasPrivateKey -or $certificate.NotAfter -le (Get-Date) -or $certificate.NotBefore -gt (Get-Date)) {
        throw 'No valid Windows code-signing identity with a private key is available. No installer was produced.'
    }
    if (-not ($certificate.EnhancedKeyUsageList.ObjectId -contains '1.3.6.1.5.5.7.3.3')) { throw 'The selected identity does not permit code signing.' }
    if (-not (Get-Command signtool.exe -ErrorAction SilentlyContinue)) { throw 'Install the Windows SDK signing tools and put signtool.exe on PATH.' }
    $signArgs = @('--signParams', "/sha1 $CertificateThumbprint /s My /fd SHA256 /tr https://timestamp.digicert.com /td SHA256")
    $verification.CertificateThumbprint = $CertificateThumbprint
}
if (-not (Test-Path -LiteralPath $VelopackExecutable -PathType Leaf)) { throw 'Install vpk 1.2.161 and pass its executable path.' }
$toolVersion = (& $VelopackExecutable --help | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $toolVersion -notmatch 'Velopack CLI 1\.2\.161(?:,|\s)') { throw 'The packaging CLI must match Velopack 1.2.161.' }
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
$packArgs = @('pack', '--packId', 'OmniKeyDesktop', '--packVersion', $version, '--packDir', $publish, '--mainExe', 'OmniKey.Windows.exe', '--packTitle', 'OmniKey AI', '--packAuthors', 'OmniKey AI', '--runtime', 'win-x64', '--channel', 'win', '--outputDir', $releases, '--icon', "$PSScriptRoot/app.ico", '--shortcuts', 'StartMenuRoot', '--instLocation', 'PerUser') + $signArgs
if ($ReleaseNotesPath) { $packArgs += @('--releaseNotes', (Resolve-Path -LiteralPath $ReleaseNotesPath).Path) }
& $VelopackExecutable @packArgs
if ($LASTEXITCODE -ne 0) { throw "Velopack packaging failed ($LASTEXITCODE). Do not publish partial output." }
. "$PSScriptRoot/verify_release_artifacts.ps1"
Test-OmniKeyReleaseArtifacts -ReleaseDirectory $releases -Version $version @verification
Write-Output "Signed Windows $version artifacts staged at $releases. NOT PUBLISHED."
Write-Output 'Run controlled fresh-install and two-version upgrade/relaunch tests before publishing this directory atomically.'

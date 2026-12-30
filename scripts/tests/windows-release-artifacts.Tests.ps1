# No signing identity or production packages required: exercise the verifier with
# synthetic archives and a mocked Authenticode reader. This does NOT prove real signing.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot/../../windows/verify_release_artifacts.ps1"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Join-Path ([IO.Path]::GetTempPath()) ('omnikey-release-verifier-' + [guid]::NewGuid().ToString('N'))
$thumbprint = 'A' * 40
$script:seen = [Collections.Generic.List[string]]::new()
$script:signatureMode = 'valid'
function Get-AuthenticodeSignature {
    param([string]$LiteralPath)
    $script:seen.Add($LiteralPath)
    if ([IO.Path]::GetFileName($LiteralPath) -eq 'OmniKey.Windows.exe') {
        if ([IO.File]::ReadAllText($LiteralPath) -ne 'signed package payload') { throw 'Verifier read publish input instead of full-package payload.' }
    }
    [pscustomobject]@{
        Status = $(if ($script:signatureMode -eq 'invalid' -and [IO.Path]::GetFileName($LiteralPath) -eq 'OmniKey.Windows.exe') { 'NotSigned' } else { 'Valid' })
        SignerCertificate = [pscustomobject]@{ Thumbprint = $(if ($script:signatureMode -eq 'wrong-signer' -and [IO.Path]::GetFileName($LiteralPath) -eq 'OmniKey.Windows.exe') { 'B' * 40 } else { $thumbprint }) }
    }
}
function Expect-Failure([scriptblock]$Action, [string]$Expected) {
    try { & $Action } catch { if ($_.Exception.Message -like "*$Expected*") { return }; throw }
    throw "Expected failure containing '$Expected'."
}
try {
    New-Item -ItemType Directory -Path $root,"$root/releases","$root/publish" | Out-Null
    [IO.File]::WriteAllText("$root/publish/OmniKey.Windows.exe", 'unsigned publish input')
    [IO.File]::WriteAllText("$root/releases/OmniKeyAI-win-Setup.exe", 'synthetic setup')
    $package = "$root/releases/OmniKeyAI-1.22.8-full.nupkg"
    $zip = [IO.Compression.ZipFile]::Open($package, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $entry = $zip.CreateEntry('lib/app/OmniKey.Windows.exe')
        $writer = [IO.StreamWriter]::new($entry.Open())
        try { $writer.Write('signed package payload') } finally { $writer.Dispose() }
    } finally { $zip.Dispose() }
    @{Assets=@(@{Version='1.22.8';Type='Full';FileName=[IO.Path]::GetFileName($package)})} | ConvertTo-Json -Depth 4 | Set-Content "$root/releases/releases.win.json"
    Test-OmniKeyReleaseArtifacts "$root/releases" '1.22.8' $thumbprint
    if ($script:seen.Count -ne 2 -or $script:seen[1] -notlike '*\.verify-*\OmniKey.Windows.exe') { throw 'Both setup and package executable must be verified.' }
    if (@(Get-ChildItem "$root/releases" -Directory -Filter '.verify-*').Count) { throw 'Temporary payload was not cleaned after success.' }
    Write-Output 'PASS: setup and extracted full-package executable checked; unsigned publish input untouched; successful cleanup.'
    $script:signatureMode='invalid'
    Expect-Failure { Test-OmniKeyReleaseArtifacts "$root/releases" '1.22.8' $thumbprint } 'Signature verification failed'
    $script:signatureMode='wrong-signer'
    Expect-Failure { Test-OmniKeyReleaseArtifacts "$root/releases" '1.22.8' $thumbprint } 'Signature verification failed'
    if (@(Get-ChildItem "$root/releases" -Directory -Filter '.verify-*').Count) { throw 'Temporary payload was not cleaned after failure.' }
    Write-Output 'PASS: unsigned and wrong-publisher artifacts rejected; failure cleanup.'
    $script:signatureMode='valid'
    Expect-Failure { Test-OmniKeyReleaseArtifacts "$root/releases" '1.22.9' $thumbprint } 'exactly one full package'
    $manifest = Get-Content "$root/releases/releases.win.json" -Raw | ConvertFrom-Json
    $manifest.Assets[0].FileName = '../outside.nupkg'; $manifest|ConvertTo-Json -Depth 4|Set-Content "$root/releases/releases.win.json"
    Expect-Failure { Test-OmniKeyReleaseArtifacts "$root/releases" '1.22.8' $thumbprint } 'Invalid full-package filename'
    $manifest.Assets[0].FileName = 'missing.nupkg'; $manifest|ConvertTo-Json -Depth 4|Set-Content "$root/releases/releases.win.json"
    Expect-Failure { Test-OmniKeyReleaseArtifacts "$root/releases" '1.22.8' $thumbprint } 'full package is missing'
    Write-Output 'PASS: wrong version, traversal filename and missing package fail closed.'
} finally { if (Test-Path $root) { Remove-Item -LiteralPath $root -Recurse -Force } }

# Synthetic archives + mocked Authenticode: functional regression, not proof of real signing.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot/../../windows/verify_release_artifacts.ps1"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Join-Path ([IO.Path]::GetTempPath()) ('omnikey-release-tests-' + [guid]::NewGuid().ToString('N'))
$testVersion = ([xml](Get-Content "$PSScriptRoot/../../windows/OmniKey.Windows.csproj" -Raw)).Project.PropertyGroup.Version
$otherVersion = '0.0.0'
$thumbprint = 'A' * 40
$subject = 'CN=Test Publisher, O=Test Publisher, C=CA'
$global:omniArtifactTest_seen = [Collections.Generic.List[string]]::new()
$global:omniArtifactTest_signatureMode = 'valid'
$global:omniArtifactTest_invalidFile = 'OmniKey.Windows.exe'
function Get-AuthenticodeSignature {
    param([string]$LiteralPath)
    $global:omniArtifactTest_seen.Add($LiteralPath)
    if ([IO.Path]::GetFileName($LiteralPath) -eq 'OmniKey.Windows.exe' -and
        [IO.File]::ReadAllText($LiteralPath) -ne 'signed package payload') { throw 'Verifier read publish input instead of packaged payload.' }
    [pscustomobject]@{
        Status = $(if ($global:omniArtifactTest_signatureMode -eq 'invalid' -and [IO.Path]::GetFileName($LiteralPath) -eq $global:omniArtifactTest_invalidFile) { 'NotSigned' } else { 'Valid' })
        TimeStamperCertificate = $(if ($global:omniArtifactTest_signatureMode -eq 'no-timestamp') { $null } else { [pscustomobject]@{ Subject='Timestamp' } })
        SignerCertificate = [pscustomobject]@{
            Subject = $(switch ($global:omniArtifactTest_signatureMode) { 'wrong-subject' {'CN=Other'} 'subject-prefix' {$subject+', OU=Extra'} 'subject-case' {$subject.ToLowerInvariant()} default {$subject} })
            EnhancedKeyUsageList = @([pscustomobject]@{ObjectId=$(if ($global:omniArtifactTest_signatureMode -eq 'wrong-eku') {'1.2.3'} else {'1.3.6.1.5.5.7.3.3'})})
            Thumbprint = $(if ($global:omniArtifactTest_signatureMode -eq 'wrong-signer') {'B'*40} else {$thumbprint})
        }
    }
}
function Expect-Failure([scriptblock]$Action, [string]$Expected) {
    try { & $Action } catch { if ($_.Exception.Message -like "*$Expected*") { return }; throw }
    throw "Expected failure containing '$Expected'."
}
function Write-Archive([string]$Path, [string[]]$Entries, [string]$Identity) {
    $zip=[IO.Compression.ZipFile]::Open($Path,[IO.Compression.ZipArchiveMode]::Create)
    try { foreach($name in $Entries) {
        $writer=[IO.StreamWriter]::new($zip.CreateEntry($name).Open())
        try { if($name -eq $Identity){$writer.Write("<package><metadata><id>OmniKeyDesktop</id><version>$testVersion</version><channel>win</channel><mainExe>OmniKey.Windows.exe</mainExe></metadata></package>")}else{$writer.Write('signed package payload')} }finally{$writer.Dispose()}
    }}finally{$zip.Dispose()}
}
try {
    New-Item -ItemType Directory $root,"$root/releases","$root/publish"|Out-Null
    [IO.File]::WriteAllText("$root/publish/OmniKey.Windows.exe",'unsigned publish input')
    [IO.File]::WriteAllText("$root/releases/OmniKeyDesktop-win-Setup.exe",'synthetic setup')
    $package="$root/releases/OmniKeyDesktop-$testVersion-full.nupkg"
    Write-Archive $package @('OmniKeyDesktop.nuspec','lib/app/OmniKey.Windows.exe','lib/app/OmniKey.Windows.dll','lib/app/OmniKey AI_ExecutionStub.exe','lib/app/Squirrel.exe') 'OmniKeyDesktop.nuspec'
    Write-Archive "$root/releases/OmniKeyDesktop-win-Portable.zip" @('current/sq.version','current/OmniKey.Windows.exe','current/OmniKey.Windows.dll','OmniKey AI.exe','Update.exe') 'current/sq.version'
    $manifest=@{Assets=@(@{PackageId='OmniKeyDesktop';Version=$testVersion;Type='Full';FileName=[IO.Path]::GetFileName($package);Size=(Get-Item $package).Length;SHA256=(Get-FileHash $package -Algorithm SHA256).Hash;SHA1=(Get-FileHash $package -Algorithm SHA1).Hash})}
    function Save-Manifest { $manifest|ConvertTo-Json -Depth 5|Set-Content "$root/releases/releases.win.json" }
    Save-Manifest
    Test-OmniKeyReleaseArtifacts "$root/releases" $testVersion $thumbprint
    if($global:omniArtifactTest_seen.Count -ne 9){throw 'Setup, six executables and both managed-app DLLs must be checked.'}
    if(@($global:omniArtifactTest_seen|Where-Object {$_ -like '*\publish\*'}).Count){throw 'Unsigned publish input was verified.'}
    Write-Output 'PASS: setup, packaged executables and portable updater/launcher/app verified.'
    foreach($mode in @('wrong-signer','no-timestamp','wrong-eku','invalid')){
        $global:omniArtifactTest_signatureMode=$mode
        Expect-Failure {Test-OmniKeyReleaseArtifacts "$root/releases" $testVersion $thumbprint} 'Signature verification failed'
    }
    $global:omniArtifactTest_signatureMode='valid'
    Test-OmniKeyReleaseArtifacts -ReleaseDirectory "$root/releases" -Version $testVersion -ExpectedSignerSubject $subject
    foreach($mode in @('wrong-subject','subject-prefix','subject-case','no-timestamp','wrong-eku')){
        $global:omniArtifactTest_signatureMode=$mode
        Expect-Failure {Test-OmniKeyReleaseArtifacts -ReleaseDirectory "$root/releases" -Version $testVersion -ExpectedSignerSubject $subject} 'Signature verification failed'
    }
    $global:omniArtifactTest_signatureMode='invalid'
    foreach($file in @('OmniKey.Windows.dll','Update.exe','OmniKey AI.exe','Squirrel.exe','OmniKey AI_ExecutionStub.exe')){
        $global:omniArtifactTest_invalidFile=$file
        Expect-Failure {Test-OmniKeyReleaseArtifacts -ReleaseDirectory "$root/releases" -Version $testVersion -ExpectedSignerSubject $subject} 'Signature verification failed'
    }
    $global:omniArtifactTest_signatureMode='valid'
    Write-Output 'PASS: certificate-store/Azure publisher, timestamp, EKU, portable updater and stub failures rejected.'
    foreach($field in @('SHA256','SHA1','Size')){
        $old=$manifest.Assets[0][$field];$manifest.Assets[0][$field]='1';Save-Manifest
        Expect-Failure {Test-OmniKeyReleaseArtifacts "$root/releases" $testVersion $thumbprint} 'hash/size'
        $manifest.Assets[0][$field]=$old
    }
    Save-Manifest
    Expect-Failure {Test-OmniKeyReleaseArtifacts "$root/releases" $otherVersion $thumbprint} 'exactly one full package'
    foreach($name in @('../outside.nupkg','missing.nupkg')){
        $manifest.Assets[0].FileName=$name;Save-Manifest
        Expect-Failure {Test-OmniKeyReleaseArtifacts "$root/releases" $testVersion $thumbprint} 'Invalid full-package filename'
    }
    $manifest.Assets[0].FileName=[IO.Path]::GetFileName($package);Save-Manifest
    Rename-Item $package ($package+'.missing')
    Expect-Failure {Test-OmniKeyReleaseArtifacts "$root/releases" $testVersion $thumbprint} 'full package is missing'
    Rename-Item ($package+'.missing') $package
    Write-Output 'PASS: stale hash/size, wrong version, traversal, wrong filename and missing package fail closed.'
    $deltaName="OmniKeyDesktop-$testVersion-delta.nupkg"
    Copy-Item $package "$root/releases/$deltaName"
    $delta=$manifest.Assets[0].Clone();$delta.Type='Delta';$delta.FileName=$deltaName
    $manifest.Assets+=@($delta);Save-Manifest
    Test-OmniKeyReleaseArtifacts "$root/releases" $testVersion $thumbprint
    $delta.SHA256='0'*64;Save-Manifest
    Expect-Failure {Test-OmniKeyReleaseArtifacts "$root/releases" $testVersion $thumbprint} 'hash/size'
    $delta.SHA256=$manifest.Assets[0].SHA256;Save-Manifest
    Remove-Item "$root/releases/$deltaName"
    Expect-Failure {Test-OmniKeyReleaseArtifacts "$root/releases" $testVersion $thumbprint} 'feed package is missing'
    $manifest.Assets=@($manifest.Assets[0]);Save-Manifest
    Copy-Item $package "$root/releases/unlisted.nupkg"
    Expect-Failure {Test-OmniKeyReleaseArtifacts "$root/releases" $testVersion $thumbprint} 'unlisted update package'
    Remove-Item "$root/releases/unlisted.nupkg"
    Write-Output 'PASS: all feed assets checked, stale/missing delta and unlisted packages refused.'
    . "$PSScriptRoot/windows-release-builder.Tests.ps1"
} finally {if(Test-Path $root){Remove-Item -LiteralPath $root -Recurse -Force}}

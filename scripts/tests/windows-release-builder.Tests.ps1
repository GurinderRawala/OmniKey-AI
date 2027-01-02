if (-not (Get-Variable root -ErrorAction SilentlyContinue) -or [string]::IsNullOrWhiteSpace($root) -or -not (Test-Path "$root/releases")) { throw 'Run via windows-release-artifacts.Tests.ps1; no fixtures exist.' }
# Run inside the artifact regression harness: reuse its synthetic signed-archive fixtures.
$builder = "$PSScriptRoot/../../windows/build_release_installer.ps1"
$template = "$root/releases"
$global:omniTestBuildCalls = [Collections.Generic.List[object]]::new()
function dotnet { $global:omniTestBuildCalls.Add(@($args)); $global:LASTEXITCODE=0 }
function Invoke-TestVpk {
    $global:omniTestBuildCalls.Add(@($args))
    if ($args[0] -eq '--help') { 'Velopack CLI 1.2.161, for distributing applications.' }
    elseif ($args[0] -eq 'pack') {
        $out=$args[[Array]::IndexOf($args,'--outputDir')+1]
        Copy-Item "$template/*" $out
    } else { throw 'Unexpected fake vpk arguments.' }
    $global:LASTEXITCODE=0
}
$fakeVpk="$root/vpk.ps1"
'Invoke-TestVpk @args'|Set-Content $fakeVpk
$metadataPath="$root/metadata.json"
$valid=@{Endpoint='https://eus.codesigning.azure.net/';CodeSigningAccountName='omnikeysigning';CertificateProfileName='omnikey-public'}
$valid|ConvertTo-Json|Set-Content $metadataPath
& $builder -OutputDirectory "$root/build-positive" -VelopackExecutable $fakeVpk -AzureSigningMetadataPath $metadataPath -ExpectedSignerSubject $subject
$pack=@($global:omniTestBuildCalls|Where-Object {$_[0] -eq 'pack'})[0]
if($pack -notcontains '--azureTrustedSignFile' -or $pack -contains '--signParams' -or
    $pack[[Array]::IndexOf($pack,'--instLocation')+1] -ne 'PerUser'){throw 'Azure/per-user packaging arguments missing or mixed.'}
if([IO.Path]::GetFullPath($pack[[Array]::IndexOf($pack,'--azureTrustedSignFile')+1]) -ne [IO.Path]::GetFullPath($metadataPath)){throw 'Wrong Azure metadata forwarded.'}
Write-Output 'PASS: builder forwards Azure metadata, selects PerUser, verifies artifacts, preserves certificate-store exclusivity.'
$before=$global:omniTestBuildCalls.Count
$cases=@(('['+($valid|ConvertTo-Json -Compress)+']'),'','   ','null','[]','{}','{"Endpoint":1}',
    '{"Endpoint":"http://eus.codesigning.azure.net/","CodeSigningAccountName":"omnikeysigning","CertificateProfileName":"omnikey-public"}',
    '{"Endpoint":"https://eus.codesigning.azure.net.evil.test/","CodeSigningAccountName":"omnikeysigning","CertificateProfileName":"omnikey-public"}')
foreach($endpoint in @('https://eus.codesigning.azure.net:8443/','https://user@eus.codesigning.azure.net/','https://eus.codesigning.azure.net/?x=1','https://eus.codesigning.azure.net/path')){
    $case=$valid.Clone();$case.Endpoint=$endpoint;$cases+=($case|ConvertTo-Json -Compress)
}
foreach($field in @('CodeSigningAccountName','CertificateProfileName')){$case=$valid.Clone();$case[$field]='../bad';$cases+=($case|ConvertTo-Json -Compress)}
foreach($case in $cases){
    Set-Content $metadataPath $case
    $failed=$false
    try { & $builder -OutputDirectory "$root/invalid-output" -VelopackExecutable $fakeVpk -AzureSigningMetadataPath $metadataPath -ExpectedSignerSubject $subject }catch{$failed=$true}
    if(-not $failed -or (Test-Path "$root/invalid-output")){throw 'Bad Azure metadata was accepted or caused output writes.'}
}
if($global:omniTestBuildCalls.Count -ne $before){throw 'Invalid metadata invoked build tooling.'}
$valid|ConvertTo-Json|Set-Content $metadataPath
Expect-Failure {& $builder -OutputDirectory "$root/invalid-output" -VelopackExecutable $fakeVpk -AzureSigningMetadataPath $metadataPath -ExpectedSignerSubject 'not-a-subject'} 'exact verified certificate subject'
Expect-Failure {& $builder -OutputDirectory "$root/invalid-output" -VelopackExecutable $fakeVpk -AzureSigningMetadataPath $metadataPath -ExpectedSignerSubject $subject -CertificateThumbprint $thumbprint} 'Parameter set cannot be resolved'
'if($args[0] -eq "--help"){"Velopack CLI 1.2.161-preview"};$global:LASTEXITCODE=0'|Set-Content $fakeVpk
Expect-Failure {& $builder -OutputDirectory "$root/invalid-output" -VelopackExecutable $fakeVpk -AzureSigningMetadataPath $metadataPath -ExpectedSignerSubject $subject} 'packaging CLI must match'
if(Test-Path "$root/invalid-output"){throw 'Bad tool version caused output writes.'}
Write-Output 'PASS: missing/malformed metadata, non-HTTPS/lookalike/credentialed endpoints, invalid names, mixed parameter sets and mismatched CLI fail before build.'

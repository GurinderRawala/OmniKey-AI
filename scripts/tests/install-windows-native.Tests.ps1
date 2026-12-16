# Dependency-free native contracts, including Windows PowerShell 5.1.
param([string]$InstallerPath = (Join-Path (Split-Path $PSScriptRoot -Parent) 'install.ps1'))
$ErrorActionPreference = 'Stop'
$installer = $InstallerPath
$tokens = $null; $errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($installer, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw ($errors | Out-String) }
# Load function definitions ONLY: never execute the installer's top-level operations.
$definitions = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true)
foreach ($definition in $definitions) { . ([scriptblock]::Create($definition.Extent.Text)) }
function Assert($condition, $message) { if (-not $condition) { throw $message } }
function Assert-Throws([scriptblock]$action) {
    $caught = $false
    try { & $action } catch { $caught = $true }
    Assert $caught 'Expected a terminating error.'
}
$root = Join-Path ([IO.Path]::GetTempPath()) ('omnikey-native-contract-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$ConfigPath = Join-Path $root 'config.json'; $DefaultPort = 7071
try {
    Assert ((Get-ConfiguredPort) -eq 7071) 'Missing config must use default port.'
    [IO.File]::WriteAllText($ConfigPath, '{"OMNIKEY_PORT":"8123","CUSTOM":"keep"}')
    $before = [IO.File]::ReadAllBytes($ConfigPath)
    Assert ((Get-ConfiguredPort) -eq 8123) 'Configured port was not retained.'
    Assert ([Convert]::ToBase64String($before) -eq [Convert]::ToBase64String([IO.File]::ReadAllBytes($ConfigPath))) 'Config changed.'
    foreach ($invalid in @('{/*comment*/"OMNIKEY_PORT":8123}', '{"OMNIKEY_PORT":8123,}', "{`n// comment`n`"OMNIKEY_PORT`":8123}", '{broken', '[]', '[{}]', '"scalar"', 'null', '{"OMNIKEY_PORT":0}', '{"OMNIKEY_PORT":65536}', '{"OMNIKEY_PORT":"bad"}')) {
        [IO.File]::WriteAllText($ConfigPath, $invalid)
        Assert-Throws { Get-ConfiguredPort }
        Assert ([IO.File]::ReadAllText($ConfigPath) -eq $invalid) 'Invalid config was modified.'
    }
    # Valid strings may contain comment-looking text; strict parsing must not strip it.
    [IO.File]::WriteAllText($ConfigPath, '{"OMNIKEY_PORT":8123,"URL":"https://example.com//path","TEXT":"/* literal */","NESTED":[{},[true,null,1.2e3]]}')
    Assert ((Get-ConfiguredPort) -eq 8123) 'Valid JSON with comment-like strings was rejected.'
    foreach ($bytes in @(
        [byte[]](0xEF,0xBB,0xBF,0x7B,0x7D),
        [byte[]](0xFF,0xFE,0x7B,0,0x7D,0),
        [byte[]](0xFE,0xFF,0,0x7B,0,0x7D),
        [byte[]](0x7B,0x22,0x78,0x22,0x3A,0x22,0xFF,0x22,0x7D)
    )) {
        [IO.File]::WriteAllBytes($ConfigPath, $bytes)
        Assert-Throws { Get-ConfiguredPort }
        Assert ([Convert]::ToBase64String($bytes) -eq [Convert]::ToBase64String([IO.File]::ReadAllBytes($ConfigPath))) 'Invalid encoding was modified.'
    }
    Assert ((ConvertTo-PsLiteral "C:\user's folder\omnikey.cmd") -eq "'C:\user''s folder\omnikey.cmd'") 'PowerShell quoting failed.'
    foreach ($pair in @(@('1.2.3-beta.2', '1.2.3-beta.10'), @('1.2.3-rc.1', '1.2.3'), @('1.2.3', '1.3.0'))) {
        Assert ((Compare-SemVer (ConvertTo-SemVer $pair[0]) (ConvertTo-SemVer $pair[1])) -lt 0) 'Version ordering failed.'
    }
    Assert ($null -eq (ConvertTo-SemVer 'version 1.2.3')) 'Malformed version accepted.'
    Assert ((Compare-SemVer (ConvertTo-SemVer '1.2.3+build') (ConvertTo-SemVer '1.2.3')) -eq 0) 'Build metadata changed precedence.'
    # Registration may normalize the port/platform only; unrelated edits must survive.
    Assert (Test-SameUserConfig '{"OMNIKEY_PORT":"8123","KEEP":"yes"}' '{"OMNIKEY_PORT":8123,"KEEP":"yes","TERMINAL_PLATFORM":"windows"}') 'Expected CLI rewrite was not recognized.'
    Assert (-not (Test-SameUserConfig '{"KEEP":"yes"}' '{"KEEP":"edited"}')) 'Concurrent user edit was not detected.'
    # Exercise actual native .cmd invocation on Windows, including spaces and exit status.
    if ($env:OS -eq 'Windows_NT') {
        $cmd = Join-Path $root 'native probe.cmd'
        [IO.File]::WriteAllText($cmd, "@echo off`r`necho native-output`r`nexit /b 7`r`n")
        $result = Invoke-Capture $cmd @()
        Assert ($result.Code -eq 7 -and $result.Text -eq 'native-output') 'Native .cmd exit/output contract failed.'
    }
    $source = [IO.File]::ReadAllText($installer)
    Assert ($source -notmatch '(?i)ExecutionPolicy.{0,20}Bypass') 'Installer must not bypass execution policy.'
    Assert ($source -notmatch '(?i)taskkill|daemon\.pid') 'Installer must not use stale PID termination.'
    Write-Host 'PASS: parser, configuration preservation/validation, quoting, native command and safety contracts.'
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force
}

# GitHub Actions propagates LASTEXITCODE from the intentional native failure probe.
# Reaching here means every assertion and cleanup succeeded; do not leak that probe.
exit 0

#!/usr/bin/env pwsh
# Behavioral tests for scripts/install.ps1 with every side effect mocked. No Pester needed.
#
#   pwsh -NoProfile -File scripts/tests/install-windows.Tests.ps1 [-ScratchRoot <dir>] [-Filter <name-pattern>]
#
# Each case runs the real installer text through Invoke-Expression (as `iwr | iex` does) in a
# child pwsh inside a throwaway sandbox. node, npm.cmd, winget and omnikey.cmd are POSIX shell
# fakes on a sandbox-only PATH; Windows-only cmdlets (services, TCP listeners, processes),
# HTTP, elevation and sleeps are PowerShell function mocks. Desktop app executables are tiny
# .NET assemblies carrying the real product name and file version. Nothing is installed,
# started, downloaded or changed on the host. Requires pwsh on macOS or Linux.
param(
    [string]$ScratchRoot = [IO.Path]::GetTempPath(),
    [string]$Filter = '*'
)
$ErrorActionPreference = 'Stop'
if ($IsWindows -or $PSVersionTable.PSEdition -ne 'Core') {
    Write-Host 'SKIP: these mocked tests use POSIX shell fakes; run them with pwsh on macOS or Linux.'
    exit 0
}

$Installer = (Resolve-Path (Join-Path $PSScriptRoot '..' 'install.ps1')).Path
$Pwsh = Join-Path $PSHOME 'pwsh'
$Suite = Join-Path $ScratchRoot ('omnikey-install-windows-tests-' + [guid]::NewGuid().ToString('N'))
$Templates = Join-Path $Suite 'templates'
$ExeCache = Join-Path $Suite 'exe-cache'
New-Item -ItemType Directory -Force -Path $Templates, $ExeCache | Out-Null

# ---------- Fake native commands ----------
$fakeScripts = @{
    'node' = @'
#!/bin/sh
cat "$OMNIKEY_TEST_SANDBOX/state/node_version"
'@
    'npm.cmd' = @'
#!/bin/sh
S="$OMNIKEY_TEST_SANDBOX"
echo "npm $*" >> "$S/calls.log"
case "$1" in
  -v) echo 10.9.0 ;;
  prefix) echo "$S/npmprefix" ;;
  view) if [ -f "$S/state/registry_fail" ]; then echo "npm error network" >&2; exit 1; fi
        cat "$S/state/latest" ;;
  install)
    if [ -f "$S/state/npm_install_fail" ]; then echo "npm error EPERM" >&2; exit 1; fi
    if grep -q '"State": *"Running"' "$S/state/service.json" 2>/dev/null; then echo "npm error EBUSY: daemon running" >&2; exit 1; fi
    v="${3#omnikey-cli@}"
    if [ "$v" = latest ]; then v=$(cat "$S/state/latest"); fi
    mkdir -p "$S/npmprefix"
    cp "$S/templates/omnikey.cmd" "$S/npmprefix/omnikey.cmd"; chmod +x "$S/npmprefix/omnikey.cmd"
    echo "$v" > "$S/state/cli_version" ;;
esac
'@
    'winget' = @'
#!/bin/sh
S="$OMNIKEY_TEST_SANDBOX"
echo "winget $*" >> "$S/calls.log"
if [ -f "$S/state/winget_fail" ]; then exit 1; fi
cp "$S/templates/node" "$S/bin/node"; cp "$S/templates/npm.cmd" "$S/bin/npm.cmd"
chmod +x "$S/bin/node" "$S/bin/npm.cmd"
cp "$S/state/winget_node_version" "$S/state/node_version"
'@
    'omnikey.cmd' = @'
#!/bin/sh
S="$OMNIKEY_TEST_SANDBOX"
echo "omnikey $*" >> "$S/calls.log"
case "$1" in
  --version) cat "$S/state/cli_version" ;;
  onboard)
    if [ -f "$S/state/onboard_fail" ]; then exit 1; fi
    mkdir -p "$S/home/.omnikey"; printf '{"AI_PROVIDER":"openai"}' > "$S/home/.omnikey/config.json" ;;
  daemon)
    echo "$HOME|$USERPROFILE" > "$S/state/daemon_env"
    port="$3"
    # Like the published CLI: rewrite config.json through a temp file and rename (new inode and mode).
    c="$HOME/.omnikey/config.json"
    if [ -f "$c" ]; then
      cp "$c" "$S/state/daemon_saw_config"
      sed 's/}[[:space:]]*$/,"TERMINAL_PLATFORM":"windows"}/' "$c" > "$c.tmp"; chmod 644 "$c.tmp"; mv "$c.tmp" "$c"
      if [ -f "$S/state/daemon_user_edit" ]; then sed 's/"keep"/"edited"/' "$c" > "$c.tmp"; mv "$c.tmp" "$c"; fi
    fi
    if [ -f "$S/state/daemon_removes_service" ]; then rm -f "$S/state/service.json"; echo "Failed to install NSSM service"; exit 0; fi
    if [ -f "$S/state/daemon_silent_fail" ]; then echo "Failed to install NSSM service"; exit 0; fi
    printf '{"State":"Running","ProcessId":5000}' > "$S/state/service.json"
    printf '[{"LocalPort":%s,"OwningProcess":5001}]' "$port" > "$S/state/listeners.json"
    printf '[{"ProcessId":5001,"ParentProcessId":5000,"Name":"node.exe","CommandLine":"node index.js"}]' > "$S/state/processes.json"
    printf '{"port":%s,"status":"ok"}' "$port" > "$S/state/health.json" ;;
esac
'@
}
foreach ($name in $fakeScripts.Keys) {
    $path = Join-Path $Templates $name
    [IO.File]::WriteAllText($path, $fakeScripts[$name].Replace("`r`n", "`n"))
    chmod +x $path
}

# ---------- Child runner: mocks + installer via Invoke-Expression ----------
$Runner = Join-Path $Suite 'runner.ps1'
Set-Content -LiteralPath $Runner -Value @'
param([string]$Sandbox, [string]$Installer)
$S = $Sandbox
$StateDir = Join-Path $S 'state'
function Write-CallLog([string]$Line) { Add-Content -LiteralPath (Join-Path $S 'calls.log') -Value $Line }
function Read-State([string]$Name, [string]$Default) {
    $p = Join-Path $StateDir $Name
    if (Test-Path -LiteralPath $p) { return (Get-Content -LiteralPath $p -Raw).Trim() }
    return $Default
}
function Read-JsonState([string]$Name) {
    $p = Join-Path $StateDir $Name
    if (Test-Path -LiteralPath $p) { return (Get-Content -LiteralPath $p -Raw | ConvertFrom-Json) }
}

function global:Get-CimInstance { param($ClassName, $Filter, $ErrorAction)
    if ($ClassName -eq 'Win32_Service') { return (Read-JsonState 'service.json') }
    if ($ClassName -eq 'Win32_Process') {
        $id = [int]($Filter -replace '\D', '')
        return (@(Read-JsonState 'processes.json') | Where-Object { $_ -and $_.ProcessId -eq $id })
    }
}
function global:Get-NetTCPConnection { param($LocalPort, $State, $ErrorAction)
    @(Read-JsonState 'listeners.json') | Where-Object { $_ -and $_.LocalPort -eq $LocalPort }
}
function global:Invoke-RestMethod { param($Uri, $TimeoutSec, [switch]$UseBasicParsing)
    $health = Read-JsonState 'health.json'
    if ($health -and $health.port -eq ([uri]$Uri).Port) { return [pscustomobject]@{ status = $health.status } }
    throw 'connection refused'
}
function global:Invoke-WebRequest { param($Uri, $OutFile, [switch]$UseBasicParsing, $TimeoutSec)
    Write-CallLog "download $Uri"
    $failures = [int](Read-State 'download_failures' '0')
    if ($failures -gt 0) {
        Set-Content -LiteralPath (Join-Path $StateDir 'download_failures') -Value ($failures - 1)
        throw 'simulated network error'
    }
    Copy-Item -LiteralPath (Join-Path $S 'payload.bin') -Destination $OutFile
    $swap = Read-State 'download_swaps_app' ''   # "<source exe>|<installed exe>": updated during the download
    if ($swap) { $src, $dst = $swap -split '\|'; Microsoft.PowerShell.Management\Copy-Item -LiteralPath $src -Destination $dst -Force }
}
function global:Copy-Item { param([string]$LiteralPath, [string]$Destination)
    if ((Split-Path -Leaf $Destination) -eq (Read-State 'copy_fail_name' '')) { Write-CallLog "copy denied $Destination"; throw "Access to the path '$Destination' is denied." }
    Microsoft.PowerShell.Management\Copy-Item -LiteralPath $LiteralPath -Destination $Destination
}
function global:Remove-Item { param([string[]]$LiteralPath, [switch]$Recurse, [switch]$Force, $ErrorAction = 'Stop')
    $deny = Read-State 'remove_fail_name' ''
    if ($deny -and @($LiteralPath | Where-Object { (Split-Path -Leaf $_) -eq $deny }).Count) {
        Write-CallLog "remove denied $deny"
        if ("$ErrorAction" -eq 'SilentlyContinue') { return }
        throw "Access to the path is denied."
    }
    Microsoft.PowerShell.Management\Remove-Item -LiteralPath $LiteralPath -Recurse:$Recurse -Force:$Force -ErrorAction $ErrorAction
}
function global:Start-Process { param($FilePath, $ArgumentList, $Verb, [switch]$Wait, [switch]$PassThru, $WindowStyle)
    if ($Verb -ne 'RunAs') { Write-CallLog "start $FilePath"; return }
    if ((Read-State 'uac' 'approve') -eq 'deny') { Write-CallLog 'elevate denied'; throw 'The operation was canceled by the user.' }
    $list = @($ArgumentList)
    $command = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($list[[array]::IndexOf($list, '-EncodedCommand') + 1]))
    if ($list -contains '-ExecutionPolicy') { Write-CallLog 'execution policy override' }
    if ($command -match 'Stop-Service') {
        Write-CallLog 'elevated stop-service'
        Set-Content -LiteralPath (Join-Path $StateDir 'service.json') -Value '{"State":"Stopped","ProcessId":0}'
        foreach ($f in 'health.json', 'listeners.json') {
            $p = Join-Path $StateDir $f
            if (Test-Path -LiteralPath $p) { Move-Item -LiteralPath $p -Destination "$p.stopped" -Force }
        }
        return [pscustomobject]@{ ExitCode = 0 }
    }
    if ($command -match 'Start-Service') {
        Write-CallLog 'elevated start-service'
        if ((Read-State 'start_service_fail' '') -eq '1') { return [pscustomobject]@{ ExitCode = 1 } }
        Set-Content -LiteralPath (Join-Path $StateDir 'service.json') -Value '{"State":"Running","ProcessId":5000}'
        foreach ($f in 'health.json', 'listeners.json') {
            $p = Join-Path $StateDir $f
            if (Test-Path -LiteralPath "$p.stopped") { Move-Item -LiteralPath "$p.stopped" -Destination $p -Force }
        }
        return [pscustomobject]@{ ExitCode = 0 }
    }
    Write-CallLog 'elevated command'
    & (Join-Path $PSHOME 'pwsh') -NoProfile -NonInteractive -EncodedCommand $list[[array]::IndexOf($list, '-EncodedCommand') + 1] | Out-Host
    return [pscustomobject]@{ ExitCode = $LASTEXITCODE }
}
function global:Get-Process { param($Name, $Id, $ErrorAction)
    @(Read-JsonState 'app_procs.json') | Where-Object { $_ } | ForEach-Object { [pscustomobject]@{ Id = $_.Id; Path = $_.Path } }
}
function global:Stop-Process { param($Id, [switch]$Force)
    Write-CallLog "stop-process $Id"
    Remove-Item -LiteralPath (Join-Path $StateDir 'listeners.json') -ErrorAction SilentlyContinue
}
function global:Start-Sleep { param($Seconds, $Milliseconds)
    $quitAfter = [int](Read-State 'app_quit_after_sleeps' '-1')
    if ($quitAfter -eq 0) { Remove-Item -LiteralPath (Join-Path $StateDir 'app_procs.json') -ErrorAction SilentlyContinue }
    if ($quitAfter -ge 0) { Set-Content -LiteralPath (Join-Path $StateDir 'app_quit_after_sleeps') -Value ($quitAfter - 1) }
}

# Caller state that `iwr | iex` must leave alone.
$ErrorActionPreference = 'Continue'
$ProgressPreference = 'Continue'
$NpmPackage = 'caller-value'
$protocolBefore = [Net.ServicePointManager]::SecurityProtocol
$env:PATH = $env:PATH + ':/bin'   # duplicate entry: the installer's PATH refresh would drop it
$pathBefore = $env:PATH
$outcome = 'ok'
if ((Read-State 'hold_lock' '') -eq '1') {
    # Another thread holds the installer mutex (on this thread it would be re-entrant).
    $holder = [powershell]::Create().AddScript({ $m = New-Object System.Threading.Mutex($false, 'Local\OmniKeyAIInstaller'); [void]$m.WaitOne(0); [Threading.Thread]::Sleep(5000); $m.ReleaseMutex() })
    $async = $holder.BeginInvoke()
    [Threading.Thread]::Sleep(500)
}
$message = ''
try {
    Invoke-Expression (Get-Content -LiteralPath $Installer -Raw)
} catch {
    $outcome = 'fail'
    $message = $_.Exception.Message
}
[pscustomobject]@{
    outcome = $outcome
    message = $message
    eap = "$ErrorActionPreference"
    progress = "$ProgressPreference"
    callerVar = $NpmPackage
    leakedFunctions = @('Write-Info', 'Install-DesktopApp', 'Invoke-Elevated' | Where-Object { Get-Command $_ -ErrorAction SilentlyContinue }).Count
    protocolKept = ([Net.ServicePointManager]::SecurityProtocol -eq $protocolBefore)
    pathKept = ($env:PATH -eq $pathBefore)
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $S 'result.json')
'@

# ---------- Fixture helpers ----------
function Get-FakeExe([string]$Version, [string]$Product = 'OmniKey.Windows') {
    $path = Join-Path $ExeCache "$Product-$Version.exe"
    if (-not (Test-Path -LiteralPath $path)) {
        $source = "[assembly: System.Reflection.AssemblyFileVersion(""$Version.0"")] [assembly: System.Reflection.AssemblyProduct(""$Product"")] public class FakeApp {}"
        Add-Type -TypeDefinition $source -OutputAssembly $path -OutputType Library
    }
    return $path
}

function New-Sandbox([string]$Name) {
    $s = Join-Path $Suite ($Name -replace '[^A-Za-z0-9_-]', '_')
    foreach ($d in 'bin', 'state', 'home', 'localappdata', 'programfiles', 'tmp', 'npmprefix', 'templates') {
        New-Item -ItemType Directory -Force -Path (Join-Path $s $d) | Out-Null
    }
    Copy-Item -Path (Join-Path $Templates '*') -Destination (Join-Path $s 'templates')
    Copy-Item -LiteralPath (Join-Path $Templates 'winget') -Destination (Join-Path $s 'bin')
    return $s
}

function Set-State([string]$S, [string]$Name, [string]$Value) {
    Set-Content -LiteralPath (Join-Path (Join-Path $S 'state') $Name) -Value $Value -NoNewline
}

function Set-Node([string]$S, [string]$Version) {
    Copy-Item (Join-Path $Templates 'node'), (Join-Path $Templates 'npm.cmd') (Join-Path $S 'bin')
    Set-State $S 'node_version' $Version
}

function Set-NpmCli([string]$S, [string]$Version) {
    $cli = Join-Path (Join-Path $S 'npmprefix') 'omnikey.cmd'
    Copy-Item (Join-Path $Templates 'omnikey.cmd') $cli
    Set-State $S 'cli_version' $Version
}

function Set-HealthyService([string]$S, [int]$Port) {
    Set-State $S 'service.json' '{"State":"Running","ProcessId":5000}'
    Set-State $S 'listeners.json' "[{`"LocalPort`":$Port,`"OwningProcess`":5001}]"
    Set-State $S 'processes.json' '[{"ProcessId":5001,"ParentProcessId":5000,"Name":"node.exe","CommandLine":"node index.js"}]'
    Set-State $S 'health.json' "{`"port`":$Port,`"status`":`"ok`"}"
}

function Set-Config([string]$S, [string]$Json) {
    $dir = Join-Path (Join-Path $S 'home') '.omnikey'
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    Set-Content -LiteralPath (Join-Path $dir 'config.json') -Value $Json -NoNewline
}

function Get-AppDir([string]$S) { Join-Path (Join-Path (Join-Path $S 'localappdata') 'Programs') 'OmniKeyAI' }

function Set-InstalledApp([string]$Dir, [string]$Version) {
    New-Item -ItemType Directory -Force -Path $Dir | Out-Null
    Copy-Item -LiteralPath (Get-FakeExe $Version) -Destination (Join-Path $Dir 'OmniKeyAI.exe')
    Set-Content -LiteralPath (Join-Path $Dir 'README.txt') -Value "old $Version"
}

# Writes the download payload: a ZIP (optionally gzip-wrapped like the live endpoint).
function Set-Payload([string]$S, [hashtable]$Entries, [switch]$Gzip) {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $zipPath = Join-Path $S 'payload.zip'
    Remove-Item -LiteralPath $zipPath -ErrorAction SilentlyContinue
    $zip = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($entryName in $Entries.Keys) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $Entries[$entryName], $entryName) | Out-Null
        }
    } finally { $zip.Dispose() }
    $target = Join-Path $S 'payload.bin'
    if ($Gzip) {
        $in = [IO.File]::OpenRead($zipPath); $out = [IO.File]::Create($target)
        $gz = New-Object IO.Compression.GZipStream($out, [IO.Compression.CompressionMode]::Compress)
        try { $in.CopyTo($gz) } finally { $gz.Dispose(); $out.Dispose(); $in.Dispose() }
    } else {
        Copy-Item -LiteralPath $zipPath -Destination $target
    }
}

function Set-AppPayload([string]$S, [string]$Version, [switch]$Gzip) {
    $readme = Join-Path $S 'payload-readme.txt'
    Set-Content -LiteralPath $readme -Value "new $Version"
    Set-Payload $S @{ 'OmniKeyAI.exe' = (Get-FakeExe $Version); 'README.txt' = $readme } -Gzip:$Gzip
}

# A machine that already has everything current: Node 22, CLI = latest, custom port, healthy service, app = payload.
function New-CurrentInstall([string]$Name) {
    $s = New-Sandbox $Name
    Set-Node $s 'v22.12.0'
    Set-NpmCli $s '1.8.30'
    Set-State $s 'latest' '1.8.30'
    Set-Config $s '{"AI_PROVIDER":"anthropic","ANTHROPIC_API_KEY":"test-placeholder","OMNIKEY_PORT":7172,"CUSTOM":"keep"}'
    Set-HealthyService $s 7172
    Set-InstalledApp (Get-AppDir $s) '1.22.7'
    Set-AppPayload $s '1.22.7'
    return $s
}

function Invoke-Installer([string]$S, [hashtable]$Env = @{}) {
    $saved = @{}
    $vars = @{
        OMNIKEY_TEST_SANDBOX = $S; HOME = (Join-Path $S 'home'); USERPROFILE = (Join-Path $S 'home')
        LOCALAPPDATA = (Join-Path $S 'localappdata'); ProgramFiles = (Join-Path $S 'programfiles')
        TMPDIR = (Join-Path $S 'tmp'); PATH = ((Join-Path $S 'bin') + ':/usr/bin:/bin')
        OMNIKEY_WINDOWS_URL = $null; OMNIKEY_WINDOWS_INSTALL_DIR = $null; NVM_HOME = $null; NVM_SYMLINK = $null
        'ProgramFiles(x86)' = $null; SystemRoot = $null
    }
    foreach ($k in $Env.Keys) { $vars[$k] = $Env[$k] }
    foreach ($k in $vars.Keys) {
        $saved[$k] = [Environment]::GetEnvironmentVariable($k)
        [Environment]::SetEnvironmentVariable($k, $vars[$k])
    }
    try {
        & $Pwsh -NoProfile -NonInteractive -File $Runner -Sandbox $S -Installer $Installer *> (Join-Path $S 'output.log')
    } finally {
        foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k]) }
    }
    $resultPath = Join-Path $S 'result.json'
    if (-not (Test-Path -LiteralPath $resultPath)) { throw "runner produced no result; see $(Join-Path $S 'output.log')" }
    $result = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
    $result | Add-Member -NotePropertyName calls -NotePropertyValue @(Get-Content -LiteralPath (Join-Path $S 'calls.log') -ErrorAction SilentlyContinue)
    $result | Add-Member -NotePropertyName output -NotePropertyValue (Get-Content -LiteralPath (Join-Path $S 'output.log') -Raw)
    return $result
}

# ---------- Assertions ----------
$script:CaseErrors = @()
$script:AssertCount = 0
function Assert([bool]$Condition, [string]$Message) { $script:AssertCount++; if (-not $Condition) { $script:CaseErrors += $Message } }
function Assert-Called($R, [string]$Pattern) { Assert ([bool]($R.calls -match $Pattern)) "expected a call matching '$Pattern'; calls: $($R.calls -join ' | ')" }
function Assert-NotCalled($R, [string]$Pattern) { Assert (-not ($R.calls -match $Pattern)) "unexpected call matching '$Pattern'; calls: $($R.calls -join ' | ')" }
function Assert-Ok($R) { Assert ($R.outcome -eq 'ok') "expected success, got: $($R.message)`n$($R.output)" }
function Assert-Fail($R, [string]$Pattern) {
    Assert ($R.outcome -eq 'fail') 'expected the installer to fail'
    Assert ($R.output -match $Pattern) "expected output matching '$Pattern'; output:`n$($R.output)"
}
function Assert-CallerState($R) {
    Assert ($R.eap -eq 'Continue' -and $R.progress -eq 'Continue') "caller preferences changed: eap=$($R.eap) progress=$($R.progress)"
    Assert ($R.callerVar -eq 'caller-value') "caller variable was overwritten: $($R.callerVar)"
    Assert ($R.leakedFunctions -eq 0) 'installer functions leaked into the caller session'
    Assert ([bool]$R.protocolKept) 'SecurityProtocol was not restored'
    Assert ([bool]$R.pathKept) 'caller PATH was not restored'
    Assert-NotCalled $R '^execution policy override'
}
function Assert-TempClean([string]$S) {
    Assert (-not (Get-ChildItem -LiteralPath (Join-Path $S 'tmp') -Filter 'omnikey-install-*' -Force)) 'temporary download folder was not cleaned up'
}
function Get-AppVersionText([string]$Exe) { [Diagnostics.FileVersionInfo]::GetVersionInfo($Exe).FileVersion }
function Get-CallIndex($R, [string]$Pattern) { for ($i = 0; $i -lt $R.calls.Count; $i++) { if ($R.calls[$i] -match $Pattern) { return $i } }; return -1 }

# ---------- Cases ----------
$Cases = [ordered]@{}

$Cases['fresh install: node, CLI, onboarding, daemon and app'] = {
    $s = New-Sandbox 'fresh'
    Set-State $s 'winget_node_version' 'v24.11.1'
    Set-State $s 'latest' '1.8.30'
    Set-AppPayload $s '1.22.7' -Gzip
    $r = Invoke-Installer $s
    Assert-Ok $r
    Assert-CallerState $r
    Assert-Called $r '^winget install --id OpenJS\.NodeJS\.LTS'
    Assert-Called $r '^npm install -g omnikey-cli@1\.8\.30$'
    Assert-Called $r '^omnikey onboard$'
    Assert-Called $r '^omnikey daemon --port 7071 --non-interactive$'
    $exe = Join-Path (Get-AppDir $s) 'OmniKeyAI.exe'
    Assert ((Get-AppVersionText $exe) -eq '1.22.7.0') 'fresh app not installed at the default location'
    Assert-Called $r ([regex]::Escape("start $exe"))
    Assert-Called $r '^download https://getomnikey\.com/windows/download$'
    $daemonEnv = Get-Content -Raw (Join-Path $s 'state/daemon_env')
    Assert ($daemonEnv.Trim() -eq "$(Join-Path $s 'home')|$(Join-Path $s 'home')") "daemon ran with the wrong HOME/USERPROFILE: $daemonEnv"
    Assert (-not (Get-ChildItem -LiteralPath (Get-AppDir $s) -Filter '.omnikey-*' -Force)) 'staging leftovers in the app folder'
    Assert-TempClean $s
}

$Cases['repeat run with everything current is a no-op and keeps config'] = {
    $s = New-CurrentInstall 'noop'
    $omnikeyDir = Join-Path $s 'home/.omnikey'
    Set-Content -LiteralPath (Join-Path $omnikeyDir '.env') -Value 'LEGACY=1'
    Set-Content -LiteralPath (Join-Path $omnikeyDir 'omnikey-selfhosted.sqlite') -Value 'db'
    $configBefore = Get-FileHash (Join-Path $omnikeyDir 'config.json')
    $exe = Join-Path (Get-AppDir $s) 'OmniKeyAI.exe'
    $exeBefore = Get-FileHash $exe
    $r = Invoke-Installer $s
    Assert-Ok $r
    Assert-CallerState $r
    Assert-NotCalled $r '^winget'
    Assert-NotCalled $r '^npm install'
    Assert-NotCalled $r '^omnikey (onboard|daemon)'
    Assert-NotCalled $r '^elevated'
    Assert-NotCalled $r '^start '
    Assert ((Get-FileHash (Join-Path $omnikeyDir 'config.json')).Hash -eq $configBefore.Hash) 'config.json changed'
    Assert ((Get-Content -Raw (Join-Path $omnikeyDir '.env')).Trim() -eq 'LEGACY=1') 'legacy .env changed'
    Assert ((Get-FileHash $exe).Hash -eq $exeBefore.Hash) 'app executable was replaced'
    Assert ((Get-Content -Raw (Join-Path (Get-AppDir $s) 'README.txt')).Trim() -eq 'old 1.22.7') 'app files were replaced'
    Assert-TempClean $s
}

$Cases['newer CLI and app than published are never downgraded'] = {
    $s = New-CurrentInstall 'newer'
    Set-State $s 'cli_version' '1.9.0'
    Set-InstalledApp (Get-AppDir $s) '1.23.0'
    $r = Invoke-Installer $s
    Assert-Ok $r
    Assert-NotCalled $r '^npm install'
    Assert-NotCalled $r '^omnikey daemon'
    Assert ((Get-AppVersionText (Join-Path (Get-AppDir $s) 'OmniKeyAI.exe')) -eq '1.23.0.0') 'app was downgraded'
}

$Cases['update: old node and CLI, running daemon and app, custom port and prefs kept'] = {
    $s = New-CurrentInstall 'update'
    Set-Node $s 'v20.11.0'
    Set-State $s 'winget_node_version' 'v24.11.1'
    Set-State $s 'cli_version' '1.8.20'
    $configPath = Join-Path $s 'home/.omnikey/config.json'
    [IO.File]::SetUnixFileMode($configPath, [IO.UnixFileMode]'UserRead, UserWrite, GroupRead')
    $configBefore = Get-FileHash $configPath
    $appDir = Get-AppDir $s
    Set-InstalledApp $appDir '1.22.5'
    New-Item -ItemType Directory -Force -Path (Join-Path $appDir 'OmniKeyAI.exe.WebView2') | Out-Null
    Set-Content -LiteralPath (Join-Path $appDir 'OmniKeyAI.exe.WebView2/prefs') -Value 'keep'
    Set-Content -LiteralPath (Join-Path $appDir 'user-notes.txt') -Value 'keep'
    $exe = Join-Path $appDir 'OmniKeyAI.exe'
    Set-State $s 'app_procs.json' (ConvertTo-Json -Compress @(@{ Id = 900; Path = $exe }, @{ Id = 901; Path = (Join-Path $s 'elsewhere/OmniKeyAI.exe') }))
    Set-State $s 'app_quit_after_sleeps' '2'
    $r = Invoke-Installer $s
    Assert-Ok $r
    Assert-CallerState $r
    Assert-Called $r '^winget install'
    $stop = Get-CallIndex $r '^elevated stop-service'
    $winget = Get-CallIndex $r '^winget install'
    $install = Get-CallIndex $r '^npm install -g omnikey-cli@1\.8\.30$'
    Assert ($stop -ge 0 -and $stop -lt $winget -and $winget -lt $install) "daemon was not stopped before updating: $($r.calls -join ' | ')"
    Assert-NotCalled $r '^omnikey onboard'
    Assert-Called $r '^omnikey daemon --port 7172 --non-interactive$'
    Assert (Test-Path (Join-Path $s 'state/daemon_saw_config')) 'the CLI did not see config.json'
    Assert ((Get-FileHash $configPath).Hash -eq $configBefore.Hash) 'config.json changed'
    Assert ([IO.File]::GetUnixFileMode($configPath) -eq [IO.UnixFileMode]'UserRead, UserWrite, GroupRead') "config.json mode changed: $([IO.File]::GetUnixFileMode($configPath))"
    Assert (-not (Get-ChildItem -LiteralPath (Join-Path $s 'home/.omnikey') -Filter 'config.json.omnikey-installer-*' -Force)) 'config backup left behind'
    Assert ((Get-AppVersionText $exe) -eq '1.22.7.0') 'app not updated'
    Assert ((Get-Content -Raw (Join-Path $appDir 'README.txt')).Trim() -eq 'new 1.22.7') 'payload files not copied'
    Assert ((Get-Content -Raw (Join-Path $appDir 'OmniKeyAI.exe.WebView2/prefs')).Trim() -eq 'keep') 'app data folder lost'
    Assert ((Get-Content -Raw (Join-Path $appDir 'user-notes.txt')).Trim() -eq 'keep') 'unrelated file lost'
    Assert-Called $r ([regex]::Escape("start $exe"))
    Assert-NotCalled $r '^stop-process'
    Assert (-not (Get-ChildItem -LiteralPath $appDir -Filter '.omnikey-*' -Force)) 'backup folder left behind'
    Assert-TempClean $s
}

$Cases['stopped daemon service is started natively without rewriting config'] = {
    $s = New-CurrentInstall 'stopped'
    Set-State $s 'service.json' '{"State":"Stopped","ProcessId":0}'
    foreach ($f in 'health.json', 'listeners.json') { Move-Item (Join-Path $s "state/$f") (Join-Path $s "state/$f.stopped") }
    $configPath = Join-Path $s 'home/.omnikey/config.json'
    $configBefore = Get-FileHash $configPath
    $r = Invoke-Installer $s
    Assert-Ok $r
    Assert-NotCalled $r '^npm install'
    Assert-NotCalled $r '^elevated stop-service'
    Assert-Called $r '^elevated start-service'
    Assert-NotCalled $r '^omnikey daemon'
    Assert ((Get-FileHash $configPath).Hash -eq $configBefore.Hash) 'config.json changed'
}

$Cases['stopped service that does not become healthy is re-registered, config bytes and mode kept'] = {
    $s = New-CurrentInstall 'stopped-reregister'
    Set-State $s 'service.json' '{"State":"Stopped","ProcessId":0}'
    Remove-Item (Join-Path $s 'state/health.json'), (Join-Path $s 'state/listeners.json')
    $original = "{`n  `"OMNIKEY_PORT`": `"7172`",`n  `"CUSTOM`": `"keep`"`n}`n"
    Set-Config $s $original
    $configPath = Join-Path $s 'home/.omnikey/config.json'
    [IO.File]::SetUnixFileMode($configPath, [IO.UnixFileMode]'UserRead, UserWrite')
    $r = Invoke-Installer $s
    Assert-Ok $r
    $start = Get-CallIndex $r '^elevated start-service'
    $daemon = Get-CallIndex $r '^omnikey daemon --port 7172 --non-interactive$'
    Assert ($start -ge 0 -and $daemon -gt $start) "expected a native start, then re-registration: $($r.calls -join ' | ')"
    Assert (Test-Path (Join-Path $s 'state/daemon_saw_config')) 'the CLI did not see config.json'
    Assert ([IO.File]::ReadAllText($configPath) -ceq $original) "config.json changed: $([IO.File]::ReadAllText($configPath))"
    Assert ([IO.File]::GetUnixFileMode($configPath) -eq [IO.UnixFileMode]'UserRead, UserWrite') "config.json mode changed: $([IO.File]::GetUnixFileMode($configPath))"
    Assert (-not (Get-ChildItem -LiteralPath (Join-Path $s 'home/.omnikey') -Filter 'config.json.omnikey-installer-*' -Force)) 'config backup left behind'
}

$Cases['config edited by someone else during re-registration is kept, original backed up'] = {
    $s = New-CurrentInstall 'config-concurrent-edit'
    Set-State $s 'cli_version' '1.8.20'
    Set-State $s 'daemon_user_edit' '1'
    $configPath = Join-Path $s 'home/.omnikey/config.json'
    $original = [IO.File]::ReadAllText($configPath)
    $r = Invoke-Installer $s
    Assert-Ok $r
    Assert ($r.output -match 'changed by something else') 'concurrent change not reported'
    Assert ([IO.File]::ReadAllText($configPath) -match '"CUSTOM":"edited"') 'concurrent change was overwritten'
    $backup = @(Get-ChildItem -LiteralPath (Join-Path $s 'home/.omnikey') -Filter 'config.json.omnikey-installer-*' -Force)
    Assert ($backup.Count -eq 1 -and [IO.File]::ReadAllText($backup[0].FullName) -ceq $original) 'original config not kept as a backup'
}

$Cases['service removed by a failed re-registration is not started by name'] = {
    $s = New-CurrentInstall 'recover-missing-service'
    Set-State $s 'cli_version' '1.8.20'
    Set-State $s 'daemon_removes_service' '1'
    $configPath = Join-Path $s 'home/.omnikey/config.json'
    $configBefore = Get-FileHash $configPath
    $r = Invoke-Installer $s
    Assert-Fail $r 'did not become healthy on port 7172'
    Assert-NotCalled $r '^elevated start-service'
    Assert ($r.output -match 'no longer registered\. Re-run the installer') 're-registration guidance missing'
    Assert ($r.output -notmatch 'run: Start-Service') 'recommended Start-Service for a missing service'
    Assert ((Get-FileHash $configPath).Hash -eq $configBefore.Hash) 'config.json changed'
}

$Cases['daemon that reports success but never becomes healthy fails'] = {
    $s = New-CurrentInstall 'silent-daemon-failure'
    Set-State $s 'service.json' '{"State":"Stopped","ProcessId":0}'
    Remove-Item (Join-Path $s 'state/health.json'), (Join-Path $s 'state/listeners.json')
    Set-State $s 'daemon_silent_fail' '1'
    $r = Invoke-Installer $s
    Assert-Fail $r 'did not become healthy on port 7172'
    Assert-CallerState $r
    Assert-NotCalled $r '^download'
}

$Cases['health from an unrelated listener is not trusted'] = {
    $s = New-CurrentInstall 'foreign-listener'
    Set-State $s 'service.json' '{"State":"Stopped","ProcessId":0}'
    Set-State $s 'processes.json' '[{"ProcessId":5001,"ParentProcessId":1,"Name":"python.exe","CommandLine":"python -m http.server 7172"}]'
    $r = Invoke-Installer $s
    Assert-Fail $r 'Port 7172 is in use by python\.exe'
    Assert-NotCalled $r '^elevated'
    Assert-NotCalled $r '^stop-process'
}

$Cases['unmanaged legacy OmniKey daemon is replaced by the service'] = {
    $s = New-CurrentInstall 'legacy-daemon'
    Set-State $s 'service.json' '{"State":"Stopped","ProcessId":0}'
    Set-State $s 'processes.json' '[{"ProcessId":5001,"ParentProcessId":77,"Name":"node.exe","CommandLine":"node C:\\Users\\u\\AppData\\Roaming\\npm\\node_modules\\omnikey-cli\\backend-dist\\index.js"}]'
    $r = Invoke-Installer $s
    Assert-Ok $r
    Assert-Called $r '^stop-process 5001$'
    Assert-Called $r '^omnikey daemon --port 7172 --non-interactive$'
}

$Cases['declined administrator approval fails clearly'] = {
    $s = New-CurrentInstall 'uac-denied'
    Set-State $s 'service.json' '{"State":"Stopped","ProcessId":0}'
    Remove-Item (Join-Path $s 'state/health.json'), (Join-Path $s 'state/listeners.json')
    Set-State $s 'uac' 'deny'
    $r = Invoke-Installer $s
    Assert-Fail $r 'Administrator approval was not granted'
    Assert-CallerState $r
    Assert-NotCalled $r '^omnikey daemon'
}

$Cases['npm install failure stops before onboarding and daemon'] = {
    $s = New-Sandbox 'npm-fail'
    Set-Node $s 'v22.12.0'
    Set-State $s 'latest' '1.8.30'
    Set-State $s 'npm_install_fail' '1'
    $r = Invoke-Installer $s
    Assert-Fail $r 'npm install -g omnikey-cli@1\.8\.30 failed'
    Assert-CallerState $r
    Assert-NotCalled $r '^omnikey'
    Assert-TempClean $s
}

$Cases['winget failure leaves a clear Node.js error'] = {
    $s = New-Sandbox 'winget-fail'
    Set-State $s 'winget_fail' '1'
    $r = Invoke-Installer $s
    Assert-Fail $r 'Node\.js >= 22 with npm is still not available'
    Assert-NotCalled $r '^npm'
}

$Cases['nvm-windows managed old node is not overridden'] = {
    $s = New-Sandbox 'nvm'
    Set-Node $s 'v20.11.0'
    $r = Invoke-Installer $s @{ NVM_SYMLINK = (Join-Path $s 'bin') }
    Assert-Fail $r 'managed by nvm-windows'
    Assert-NotCalled $r '^winget'
}

$Cases['unreachable or malformed registry fails without changing the CLI'] = {
    foreach ($kind in 'down', 'malformed') {
        $s = New-CurrentInstall "registry-$kind"
        Set-State $s 'cli_version' '1.8.20'
        if ($kind -eq 'down') { Set-State $s 'registry_fail' '1' } else { Set-State $s 'latest' 'version 1.8.31' }
        $r = Invoke-Installer $s
        Assert-Fail $r 'The CLI was not changed'
        Assert-CallerState $r
        Assert-NotCalled $r '^npm install'
        Assert-NotCalled $r '^elevated'
        Assert-NotCalled $r '^download'
        if ($kind -eq 'down') { Assert (@($r.calls -match '^npm view').Count -eq 2) 'registry lookup not bounded to two attempts' }
        Assert ((Get-Content -Raw (Join-Path $s 'state/cli_version')).Trim() -eq '1.8.20') 'CLI changed'
    }
}

$Cases['prerelease CLI is upgraded to the matching stable release'] = {
    $s = New-CurrentInstall 'prerelease'
    Set-State $s 'cli_version' '1.8.30-beta.2'
    $r = Invoke-Installer $s
    Assert-Ok $r
    Assert-Called $r '^npm install -g omnikey-cli@1\.8\.30$'
    Assert-Called $r '^omnikey daemon --port 7172 --non-interactive$'
}

$Cases['npm CLI shadowed by another omnikey on PATH is refused'] = {
    $s = New-CurrentInstall 'shadowed-cli'
    Set-State $s 'cli_version' '1.8.20'
    Copy-Item (Join-Path $Templates 'omnikey.cmd') (Join-Path $s 'bin/omnikey')
    $r = Invoke-Installer $s
    Assert-Fail $r "'omnikey' on PATH is"
    Assert-NotCalled $r '^npm install'
    Assert-NotCalled $r '^elevated'
}

$Cases['failed CLI update starts the previously running service again'] = {
    $s = New-CurrentInstall 'recover-service'
    Set-State $s 'cli_version' '1.8.20'
    Set-State $s 'npm_install_fail' '1'
    $r = Invoke-Installer $s
    Assert-Fail $r 'npm install -g omnikey-cli@1\.8\.30 failed'
    Assert-CallerState $r
    $stop = Get-CallIndex $r '^elevated stop-service'
    $start = Get-CallIndex $r '^elevated start-service'
    Assert ($stop -ge 0 -and $start -gt $stop) "service not restarted after failure: $($r.calls -join ' | ')"
    Assert ($r.output -match 'running again on port 7172') 'recovery not reported'
    Assert ((Get-Content -Raw (Join-Path $s 'state/service.json')) -match 'Running') 'service left stopped'
    Assert-NotCalled $r '^omnikey daemon'
}

$Cases['failed service recovery is reported accurately'] = {
    $s = New-CurrentInstall 'recover-service-fails'
    Set-Node $s 'v20.11.0'
    Set-State $s 'winget_fail' '1'
    Set-State $s 'start_service_fail' '1'
    $r = Invoke-Installer $s
    Assert-Fail $r 'still not available'
    Assert-Called $r '^elevated start-service'
    Assert ($r.output -match 'is not healthy \(state: Stopped\)') 'recovery failure not reported'
    Assert ($r.output -notmatch 'running again') 'claimed recovery'
}

$Cases['concurrent installer run is refused'] = {
    $s = New-CurrentInstall 'locked'
    Set-State $s 'hold_lock' '1'
    $r = Invoke-Installer $s
    Assert-Fail $r 'Another OmniKey AI installer is already running'
    Assert-CallerState $r
    Assert (@($r.calls).Count -eq 0) "installer did work while locked: $($r.calls -join ' | ')"
}

$Cases['older CLI owned by another package manager is not shadowed by npm'] = {
    $s = New-CurrentInstall 'foreign-cli'
    Remove-Item (Join-Path $s 'npmprefix/omnikey.cmd')
    Copy-Item (Join-Path $Templates 'omnikey.cmd') (Join-Path $s 'bin/omnikey')
    Set-State $s 'cli_version' '1.8.20'
    $r = Invoke-Installer $s
    Assert-Fail $r 'is not managed by npm'
    Assert-NotCalled $r '^npm install'
}

$Cases['legacy data without config.json fails before any change'] = {
    foreach ($legacy in '.env', 'omnikey-selfhosted.sqlite') {
        $s = New-CurrentInstall "legacy-$legacy"
        Set-Node $s 'v20.11.0'
        Set-State $s 'winget_node_version' 'v24.11.1'
        Set-State $s 'cli_version' '1.8.20'
        Remove-Item (Join-Path $s 'home/.omnikey/config.json')
        Set-Content -LiteralPath (Join-Path $s "home/.omnikey/$legacy") -Value 'LEGACY=1'
        $r = Invoke-Installer $s
        Assert-Fail $r 'but no config\.json'
        Assert-CallerState $r
        Assert-NotCalled $r '^(winget|npm install|omnikey|elevated|download)'
        Assert ((Get-Content -Raw (Join-Path $s "home/.omnikey/$legacy")).Trim() -eq 'LEGACY=1') 'legacy file changed'
        Assert (-not (Test-Path (Join-Path $s 'home/.omnikey/config.json'))) 'config.json was created'
    }
}

$Cases['onboarding failure stops the install'] = {
    $s = New-Sandbox 'onboard-fail'
    Set-Node $s 'v22.12.0'
    Set-State $s 'latest' '1.8.30'
    Set-State $s 'onboard_fail' '1'
    $r = Invoke-Installer $s
    Assert-Fail $r 'Onboarding failed'
    Assert-NotCalled $r '^omnikey daemon'
}

$Cases['invalid config.json fails before any change'] = {
    $variants = [ordered]@{ syntax = '{ not json'; array = '[{"OMNIKEY_PORT":7172}]'; scalar = '7172'; empty = ''; port = '{"OMNIKEY_PORT":"abc"}'; range = '{"OMNIKEY_PORT":70000}'
        # Accepted by PowerShell 7's ConvertFrom-Json, rejected by Node's JSON.parse (the CLI would overwrite them).
        blockComment = '{ /* note */ "OMNIKEY_PORT":7172,"CUSTOM":"keep" }'; lineComment = "{`"OMNIKEY_PORT`":7172 // note`n}"
        trailingComma = '{"OMNIKEY_PORT":7172,"CUSTOM":["keep",],}'; singleQuote = "{'OMNIKEY_PORT':7172}"; bareKey = '{OMNIKEY_PORT:7172}'
        nan = '{"OMNIKEY_PORT":7172,"X":NaN}'; leadingZero = '{"OMNIKEY_PORT":07172}'; twoValues = '{"OMNIKEY_PORT":7172}{}' }
    foreach ($kind in $variants.Keys) {
        $s = New-CurrentInstall "bad-config-$kind"
        Set-State $s 'cli_version' '1.8.20'   # an update (and service stop) would be due
        Set-Config $s $variants[$kind]
        $r = Invoke-Installer $s
        Assert ($r.outcome -eq 'fail') "$kind config was accepted"
        Assert ($r.output -match 'not a valid JSON object|not a valid port') "$kind config: unexpected message`n$($r.output)"
        Assert-NotCalled $r '^(winget|npm install|omnikey|elevated|download)'
        Assert ([IO.File]::ReadAllText((Join-Path $s 'home/.omnikey/config.json')) -eq $variants[$kind]) "$kind config.json changed"
    }
}

$Cases['strict JSON check accepts valid configs'] = {
    $variants = [ordered]@{
        nested = "{ `"OMNIKEY_PORT`" : 7172 ,`r`n`t`"a`": [1, -2.5e+3, 0.5E-1, {`"b`": null, `"e`": {}, `"l`": []}], `"s`": `"x\`"é\\\/\n`", `"t`": true, `"f`": false }"
        noPort = '{}'
    }
    foreach ($kind in $variants.Keys) {
        $s = New-CurrentInstall "good-config-$kind"
        if ($kind -eq 'noPort') { Set-HealthyService $s 7071 }
        Set-Config $s $variants[$kind]
        $r = Invoke-Installer $s
        Assert-Ok $r
        Assert-NotCalled $r '^(npm install|omnikey (onboard|daemon)|elevated)'
        Assert ([IO.File]::ReadAllText((Join-Path $s 'home/.omnikey/config.json')) -ceq $variants[$kind]) "$kind config.json changed"
    }
}

$Cases['BOM configuration is rejected before updating and preserved byte-for-byte'] = {
    $s = New-CurrentInstall 'bom-config'
    Set-State $s 'cli_version' '1.8.20'
    $config = Join-Path $s 'home/.omnikey/config.json'
    $bytes = [byte[]](0xEF,0xBB,0xBF) + [Text.Encoding]::UTF8.GetBytes('{"OMNIKEY_PORT":7172,"CUSTOM":"keep"}')
    [IO.File]::WriteAllBytes($config, $bytes)
    $r = Invoke-Installer $s
    Assert-Fail $r 'not a valid JSON object'
    Assert-NotCalled $r '^(winget|npm install|omnikey|elevated|download)'
    Assert ([Convert]::ToBase64String([IO.File]::ReadAllBytes($config)) -eq [Convert]::ToBase64String($bytes)) 'BOM config changed'
}

$Cases['download is retried then succeeds'] = {
    $s = New-CurrentInstall 'download-retry'
    Set-InstalledApp (Get-AppDir $s) '1.22.5'
    Set-State $s 'download_failures' '2'
    $r = Invoke-Installer $s
    Assert-Ok $r
    Assert (@($r.calls -match '^download').Count -eq 3) 'expected three download attempts'
    Assert ((Get-AppVersionText (Join-Path (Get-AppDir $s) 'OmniKeyAI.exe')) -eq '1.22.7.0') 'app not updated'
}

$Cases['download keeps failing: bounded attempts and app untouched'] = {
    $s = New-CurrentInstall 'download-fail'
    Set-InstalledApp (Get-AppDir $s) '1.22.5'
    Set-State $s 'download_failures' '9'
    $r = Invoke-Installer $s @{ OMNIKEY_WINDOWS_URL = 'https://example.invalid/app.zip' }
    Assert-Fail $r 'after 3 attempts'
    Assert (@($r.calls -match '^download https://example\.invalid/app\.zip$').Count -eq 3) 'URL override not used or attempts unbounded'
    Assert ((Get-AppVersionText (Join-Path (Get-AppDir $s) 'OmniKeyAI.exe')) -eq '1.22.5.0') 'app changed'
    Assert-TempClean $s
}

$Cases['invalid payloads are rejected before touching the install'] = {
    $bad = @{
        'not-a-zip'   = { param($s) Set-Content -LiteralPath (Join-Path $s 'payload.bin') -Value '<html>error</html>' }
        'nested'      = { param($s) Set-Payload $s @{ 'sub/OmniKeyAI.exe' = (Get-FakeExe '1.22.7') } }
        'not-omnikey' = { param($s) Set-Payload $s @{ 'OmniKeyAI.exe' = (Get-FakeExe '9.9.9' 'Other.App') } }
        'no-exe'      = { param($s) Set-Payload $s @{ 'README.txt' = (Get-FakeExe '1.22.7') } }
    }
    foreach ($kind in $bad.Keys) {
        $s = New-CurrentInstall "payload-$kind"
        Set-InstalledApp (Get-AppDir $s) '1.22.5'
        & $bad[$kind] $s
        $r = Invoke-Installer $s
        Assert ($r.outcome -eq 'fail') "$kind payload was accepted"
        Assert ((Get-AppVersionText (Join-Path (Get-AppDir $s) 'OmniKeyAI.exe')) -eq '1.22.5.0') "$kind payload changed the app"
        Assert ((Get-Content -Raw (Join-Path (Get-AppDir $s) 'README.txt')).Trim() -eq 'old 1.22.5') "$kind payload changed app files"
        Assert-TempClean $s
    }
}

$Cases['failed replacement is rolled back'] = {
    $s = New-CurrentInstall 'rollback'
    $appDir = Get-AppDir $s
    Set-InstalledApp $appDir '1.22.5'
    $readme = Join-Path $s 'payload-readme.txt'
    Set-Content -LiteralPath $readme -Value 'new 1.22.7'
    Set-Payload $s @{ 'OmniKeyAI.exe' = (Get-FakeExe '1.22.7'); 'README.txt' = $readme; 'zz.dat' = $readme }
    # zz.dat sorts last, so copying it fails after OmniKeyAI.exe and README.txt were replaced.
    Set-State $s 'copy_fail_name' 'zz.dat'
    $r = Invoke-Installer $s
    Assert-Called $r '^copy denied .*zz\.dat$'
    Assert-Fail $r 'previous files were restored'
    Assert ((Get-AppVersionText (Join-Path $appDir 'OmniKeyAI.exe')) -eq '1.22.5.0') 'old executable not restored'
    Assert ((Get-Content -Raw (Join-Path $appDir 'README.txt')).Trim() -eq 'old 1.22.5') 'old README not restored'
    Assert (-not (Test-Path -LiteralPath (Join-Path $appDir 'zz.dat'))) 'partial new file left behind'
    Assert (-not (Get-ChildItem -LiteralPath $appDir -Filter '.omnikey-*' -Force)) 'backup folder left behind'
    Assert-TempClean $s
}

$Cases['new file that cannot be removed during rollback is reported, backup kept'] = {
    $s = New-CurrentInstall 'rollback-leftover'
    $appDir = Get-AppDir $s
    Set-InstalledApp $appDir '1.22.5'
    $readme = Join-Path $s 'payload-readme.txt'
    Set-Content -LiteralPath $readme -Value 'new 1.22.7'
    Set-Payload $s @{ 'OmniKeyAI.exe' = (Get-FakeExe '1.22.7'); 'README.txt' = $readme; 'extra.dat' = $readme; 'zz.dat' = $readme }
    Set-State $s 'copy_fail_name' 'zz.dat'
    Set-State $s 'remove_fail_name' 'extra.dat'   # payload-only file, copied before the failure
    $r = Invoke-Installer $s
    Assert-Called $r '^remove denied extra\.dat$'
    Assert-Fail $r 'could not be fully rolled back.*Remove these files left from the new version: extra\.dat\.'
    Assert ($r.output -notmatch 'previous files were restored') 'claimed a complete rollback'
    Assert ((Get-AppVersionText (Join-Path $appDir 'OmniKeyAI.exe')) -eq '1.22.5.0') 'old executable not restored'
    Assert (@(Get-ChildItem -LiteralPath $appDir -Filter '.omnikey-update-*' -Directory -Force).Count -eq 1) 'backup folder not kept'
}

$Cases['folder named like a payload file is never replaced'] = {
    $s = New-CurrentInstall 'payload-folder-collision'
    $appDir = Get-AppDir $s
    Set-InstalledApp $appDir '1.22.5'
    Remove-Item -LiteralPath (Join-Path $appDir 'README.txt')
    New-Item -ItemType Directory -Path (Join-Path $appDir 'README.txt') | Out-Null
    Set-Content -LiteralPath (Join-Path $appDir 'README.txt/mine.txt') -Value 'keep'
    $r = Invoke-Installer $s
    Assert-Fail $r 'README\.txt is a folder'
    Assert ((Get-Content -Raw (Join-Path $appDir 'README.txt/mine.txt')).Trim() -eq 'keep') 'folder contents lost'
    Assert ((Get-AppVersionText (Join-Path $appDir 'OmniKeyAI.exe')) -eq '1.22.5.0') 'app changed'
    Assert (-not (Get-ChildItem -LiteralPath $appDir -Filter '.omnikey-*' -Force)) 'backup folder left behind'
}

$Cases['app updated during the download is revalidated before replacing it'] = {
    foreach ($kind in 'newer', 'older') {
        $s = New-CurrentInstall "app-changed-$kind"
        $appDir = Get-AppDir $s
        Set-InstalledApp $appDir '1.22.5'
        $exe = Join-Path $appDir 'OmniKeyAI.exe'
        $swapVersion = if ($kind -eq 'newer') { '1.23.0' } else { '1.22.6' }
        Set-State $s 'download_swaps_app' "$(Get-FakeExe $swapVersion)|$exe"
        $r = Invoke-Installer $s
        if ($kind -eq 'newer') { Assert-Ok $r } else { Assert-Fail $r 'changed while the installer was running \(was v1\.22\.5, now v1\.22\.6\)' }
        Assert ((Get-AppVersionText $exe) -eq "$swapVersion.0") "$kind app was replaced"
        Assert ((Get-Content -Raw (Join-Path $appDir 'README.txt')).Trim() -eq 'old 1.22.5') "$kind app files were replaced"
        Assert-NotCalled $r '^start '
    }
}

$Cases['app that is not quit in time is left untouched'] = {
    $s = New-CurrentInstall 'app-busy'
    $appDir = Get-AppDir $s
    Set-InstalledApp $appDir '1.22.5'
    Set-State $s 'app_procs.json' (ConvertTo-Json -Compress @(@{ Id = 900; Path = (Join-Path $appDir 'OmniKeyAI.exe') }))
    $r = Invoke-Installer $s
    Assert-Fail $r 'still running'
    Assert ((Get-AppVersionText (Join-Path $appDir 'OmniKeyAI.exe')) -eq '1.22.5.0') 'app replaced while running'
    Assert-NotCalled $r '^stop-process'
}

$Cases['running copy in a custom folder is the one updated'] = {
    $s = New-CurrentInstall 'running-custom'
    Remove-Item -Recurse (Get-AppDir $s)
    $custom = Join-Path $s 'portable/OmniKey'
    Set-InstalledApp $custom '1.22.5'
    $exe = Join-Path $custom 'OmniKeyAI.exe'
    Set-State $s 'app_procs.json' (ConvertTo-Json -Compress @(@{ Id = 900; Path = $exe }))
    Set-State $s 'app_quit_after_sleeps' '0'
    $r = Invoke-Installer $s
    Assert-Ok $r
    Assert ((Get-AppVersionText $exe) -eq '1.22.7.0') 'running custom install not updated'
    Assert (-not (Test-Path (Get-AppDir $s))) 'a second copy was installed at the default location'
    Assert-Called $r ([regex]::Escape("start $exe"))
}

$Cases['OMNIKEY_WINDOWS_INSTALL_DIR: refuses unrelated folders, installs into empty ones'] = {
    $s = New-CurrentInstall 'custom-dir-unrelated'
    $custom = Join-Path $s 'custom'
    New-Item -ItemType Directory -Path $custom | Out-Null
    Set-Content -LiteralPath (Join-Path $custom 'README.txt') -Value 'mine'
    $r = Invoke-Installer $s @{ OMNIKEY_WINDOWS_INSTALL_DIR = $custom }
    Assert-Fail $r 'refusing to write into it'
    Assert ((Get-Content -Raw (Join-Path $custom 'README.txt')).Trim() -eq 'mine') 'unrelated file overwritten'

    $s = New-CurrentInstall 'custom-dir-foreign-exe'
    $custom = Join-Path $s 'custom'
    New-Item -ItemType Directory -Path $custom | Out-Null
    Copy-Item (Get-FakeExe '1.0.0' 'Other.App') (Join-Path $custom 'OmniKeyAI.exe')
    $r = Invoke-Installer $s @{ OMNIKEY_WINDOWS_INSTALL_DIR = $custom }
    Assert-Fail $r 'is not an OmniKey AI executable'

    $s = New-CurrentInstall 'custom-dir-empty'
    $custom = Join-Path $s 'custom'
    $r = Invoke-Installer $s @{ OMNIKEY_WINDOWS_INSTALL_DIR = $custom }
    Assert-Ok $r
    Assert ((Get-AppVersionText (Join-Path $custom 'OmniKeyAI.exe')) -eq '1.22.7.0') 'not installed into the custom folder'
}

# ---------- Run ----------
$failedCases = 0
$ran = 0
try {
    foreach ($name in $Cases.Keys) {
        if ($name -notlike $Filter) { continue }
        $ran++
        $script:CaseErrors = @()
        $script:AssertCount = 0
        try { & $Cases[$name] } catch { $script:CaseErrors += "threw: $($_.Exception.Message) $($_.ScriptStackTrace)" }
        # A case that checked nothing (for example one that returned early) is not a pass.
        if ($script:AssertCount -eq 0 -and -not $script:CaseErrors.Count) { $script:CaseErrors += 'ran no assertions' }
        if ($script:CaseErrors.Count) {
            $failedCases++
            Write-Host "FAIL $name" -ForegroundColor Red
            $script:CaseErrors | ForEach-Object { Write-Host "    $_" }
        } else {
            Write-Host "PASS $name" -ForegroundColor Green
        }
    }
} finally {
    Remove-Item -LiteralPath $Suite -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host "$($ran - $failedCases)/$ran cases passed."
if ($failedCases -or -not $ran) { exit 1 }

# OmniKey AI - One-line installer for Windows (Windows PowerShell 5.1+ / PowerShell 7)
#
# Usage:
#   iwr -useb https://getomnikey.com/install.ps1 | iex
#
# Safe to re-run. This script will:
#   1. Ensure Node.js (>= 22) and npm are available (installs/upgrades Node.js LTS via winget).
#   2. Install the `omnikey-cli` npm package, or update it when an older version is installed.
#   3. Run `omnikey onboard` only when no OmniKey configuration exists yet. An existing
#      ~/.omnikey/config.json, legacy .env or SQLite database is never overwritten; legacy
#      data without config.json stops the installer before anything is changed.
#   4. Make sure the OmniKey daemon (NSSM service "OmnikeyDaemon") is running on the configured
#      OMNIKEY_PORT. It is restarted after a CLI or Node.js update, started when stopped, and
#      otherwise left alone. Service changes need administrator approval (a UAC prompt).
#   5. Install or update the OmniKey AI desktop app from https://getomnikey.com/windows/download.
#      It never downgrades, and replaced files are restored if the update fails.
#
# Optional environment overrides:
#   OMNIKEY_WINDOWS_URL          Desktop app ZIP URL.
#   OMNIKEY_WINDOWS_INSTALL_DIR  Desktop app folder (default: the detected install, otherwise
#                                %LOCALAPPDATA%\Programs\OmniKeyAI).
#
# Everything runs inside a script block so that `iwr | iex` leaves the caller's session
# (preferences, variables, functions, PATH) untouched; failures are reported with a
# terminating error instead of `exit`, which would close the caller's window. Only one
# installer runs at a time per user.
& {
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # Windows PowerShell 5.1 downloads are very slow with progress bars.

# ---------- Configuration ----------
$NpmPackage    = 'omnikey-cli'
$MinNodeMajor  = 22
$ServiceName   = 'OmnikeyDaemon'
$DefaultPort   = 7071
$AppExeName    = 'OmniKeyAI.exe'
$WindowsAppUrl = if ($env:OMNIKEY_WINDOWS_URL) { $env:OMNIKEY_WINDOWS_URL } else { 'https://getomnikey.com/windows/download' }
# Same lookup as the CLI (HOME, then USERPROFILE).
$HomeDir       = if ($env:HOME) { $env:HOME } else { $env:USERPROFILE }
$OmniKeyDir    = Join-Path $HomeDir '.omnikey'
$ConfigPath    = Join-Path $OmniKeyDir 'config.json'

# ---------- Pretty output ----------
function Write-Info  ($msg) { Write-Host "==> $msg" -ForegroundColor Cyan }
function Write-Ok    ($msg) { Write-Host "[OK] $msg" -ForegroundColor Green }
function Write-Warn2 ($msg) { Write-Host "[!]  $msg" -ForegroundColor Yellow }
function Write-Err   ($msg) { Write-Host "[X]  $msg" -ForegroundColor Red }

# ---------- Helpers ----------
# Strict SemVer (optional leading 'v'); anything else, including surrounding text, is rejected.
function ConvertTo-SemVer([string]$Text) {
    if (-not $Text) { return $null }
    $t = $Text.Trim()
    if ($t -notmatch '^v?(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$') { return $null }
    try { $core = New-Object Version ([int]$Matches[1]), ([int]$Matches[2]), ([int]$Matches[3]) } catch { return $null }
    [pscustomobject]@{ Core = $core; Pre = $Matches[4]; Text = $t.TrimStart('v') }
}

# SemVer precedence: -1, 0 or 1. A release ranks above its prereleases (1.2.3 > 1.2.3-beta.1).
function Compare-SemVer($A, $B) {
    $c = $A.Core.CompareTo($B.Core)
    if ($c -ne 0) { return [Math]::Sign($c) }
    if (-not $A.Pre -and -not $B.Pre) { return 0 }
    if (-not $A.Pre) { return 1 }
    if (-not $B.Pre) { return -1 }
    $a = $A.Pre.Split('.'); $b = $B.Pre.Split('.')
    for ($i = 0; $i -lt [Math]::Min($a.Count, $b.Count); $i++) {
        $aNum = $a[$i] -match '^\d+$'; $bNum = $b[$i] -match '^\d+$'
        if ($aNum -and $bNum) { $c = ([decimal]$a[$i]).CompareTo([decimal]$b[$i]) }
        elseif ($aNum) { $c = -1 }
        elseif ($bNum) { $c = 1 }
        else { $c = [string]::CompareOrdinal($a[$i], $b[$i]) }
        if ($c -ne 0) { return [Math]::Sign($c) }
    }
    return [Math]::Sign($a.Count - $b.Count)
}

# Runs a native command and returns its exit code and stdout. stderr is discarded; Windows
# PowerShell 5.1 would otherwise turn it into terminating errors under 'Stop'.
function Invoke-Capture([string]$FilePath, [string[]]$Arguments) {
    $ErrorActionPreference = 'Continue'
    $out = & $FilePath @Arguments 2>$null
    $code = $LASTEXITCODE
    [pscustomobject]@{ Code = $code; Text = (($out | ForEach-Object { "$_" }) -join "`n").Trim() }
}

function ConvertTo-PsLiteral([string]$Value) { "'" + ($Value -replace "'", "''") + "'" }

function Update-SessionPath {
    # Pick up PATH entries added by installers (e.g. Node.js) without dropping session entries.
    $sep = [IO.Path]::PathSeparator
    $entries = @()
    foreach ($scope in 'Machine', 'User') {
        $value = [Environment]::GetEnvironmentVariable('Path', $scope)
        if ($value) { $entries += $value.Split($sep) }
    }
    if ($env:PATH) { $entries += $env:PATH.Split($sep) }
    $seen = @{}
    $result = @()
    foreach ($entry in $entries) {
        if ($entry -and -not $seen.ContainsKey($entry.ToLowerInvariant())) {
            $seen[$entry.ToLowerInvariant()] = $true
            $result += $entry
        }
    }
    $env:PATH = $result -join $sep
}

function Test-IsAdmin {
    try {
        $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
        return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    } catch { return $false }
}

# Runs PowerShell commands with administrator rights (UAC prompt when not elevated) and
# returns the exit code. Used only for the NSSM service, which requires elevation.
function Invoke-Elevated([string]$Command, [string]$Purpose) {
    $ps = if ($env:SystemRoot) { Join-Path (Join-Path (Join-Path (Join-Path $env:SystemRoot 'System32') 'WindowsPowerShell') 'v1.0') 'powershell.exe' } else { 'powershell.exe' }
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($Command))
    # -EncodedCommand runs no script file, so the execution policy is left as configured.
    $argList = @('-NoProfile', '-NonInteractive', '-EncodedCommand', $encoded)
    if (Test-IsAdmin) {
        & $ps @argList
        return $LASTEXITCODE
    }
    Write-Warn2 "Administrator approval is required to $Purpose. Approve the Windows prompt to continue."
    try {
        $proc = Start-Process -FilePath $ps -ArgumentList $argList -Verb RunAs -Wait -PassThru
    } catch {
        throw "Administrator approval was not granted, so the installer could not $Purpose. Re-run it from PowerShell opened with 'Run as administrator'."
    }
    return $proc.ExitCode
}

# ---------- Daemon service ----------
function Get-DaemonService {
    Get-CimInstance -ClassName Win32_Service -Filter "Name='$ServiceName'" -ErrorAction SilentlyContinue
}

function Stop-DaemonService {
    $svc = Get-DaemonService
    if (-not $svc -or $svc.State -eq 'Stopped') { return }
    Write-Info 'Stopping the OmniKey daemon service so its files can be updated...'
    $code = Invoke-Elevated "Stop-Service -Name '$ServiceName' -Force -ErrorAction Stop" 'stop the OmniKey daemon service'
    $RunState.ServiceStopped = $true
    for ($i = 0; $i -lt 30; $i++) {
        $svc = Get-DaemonService
        if (-not $svc -or $svc.State -eq 'Stopped') { return }
        Start-Sleep -Seconds 1
    }
    throw "The $ServiceName service did not stop (exit $code). Stop it manually and re-run the installer."
}

# Best effort after a failed update: start the service that was running before, then report
# exactly what state it ended up in.
function Restore-DaemonService([int]$Port) {
    # 'omnikey daemon' removes the service before registering it again; a failed registration
    # leaves nothing for Start-Service to start.
    $reRegister = "The $ServiceName service is no longer registered. Re-run the installer to register it again (or run 'omnikey daemon --port $Port' from PowerShell opened with 'Run as administrator')."
    if (-not (Get-DaemonService)) { Write-Err $reRegister; return }
    Write-Info "Starting the $ServiceName service again, as it was running before the failed update..."
    try { [void](Invoke-Elevated "Start-Service -Name '$ServiceName' -ErrorAction Stop" 'start the OmniKey daemon service again') }
    catch { Write-Err $_.Exception.Message }
    for ($i = 0; $i -lt 15; $i++) {
        $svc = Get-DaemonService
        if ($svc -and $svc.State -eq 'Running' -and (Test-DaemonHealth $Port)) {
            Write-Ok "The $ServiceName service is running again on port $Port."
            return
        }
        Start-Sleep -Seconds 1
    }
    if (-not $svc) { Write-Err $reRegister; return }
    Write-Err "The $ServiceName service is not healthy (state: $($svc.State)). From PowerShell opened with 'Run as administrator' run: Start-Service $ServiceName"
}

function Test-DaemonHealth([int]$Port) {
    try {
        $response = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/health" -TimeoutSec 3 -UseBasicParsing
        return ($response.status -eq 'ok')
    } catch { return $false }
}

# Owned: the port listener is a child of the running NSSM service process.
# Foreign: other listeners on the port (with their command line when readable).
function Get-DaemonState([int]$Port) {
    $svc = Get-DaemonService
    $svcPid = 0
    if ($svc -and $svc.State -eq 'Running' -and $svc.ProcessId) { $svcPid = [int]$svc.ProcessId }
    $owned = $false
    $foreign = @()
    if (Get-Command Get-NetTCPConnection -ErrorAction SilentlyContinue) {
        $pids = @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue |
            ForEach-Object { [int]$_.OwningProcess } | Sort-Object -Unique)
        foreach ($id in $pids) {
            $proc = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$id" -ErrorAction SilentlyContinue
            if ($svcPid -and $proc -and [int]$proc.ParentProcessId -eq $svcPid) {
                $owned = $true
            } else {
                $name = '?'; $commandLine = $null
                if ($proc) { $name = $proc.Name; $commandLine = $proc.CommandLine }
                $foreign += [pscustomobject]@{ Id = $id; Name = $name; CommandLine = $commandLine }
            }
        }
    } else {
        # Listener ownership cannot be inspected here; rely on the service state plus /health.
        $owned = [bool]$svcPid
    }
    [pscustomobject]@{ Owned = $owned; Healthy = (Test-DaemonHealth $Port); Foreign = $foreign }
}

# Strict RFC 8259 syntax check, matching Node's JSON.parse. ConvertFrom-Json also accepts
# comments, trailing commas, single quotes, NaN and more, which the CLI reads as an empty
# config and then overwrites. Iterative, so deep nesting cannot overflow the call stack.
function Test-StrictJson([string]$Text) {
    $pattern = '\G(?:[ \t\n\r]+|("(?:[^"\\\x00-\x1F]|\\(?:["\\/bfnrt]|u[0-9A-Fa-f]{4}))*"|-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?|true|false|null|[{}\[\]:,]))'
    $matched = [regex]::Matches($Text, $pattern)
    $length = 0
    foreach ($m in $matched) { $length += $m.Length }
    if ($length -ne $Text.Length) { return $false }
    $closers = New-Object System.Collections.Generic.Stack[string]
    $expect = 'value'   # value | key | colon | next (after a complete value)
    $opened = $false    # the previous token opened a container, which may close immediately
    foreach ($m in $matched) {
        if (-not $m.Groups[1].Success) { continue }
        $t = $m.Value
        if ($opened -and $t -eq $closers.Peek()) { [void]$closers.Pop(); $opened = $false; $expect = 'next'; continue }
        $opened = $false
        if ($expect -eq 'colon') {
            if ($t -ne ':') { return $false }
            $expect = 'value'
        } elseif ($expect -eq 'key') {
            if (-not $t.StartsWith('"')) { return $false }
            $expect = 'colon'
        } elseif ($expect -eq 'value') {
            if ($t -eq '{') { $closers.Push('}'); $expect = 'key'; $opened = $true }
            elseif ($t -eq '[') { $closers.Push(']'); $opened = $true }
            elseif ($t -match '^[}\]:,]$') { return $false }
            else { $expect = 'next' }
        } else {
            if ($closers.Count -eq 0) { return $false }
            if ($t -eq ',') { $expect = if ($closers.Peek() -eq '}') { 'key' } else { 'value' } }
            elseif ($t -ne $closers.Pop()) { return $false }
        }
    }
    return ($expect -eq 'next' -and $closers.Count -eq 0)
}

function Get-ConfiguredPort {
    if (-not (Test-Path -LiteralPath $ConfigPath)) { return $DefaultPort }
    try {
        # Match the CLI's UTF-8 JSON reader; Get-Content silently strips BOMs,
        # but the CLI would treat those files as empty and overwrite settings.
        $bytes = [IO.File]::ReadAllBytes($ConfigPath)
        $utf8 = New-Object System.Text.UTF8Encoding($false, $true)
        $raw = $utf8.GetString($bytes)
        if ($raw.Length -gt 0 -and [int]$raw[0] -eq 0xFEFF) { throw 'UTF-8 BOM is not supported by the CLI.' }
        # Checked textually too: PowerShell 7 unwraps a one-element JSON array into an object.
        if ($raw -and $raw.TrimStart().StartsWith('{') -and (Test-StrictJson $raw)) { $config = $raw | ConvertFrom-Json } else { $config = $null }
    } catch { $config = $null }
    if ($null -eq $config -or $config -isnot [System.Management.Automation.PSCustomObject]) {
        # The CLI replaces an unreadable config.json when it starts the daemon; stop before that.
        throw "$ConfigPath is not a valid JSON object. Fix or move it, then re-run the installer."
    }
    if ($null -eq $config.OMNIKEY_PORT -or "$($config.OMNIKEY_PORT)" -eq '') { return $DefaultPort }
    $port = 0
    if (-not [int]::TryParse("$($config.OMNIKEY_PORT)", [ref]$port) -or $port -lt 1 -or $port -gt 65535) {
        throw "OMNIKEY_PORT in $ConfigPath is not a valid port: $($config.OMNIKEY_PORT)"
    }
    return $port
}

# Runs before anything is changed: config.json must be a JSON object with a valid port, and
# legacy data without config.json is not onboarded over or migrated silently.
function Assert-ConfigState {
    if (Test-Path -LiteralPath $ConfigPath) { return (Get-ConfiguredPort) }
    $legacy = @()
    if (Test-Path -LiteralPath (Join-Path $OmniKeyDir '.env')) { $legacy += '.env' }
    $legacy += @(Get-ChildItem -LiteralPath $OmniKeyDir -Filter '*.sqlite' -File -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
    if ($legacy.Count -gt 0) {
        throw "Found existing OmniKey data ($($legacy -join ', ')) in $OmniKeyDir but no config.json. The installer will not onboard over it or migrate it. Back up $OmniKeyDir, restore config.json (or run 'omnikey onboard' yourself, which writes a new config.json), then re-run the installer."
    }
    return $DefaultPort
}

function Wait-DaemonHealthy([int]$Port, [int]$Seconds) {
    for ($i = 0; $i -lt $Seconds; $i++) {
        $state = Get-DaemonState $Port
        if ($state.Owned -and $state.Healthy) { return $true }
        Start-Sleep -Seconds 1
    }
    return $false
}

# Compares two configs, ignoring the keys 'omnikey daemon' sets; $false when either is unreadable.
function Test-SameUserConfig([string]$A, [string]$B) {
    $texts = @()
    foreach ($raw in $A, $B) {
        if (-not $raw -or -not (Test-StrictJson $raw)) { return $false }
        try { $obj = $raw | ConvertFrom-Json } catch { return $false }
        if ($obj -isnot [System.Management.Automation.PSCustomObject]) { return $false }
        foreach ($key in 'OMNIKEY_PORT', 'TERMINAL_PLATFORM') { $obj.PSObject.Properties.Remove($key) }
        $texts += ConvertTo-Json -InputObject $obj -Compress -Depth 100
    }
    return ($texts[0] -ceq $texts[1])
}

# The published 'omnikey daemon' rewrites config.json (normalizing OMNIKEY_PORT, adding
# TERMINAL_PLATFORM) via a temp file and rename, which also replaces the file's ACL. The
# original file is renamed aside (keeping its bytes, ACL, attributes and timestamps), the CLI
# works on a copy, and the original is renamed back afterwards, also when the CLI fails. If
# the file changed beyond those two keys meanwhile (someone else edited it), it is kept and
# the original stays next to it as a backup.
function Invoke-PreservingConfig([scriptblock]$Action) {
    if (-not (Test-Path -LiteralPath $ConfigPath -PathType Leaf)) { & $Action; return }
    $saved = "$ConfigPath.omnikey-installer-" + [guid]::NewGuid().ToString('N')
    $utf8 = New-Object System.Text.UTF8Encoding($false, $true)
    $original = $utf8.GetString([IO.File]::ReadAllBytes($ConfigPath))
    Move-Item -LiteralPath $ConfigPath -Destination $saved
    try {
        Copy-Item -LiteralPath $saved -Destination $ConfigPath
        & $Action
    } finally {
        $current = $null
        try { if (Test-Path -LiteralPath $ConfigPath) { $current = $utf8.GetString([IO.File]::ReadAllBytes($ConfigPath)) } } catch { $current = '' }
        if ($null -eq $current -or (Test-SameUserConfig $original $current)) {
            Move-Item -LiteralPath $saved -Destination $ConfigPath -Force
        } else {
            Write-Warn2 "$ConfigPath was changed by something else while the daemon was being registered; keeping it. The previous version is in $saved."
        }
    }
}

function Start-DaemonIfNeeded([string]$Cli, [bool]$Restart) {
    $port = Get-ConfiguredPort
    Write-Info "Checking the OmniKey daemon on port $port..."
    $state = Get-DaemonState $port
    if (-not $Restart -and $state.Owned -and $state.Healthy) {
        Write-Ok "Daemon is already running on port $port."
        return
    }

    $legacyPattern = 'omnikey-cli[\\/]+backend-dist[\\/]+index\.js'
    foreach ($p in $state.Foreign) {
        if (-not ($p.CommandLine -and $p.CommandLine -match $legacyPattern)) {
            throw "Port $port is in use by $($p.Name) (pid $($p.Id)), which is not the OmniKey daemon service. Stop that process or choose another port with 'omnikey set OMNIKEY_PORT <port>', then re-run."
        }
    }
    foreach ($p in $state.Foreign) {
        Write-Warn2 "Stopping an OmniKey daemon (pid $($p.Id)) that is not managed by the $ServiceName service..."
        Stop-Process -Id $p.Id -Force
    }

    # A stopped registration from the current CLI and runtime only needs starting; the CLI
    # would rewrite config.json. A registration for another port never becomes healthy here
    # and falls through to registering it again.
    $svc = Get-DaemonService
    if (-not $Restart -and $svc -and $svc.State -eq 'Stopped') {
        Write-Info "Starting the $ServiceName service on port $port..."
        [void](Invoke-Elevated "Start-Service -Name '$ServiceName' -ErrorAction Stop" 'start the OmniKey daemon service')
        if (Wait-DaemonHealthy $port 15) {
            Write-Ok "Daemon is running on port $port (service $ServiceName)."
            return
        }
        Write-Warn2 "The $ServiceName service did not become healthy on port $port; registering it again..."
    }

    if ($Restart -and $svc) { Write-Info "Restarting the OmniKey daemon service on port $port..." }
    else { Write-Info "Starting the OmniKey daemon service on port $port..." }
    # Always pass the configured port: `omnikey daemon` otherwise resets it to 7071.
    $command = @(
        '$ErrorActionPreference = ''Stop'''
        '$env:HOME = ' + (ConvertTo-PsLiteral $HomeDir)
        '$env:USERPROFILE = ' + (ConvertTo-PsLiteral $env:USERPROFILE)
        '$env:PATH = ' + (ConvertTo-PsLiteral $env:PATH)
        '& ' + (ConvertTo-PsLiteral $Cli) + " daemon --port $port --non-interactive"
        'exit $LASTEXITCODE'
    ) -join "`n"
    $cliRun = @{ Code = $null }
    Invoke-PreservingConfig { $cliRun.Code = Invoke-Elevated $command 'register and start the OmniKey daemon service' }
    $code = $cliRun.Code

    # The CLI can report service failures without a non-zero exit code, so verify the result.
    if (Wait-DaemonHealthy $port 30) {
        Write-Ok "Daemon is running on port $port (service $ServiceName)."
        return
    }
    throw "The OmniKey daemon did not become healthy on port $port ('omnikey daemon' exit $code). Check $(Join-Path $OmniKeyDir 'daemon-error.log') and re-run the installer."
}

# ---------- Node.js / npm ----------
function Get-NodeVersion {
    if (-not (Get-Command node -CommandType Application -ErrorAction SilentlyContinue)) { return $null }
    if (-not (Get-Command npm.cmd -CommandType Application -ErrorAction SilentlyContinue)) { return $null }
    if ((Invoke-Capture 'npm.cmd' @('-v')).Code -ne 0) { return $null }
    $result = Invoke-Capture 'node' @('-v')
    if ($result.Code -ne 0) { return $null }
    return (ConvertTo-SemVer $result.Text)
}

# Returns $true when Node.js was installed or upgraded.
function Install-NodeIfNeeded {
    Write-Info 'Checking Node.js and npm...'
    $version = Get-NodeVersion
    if ($version -and $version.Core.Major -ge $MinNodeMajor) {
        Write-Ok "Node.js v$($version.Text) and npm detected."
        return $false
    }
    $found = if ($version) { "v$($version.Text)" } else { 'not found' }
    $node = Get-Command node -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    foreach ($nvmDir in @($env:NVM_SYMLINK, $env:NVM_HOME)) {
        if ($node -and $nvmDir -and $node.Source.StartsWith($nvmDir, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Node.js >= $MinNodeMajor with npm is required (found $found). Node.js is managed by nvm-windows: run 'nvm install lts' and 'nvm use lts', then re-run."
        }
    }
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
        throw "Node.js >= $MinNodeMajor with npm is required (found $found) and winget is unavailable. Install Node.js LTS from https://nodejs.org/ and re-run."
    }

    Stop-DaemonService
    Write-Warn2 "Node.js >= $MinNodeMajor with npm is required (found $found). Installing Node.js LTS via winget..."
    & winget install --id OpenJS.NodeJS.LTS --exact --silent --accept-source-agreements --accept-package-agreements
    $code = $LASTEXITCODE
    Update-SessionPath
    $version = Get-NodeVersion
    if (-not $version -or $version.Core.Major -lt $MinNodeMajor) {
        $now = if ($version) { "v$($version.Text)" } else { 'no working node/npm' }
        throw "Node.js >= $MinNodeMajor with npm is still not available (winget exit $code; found $now). Install Node.js LTS from https://nodejs.org/, open a new PowerShell window and re-run."
    }
    Write-Ok "Node.js v$($version.Text) installed."
    Write-Warn2 'Open a new terminal afterwards so it picks up the updated PATH.'
    return $true
}

# ---------- omnikey-cli ----------
function Test-SameDir([string]$A, [string]$B) {
    [string]::Equals($A.TrimEnd('\', '/'), $B.TrimEnd('\', '/'), [StringComparison]::OrdinalIgnoreCase)
}

# Bounded registry lookup (npm fetch timeout/retries plus one more attempt); throws on failure.
function Get-LatestCliVersion {
    $view = $null
    for ($attempt = 1; $attempt -le 2; $attempt++) {
        $view = Invoke-Capture 'npm.cmd' @('view', $NpmPackage, 'version', '--fetch-timeout=30000', '--fetch-retries=1')
        if ($view.Code -eq 0) {
            $latest = ConvertTo-SemVer $view.Text
            if ($latest) { return $latest }
            throw "The npm registry returned an unexpected $NpmPackage version '$($view.Text)'. The CLI was not changed."
        }
        if ($attempt -lt 2) { Start-Sleep -Seconds 3 }
    }
    throw "Could not read the latest $NpmPackage version from the npm registry (npm view exit $($view.Code)). The CLI was not changed; check your network or npm registry settings and re-run."
}

# Returns the CLI path to use and whether it was installed or updated.
function Install-CliIfNeeded {
    Write-Info "Checking $NpmPackage..."
    $prefix = (Invoke-Capture 'npm.cmd' @('prefix', '-g')).Text
    if (-not $prefix) { throw "Could not determine npm's global install folder ('npm prefix -g' failed)." }
    $npmCli = Join-Path $prefix 'omnikey.cmd'
    $npmOwned = Test-Path -LiteralPath $npmCli
    $onPath = Get-Command omnikey -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($npmOwned -and $onPath -and -not (Test-SameDir (Split-Path -Parent $onPath.Source) $prefix)) {
        throw "'omnikey' on PATH is $($onPath.Source), but npm's global copy is $npmCli. Uninstall one of them (or fix the PATH order) so the installer maintains the copy you actually run, then re-run."
    }
    $cli = $null
    if ($npmOwned) { $cli = $npmCli } elseif ($onPath) { $cli = $onPath.Source }

    $installed = $null
    if ($cli) { $installed = ConvertTo-SemVer (Invoke-Capture $cli @('--version')).Text }
    $latest = Get-LatestCliVersion

    if ($installed) {
        if ((Compare-SemVer $installed $latest) -ge 0) {
            Write-Ok "$NpmPackage v$($installed.Text) is up to date (latest v$($latest.Text))."
            return [pscustomobject]@{ Path = $cli; Changed = $false }
        }
        if (-not $npmOwned) {
            throw "$NpmPackage v$($installed.Text) at $cli is not managed by npm's global folder ($prefix), so it was not updated to v$($latest.Text). Update it with the tool that installed it, or uninstall it and re-run."
        }
        Write-Info "Updating $NpmPackage v$($installed.Text) -> v$($latest.Text)..."
    } elseif ($cli -and -not $npmOwned) {
        throw "Found $cli but could not read its version. Repair or uninstall it, then re-run."
    } else {
        Write-Info "Installing $NpmPackage v$($latest.Text)..."
    }

    Stop-DaemonService   # The running daemon locks files inside the package on Windows.
    $spec = "$NpmPackage@$($latest.Text)"
    & npm.cmd install -g $spec
    if ($LASTEXITCODE -ne 0) {
        throw "npm install -g $spec failed (exit $LASTEXITCODE). See the npm output above."
    }
    $newVersion = $null
    if (Test-Path -LiteralPath $npmCli) { $newVersion = ConvertTo-SemVer (Invoke-Capture $npmCli @('--version')).Text }
    if (-not $newVersion -or (Compare-SemVer $newVersion $latest) -ne 0) {
        throw "Could not verify $NpmPackage after installing (expected $spec at $npmCli)."
    }
    if (-not (Get-Command omnikey -CommandType Application -ErrorAction SilentlyContinue)) {
        Write-Warn2 "'omnikey' is not on PATH in this window. Open a new terminal, or add $prefix to PATH."
    }
    Write-Ok "$NpmPackage v$($newVersion.Text) installed: $npmCli"
    return [pscustomobject]@{ Path = $npmCli; Changed = $true }
}

# ---------- Onboarding ----------
function Invoke-OnboardingIfFresh([string]$Cli) {
    if (Test-Path -LiteralPath $ConfigPath) {
        Write-Ok "Existing OmniKey configuration found in $OmniKeyDir; skipping onboarding."
        return
    }
    Write-Info "Starting interactive onboarding - you'll be prompted for your provider key."
    & $Cli onboard
    if ($LASTEXITCODE -ne 0) { throw "Onboarding failed (exit $LASTEXITCODE). Re-run the installer to try again." }
    if (-not (Test-Path -LiteralPath $ConfigPath)) { throw "Onboarding did not create $ConfigPath. Re-run the installer to try again." }
    Write-Ok 'Onboarding complete.'
}

# ---------- Desktop app ----------
# Returns the version of an OmniKey AI executable, or $null when missing or not OmniKey.
function Get-AppVersion([string]$Exe) {
    if (-not $Exe -or -not (Test-Path -LiteralPath $Exe -PathType Leaf)) { return $null }
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo([IO.Path]::GetFullPath($Exe))
    if ($info.ProductName -notlike 'OmniKey*') { return $null }
    $version = New-Object Version $info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart
    if ($version -eq (New-Object Version 0, 0, 0)) { return $null }
    return $version
}

function Get-ShortcutTargets {
    $dirs = @('Programs', 'CommonPrograms', 'DesktopDirectory', 'Startup') |
        ForEach-Object { [Environment]::GetFolderPath($_) } |
        Where-Object { $_ -and (Test-Path -LiteralPath $_) }
    if (-not $dirs) { return }
    try { $shell = New-Object -ComObject WScript.Shell } catch { return }
    foreach ($lnk in (Get-ChildItem -LiteralPath $dirs -Filter '*.lnk' -File -Recurse -ErrorAction SilentlyContinue)) {
        try {
            $target = $shell.CreateShortcut($lnk.FullName).TargetPath
            if ($target -and (Split-Path -Leaf $target) -eq $AppExeName) { $target }
        } catch { }
    }
}

function Find-AppInstallDir {
    if ($env:OMNIKEY_WINDOWS_INSTALL_DIR) { return [IO.Path]::GetFullPath($env:OMNIKEY_WINDOWS_INSTALL_DIR) }
    $candidates = @()
    $candidates += @(Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($AppExeName)) -ErrorAction SilentlyContinue | ForEach-Object { $_.Path })
    $candidates += @(Get-ShortcutTargets)
    $knownDirs = @()
    if ($env:LOCALAPPDATA) { $knownDirs += Join-Path (Join-Path $env:LOCALAPPDATA 'Programs') 'OmniKeyAI' }
    if ($env:ProgramFiles) { $knownDirs += Join-Path $env:ProgramFiles 'OmniKeyAI' }
    if (${env:ProgramFiles(x86)}) { $knownDirs += Join-Path ${env:ProgramFiles(x86)} 'OmniKeyAI' }
    if ($env:USERPROFILE) {
        $downloads = Join-Path $env:USERPROFILE 'Downloads'
        $knownDirs += Join-Path $downloads 'OmniKeyAI-windows'
        $knownDirs += Join-Path $downloads 'OmniKeyAI-windows-win-x64'
    }
    foreach ($dir in $knownDirs) { $candidates += Join-Path $dir $AppExeName }

    $found = @()
    foreach ($candidate in $candidates) {
        if ($candidate -and (Get-AppVersion $candidate)) {
            $dir = Split-Path -Parent ([IO.Path]::GetFullPath($candidate))
            if ($found -notcontains $dir) { $found += $dir }
        }
    }
    if ($found.Count -gt 1) {
        Write-Warn2 "Several OmniKey AI installs found; updating $($found[0]). Others: $(($found | Select-Object -Skip 1) -join ', ')"
    }
    if ($found.Count -gt 0) { return $found[0] }
    if (-not $env:LOCALAPPDATA) { throw 'Cannot choose a desktop app folder; set OMNIKEY_WINDOWS_INSTALL_DIR.' }
    return (Join-Path (Join-Path $env:LOCALAPPDATA 'Programs') 'OmniKeyAI')
}

function Get-FileMagic([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $bytes = New-Object byte[] 4
        $count = $stream.Read($bytes, 0, 4)
        return [BitConverter]::ToString($bytes, 0, $count)
    } finally { $stream.Dispose() }
}

# Downloads, unwraps and validates the app ZIP. Returns the extracted folder and its version.
function Get-AppPayload([string]$WorkDir) {
    New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null
    $download = Join-Path $WorkDir 'download.bin'
    Write-Info "Downloading the desktop app from $WindowsAppUrl..."
    for ($attempt = 1; ; $attempt++) {
        try {
            Invoke-WebRequest -Uri $WindowsAppUrl -OutFile $download -UseBasicParsing -TimeoutSec 300
            break
        } catch {
            if ($attempt -ge 3) { throw "Failed to download the desktop app from $WindowsAppUrl after $attempt attempts: $($_.Exception.Message)" }
            Write-Warn2 "Download attempt $attempt failed ($($_.Exception.Message)); retrying..."
            Start-Sleep -Seconds (2 * $attempt)
        }
    }

    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $zipPath = Join-Path $WorkDir 'payload.zip'
    if ((Get-FileMagic $download).StartsWith('1F-8B')) {
        # The download endpoint gzip-encodes the ZIP; unwrap it when the client did not.
        $in = [IO.File]::OpenRead($download)
        try {
            $gzip = New-Object IO.Compression.GZipStream($in, [IO.Compression.CompressionMode]::Decompress)
            $out = [IO.File]::Create($zipPath)
            try { $gzip.CopyTo($out) } finally { $out.Dispose(); $gzip.Dispose() }
        } finally { $in.Dispose() }
    } else {
        Move-Item -LiteralPath $download -Destination $zipPath
    }
    if ((Get-FileMagic $zipPath) -ne '50-4B-03-04') { throw "The file downloaded from $WindowsAppUrl is not a ZIP archive." }

    $payloadDir = Join-Path $WorkDir 'payload'
    New-Item -ItemType Directory -Force -Path $payloadDir | Out-Null
    try { $zip = [IO.Compression.ZipFile]::OpenRead($zipPath) } catch { throw "The desktop app download is not a valid ZIP archive: $($_.Exception.Message)" }
    try {
        foreach ($entry in $zip.Entries) {
            if (-not $entry.Name -or $entry.FullName -ne $entry.Name -or $entry.Name -match '[\\/:]' -or $entry.Name -eq '..') {
                throw "Unexpected entry '$($entry.FullName)' in the desktop app ZIP; expected files at the archive root."
            }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $payloadDir $entry.Name))
        }
    } finally { $zip.Dispose() }

    $version = Get-AppVersion (Join-Path $payloadDir $AppExeName)
    if (-not $version) { throw "The desktop app download does not contain a valid OmniKey AI $AppExeName." }
    return [pscustomobject]@{ Dir = $payloadDir; Version = $version }
}

function Get-AppProcesses([string]$Exe) {
    @(Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($AppExeName)) -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and [string]::Equals([IO.Path]::GetFullPath($_.Path), $Exe, [StringComparison]::OrdinalIgnoreCase) })
}

# Waits (bounded) for the user to quit the copy of the app being replaced; other copies are left alone.
# Returns $true when it had been running.
function Wait-AppClosed([string]$Exe) {
    if (@(Get-AppProcesses $Exe).Count -eq 0) { return $false }
    Write-Warn2 "OmniKey AI is running from $Exe. Quit it from its tray icon (right-click > Exit) so it can be updated. Waiting up to 2 minutes..."
    for ($i = 0; $i -lt 120; $i++) {
        Start-Sleep -Seconds 1
        if (@(Get-AppProcesses $Exe).Count -eq 0) { return $true }
    }
    throw "OmniKey AI is still running from $Exe, so it was not updated. Quit it from the tray icon and re-run the installer."
}

# Replaces only the files shipped in the payload, keeping backups until the new version is verified.
function Copy-AppPayload([string]$Source, [string]$Dir, [version]$Version) {
    # Only regular files are replaced; a folder (or folder link) with a payload file's name
    # would be moved into the backup and deleted with it.
    $files = @(Get-ChildItem -LiteralPath $Source -File | Sort-Object Name)
    foreach ($file in $files) {
        $dest = Join-Path $Dir $file.Name
        if (Test-Path -LiteralPath $dest -PathType Container) {
            throw "$dest is a folder, but the desktop app update needs to replace it with a file. Nothing was changed; move that folder elsewhere and re-run the installer."
        }
    }
    $backup = Join-Path $Dir ('.omnikey-update-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $backup | Out-Null
    $moved = New-Object System.Collections.Generic.List[string]
    $copied = New-Object System.Collections.Generic.List[string]
    try {
        foreach ($file in $files) {
            $dest = Join-Path $Dir $file.Name
            if (Test-Path -LiteralPath $dest) {
                Move-Item -LiteralPath $dest -Destination (Join-Path $backup $file.Name)
                $moved.Add($file.Name)
            }
            $copied.Add($file.Name)
            Copy-Item -LiteralPath $file.FullName -Destination $dest
        }
        $now = Get-AppVersion (Join-Path $Dir $AppExeName)
        if ($now -ne $Version) { throw "installed $AppExeName reports version '$now', expected $Version" }
    } catch {
        $reason = $_.Exception.Message
        $restored = $true
        foreach ($name in $copied) {
            Remove-Item -LiteralPath (Join-Path $Dir $name) -Force -ErrorAction SilentlyContinue
        }
        foreach ($name in $moved) {
            try { Move-Item -LiteralPath (Join-Path $backup $name) -Destination (Join-Path $Dir $name) -Force } catch { $restored = $false }
        }
        # New files that could not be removed are left from the failed update.
        $leftover = @($copied | Where-Object { -not $moved.Contains($_) -and (Test-Path -LiteralPath (Join-Path $Dir $_)) })
        if ($leftover.Count) { $restored = $false }
        if (-not $restored) {
            $extra = if ($leftover.Count) { " Remove these files left from the new version: $($leftover -join ', ')." } else { '' }
            throw "Desktop app update failed ($reason) and could not be fully rolled back; the previous files are in $backup.$extra"
        }
        Remove-Item -LiteralPath $backup -Recurse -Force -ErrorAction SilentlyContinue
        throw "Desktop app update failed and the previous files were restored: $reason"
    }
    Remove-Item -LiteralPath $backup -Recurse -Force -ErrorAction SilentlyContinue
}

function New-AppShortcut([string]$Exe) {
    try {
        $programs = [Environment]::GetFolderPath('Programs')
        if (-not $programs) { return }
        $lnk = Join-Path $programs 'OmniKey AI.lnk'
        if (Test-Path -LiteralPath $lnk) { return }
        $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk)
        $shortcut.TargetPath = $Exe
        $shortcut.WorkingDirectory = Split-Path -Parent $Exe
        $shortcut.Save()
    } catch {
        Write-Warn2 "Could not create a Start Menu shortcut: $($_.Exception.Message)"
    }
}

function Install-DesktopApp([string]$WorkDir) {
    Write-Info 'Checking the OmniKey AI desktop app...'
    $dir = Find-AppInstallDir
    $exe = Join-Path $dir $AppExeName
    $installed = Get-AppVersion $exe
    if (-not $installed) {
        if (Test-Path -LiteralPath $exe) {
            throw "$exe exists but is not an OmniKey AI executable; refusing to overwrite it. Set OMNIKEY_WINDOWS_INSTALL_DIR to an empty folder or an existing OmniKey AI install."
        }
        if ((Test-Path -LiteralPath $dir) -and (Get-ChildItem -LiteralPath $dir -Force | Select-Object -First 1)) {
            throw "$dir is not empty and has no OmniKey AI install; refusing to write into it. Set OMNIKEY_WINDOWS_INSTALL_DIR to an empty folder or an existing OmniKey AI install."
        }
    }

    $payload = Get-AppPayload (Join-Path $WorkDir 'app')
    if ($installed -and $installed -ge $payload.Version) {
        Write-Ok "Desktop app v$installed in $dir is up to date (download is v$($payload.Version))."
        return
    }

    $createdDir = -not (Test-Path -LiteralPath $dir)
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $probe = Join-Path $dir ('.omnikey-write-test-' + [guid]::NewGuid().ToString('N'))
    try { [IO.File]::WriteAllText($probe, ''); Remove-Item -LiteralPath $probe -Force }
    catch { throw "Cannot write to $dir. Re-run from PowerShell opened with 'Run as administrator', or set OMNIKEY_WINDOWS_INSTALL_DIR." }

    $exe = [IO.Path]::GetFullPath($exe)
    $wasRunning = Wait-AppClosed $exe
    # The app may have been updated or replaced during the download or the wait.
    $current = Get-AppVersion $exe
    if ("$current" -ne "$installed" -or (-not $current -and (Test-Path -LiteralPath $exe))) {
        if ($current -and $current -ge $payload.Version) {
            Write-Ok "Desktop app in $dir is now v$current (download is v$($payload.Version)); leaving it as is."
            return
        }
        $was = if ($installed) { "v$installed" } else { 'not installed' }
        $now = if ($current) { "v$current" } elseif (Test-Path -LiteralPath $exe) { 'not an OmniKey AI executable' } else { 'missing' }
        throw "$exe changed while the installer was running (was $was, now $now), so it was not replaced. Re-run the installer."
    }
    if ($installed) { Write-Info "Updating the desktop app v$installed -> v$($payload.Version) in $dir..." }
    else { Write-Info "Installing the desktop app v$($payload.Version) to $dir..." }
    try {
        Copy-AppPayload $payload.Dir $dir $payload.Version
    } catch {
        if ($createdDir -and -not (Get-ChildItem -LiteralPath $dir -Force | Select-Object -First 1)) {
            Remove-Item -LiteralPath $dir -Force -ErrorAction SilentlyContinue
        }
        throw
    }
    Write-Ok "Desktop app v$($payload.Version) installed in $dir."

    if (-not $installed) { New-AppShortcut $exe }
    if (-not $installed -or $wasRunning) {
        try { Start-Process -FilePath $exe; Write-Ok 'Started OmniKey AI.' }
        catch { Write-Warn2 "Could not start OmniKey AI automatically; run $exe." }
    }
}

# ---------- Main ----------
Write-Host ""
Write-Host "+==========================================+" -ForegroundColor Cyan
Write-Host "|          OmniKey AI Installer            |" -ForegroundColor Cyan
Write-Host "+==========================================+" -ForegroundColor Cyan
Write-Host ""

$failed = $false
$RunState = @{ ServiceStopped = $false }   # Set when this run stopped a running daemon service.
$port = $DefaultPort
$savedPath = $env:PATH
$savedProtocol = $null
$lock = $null
$workDir = Join-Path ([IO.Path]::GetTempPath()) ('omnikey-install-' + [guid]::NewGuid().ToString('N'))
try {
    # One installer at a time per user; a crashed run releases the mutex automatically.
    $mutex = New-Object System.Threading.Mutex($false, 'Local\OmniKeyAIInstaller')
    $acquired = $false
    try { $acquired = $mutex.WaitOne(0) } catch [System.Threading.AbandonedMutexException] { $acquired = $true }
    if (-not $acquired) {
        $mutex.Dispose()
        throw 'Another OmniKey AI installer is already running. Wait for it to finish, then re-run.'
    }
    $lock = $mutex

    try {
        $savedProtocol = [Net.ServicePointManager]::SecurityProtocol
        [Net.ServicePointManager]::SecurityProtocol = $savedProtocol -bor [Net.SecurityProtocolType]::Tls12
    } catch { $savedProtocol = $null }

    $port = Assert-ConfigState
    $runtimeChanged = Install-NodeIfNeeded
    $cli = Install-CliIfNeeded
    Invoke-OnboardingIfFresh $cli.Path
    Start-DaemonIfNeeded $cli.Path ($runtimeChanged -or $cli.Changed)
    $RunState.ServiceStopped = $false
    Install-DesktopApp $workDir

    Write-Host ""
    Write-Ok "All done!"
    Write-Host "   * CLI:    $($cli.Path)"
    Write-Host "   * Daemon: service $ServiceName (config: $ConfigPath)"
    Write-Host ""
} catch {
    $failed = $true
    Write-Err $_.Exception.Message
    if ($RunState.ServiceStopped) { Restore-DaemonService $port }
} finally {
    if ($null -ne $savedProtocol) { [Net.ServicePointManager]::SecurityProtocol = $savedProtocol }
    $env:PATH = $savedPath
    if (Test-Path -LiteralPath $workDir) { Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction SilentlyContinue }
    if ($lock) { try { $lock.ReleaseMutex() } catch { }; $lock.Dispose() }
}
if ($failed) { throw 'OmniKey AI installation did not complete. Fix the error above and re-run the installer.' }
}

# Verify actual shipped artifacts, never the unsigned --packDir input.
function Test-OmniKeyReleaseArtifacts {
    [CmdletBinding(DefaultParameterSetName = 'CertificateStore')]
    param(
        [Parameter(Mandatory, Position = 0)][string]$ReleaseDirectory,
        [Parameter(Mandatory, Position = 1)][string]$Version,
        [Parameter(Mandatory, Position = 2, ParameterSetName = 'CertificateStore')][string]$CertificateThumbprint,
        [Parameter(Mandatory, ParameterSetName = 'Azure')][string]$ExpectedSignerSubject
    )
    $ErrorActionPreference = 'Stop'
    $azure = $PSCmdlet.ParameterSetName -eq 'Azure'
    function Assert-Signature([string]$File) {
        $signature = Get-AuthenticodeSignature -LiteralPath $File
        if ($signature.Status -ne 'Valid' -or $null -eq $signature.SignerCertificate -or
            $null -eq $signature.TimeStamperCertificate) { throw "Signature verification failed for $([IO.Path]::GetFileName($File))." }
        $eku = @($signature.SignerCertificate.EnhancedKeyUsageList.ObjectId)
        if ($eku -notcontains '1.3.6.1.5.5.7.3.3' -or
            (-not $azure -and $signature.SignerCertificate.Thumbprint -ne $CertificateThumbprint) -or
            ($azure -and $signature.SignerCertificate.Subject -cne $ExpectedSignerSubject)) {
            throw "Signature verification failed for $([IO.Path]::GetFileName($File)). Publisher or code-signing usage mismatch."
        }
    }
    function Assert-Identity($Archive, [string]$EntryName) {
        $entries = @($Archive.Entries | Where-Object FullName -CEQ $EntryName)
        if ($entries.Count -ne 1 -or $entries[0].Length -gt 65536) { throw "Invalid package identity entry: $EntryName" }
        $reader = [IO.StreamReader]::new($entries[0].Open())
        try { [xml]$identity = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $metadata = $identity.package.metadata
        if ($metadata.id -cne 'OmniKeyDesktop' -or $metadata.version -cne $Version -or
            $metadata.channel -cne 'win' -or $metadata.mainExe -cne 'OmniKey.Windows.exe') { throw 'Package identity/version mismatch.' }
    }
    $setup = Join-Path $ReleaseDirectory 'OmniKeyDesktop-win-Setup.exe'
    $portable = Join-Path $ReleaseDirectory 'OmniKeyDesktop-win-Portable.zip'
    $manifestPath = Join-Path $ReleaseDirectory 'releases.win.json'
    foreach ($required in @($setup, $portable, $manifestPath)) {
        if (-not (Test-Path -LiteralPath $required -PathType Leaf)) { throw 'Installer, portable ZIP or update feed is missing.' }
    }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $full = @($manifest.Assets | Where-Object { $_.Version -eq $Version -and $_.Type -eq 'Full' })
    if ($full.Count -ne 1) { throw 'The update feed must advertise exactly one full package for the packaged version.' }
    $asset = $full[0]
    $fileName = [string]$asset.FileName
    if ($fileName -cne "OmniKeyDesktop-$Version-full.nupkg" -or $asset.PackageId -cne 'OmniKeyDesktop') { throw 'Invalid full-package filename or identity in update feed.' }
    $packagePath = Join-Path $ReleaseDirectory $fileName
    if (-not (Test-Path -LiteralPath $packagePath -PathType Leaf)) { throw 'The advertised full package is missing.' }
    $listed = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($feedAsset in $manifest.Assets) {
        $name = [string]$feedAsset.FileName
        if ($feedAsset.PackageId -cne 'OmniKeyDesktop' -or [string]$feedAsset.Version -notmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z' -or
            $feedAsset.Type -cnotin @('Full','Delta') -or
            $name -cne "OmniKeyDesktop-$($feedAsset.Version)-$($feedAsset.Type.ToLowerInvariant()).nupkg" -or -not $listed.Add($name)) {
            throw 'Invalid or duplicate asset in update feed.'
        }
        $path = Join-Path $ReleaseDirectory $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw 'A feed package is missing.' }
        if ([string]$feedAsset.SHA256 -notmatch '\A[0-9a-fA-F]{64}\z' -or [string]$feedAsset.SHA1 -notmatch '\A[0-9a-fA-F]{40}\z' -or
            [string]$feedAsset.Size -notmatch '\A[1-9][0-9]*\z' -or
            [string]$feedAsset.Size -ne [string](Get-Item -LiteralPath $path).Length -or
            (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $feedAsset.SHA256 -or
            (Get-FileHash -LiteralPath $path -Algorithm SHA1).Hash -ne $feedAsset.SHA1) { throw 'Package hash/size does not match update feed.' }
    }
    foreach ($package in Get-ChildItem -LiteralPath $ReleaseDirectory -Filter '*.nupkg' -File) {
        if (-not $listed.Contains($package.Name)) { throw 'An unlisted update package exists.' }
    }
    $verifyDirectory = Join-Path ([IO.Path]::GetTempPath()) ('omnikey-verify-' + [guid]::NewGuid().ToString('N'))
    try {
        New-Item -ItemType Directory -Path $verifyDirectory | Out-Null
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        Assert-Signature $setup
        $layouts = @(
            @{ Path=$packagePath; Identity='OmniKeyDesktop.nuspec'; Executables=@('lib/app/OmniKey.Windows.exe','lib/app/OmniKey AI_ExecutionStub.exe','lib/app/Squirrel.exe') },
            @{ Path=$portable; Identity='current/sq.version'; Executables=@('current/OmniKey.Windows.exe','OmniKey AI.exe','Update.exe') }
        )
        foreach ($layout in $layouts) {
            $archive = [IO.Compression.ZipFile]::OpenRead($layout.Path)
            try {
                Assert-Identity $archive $layout.Identity
                $executables = @($archive.Entries | Where-Object { $_.FullName.EndsWith('.exe', [StringComparison]::OrdinalIgnoreCase) })
                if ($executables.Count -ne $layout.Executables.Count) { throw 'Unexpected executable set in shipped artifact.' }
                foreach ($entryName in $layout.Executables) {
                    $entries = @($executables | Where-Object FullName -CEQ $entryName)
                    if ($entries.Count -ne 1) { throw "Expected exactly one executable at $entryName." }
                    # Fixed output filename: never extract archive-controlled paths.
                    $executable = Join-Path $verifyDirectory ([IO.Path]::GetFileName($entryName))
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($entries[0], $executable, $true)
                    Assert-Signature $executable
                }
                $appDirectory = if ($layout.Identity -eq 'OmniKeyDesktop.nuspec') { 'lib/app/' } else { 'current/' }
                $managedApp = @($archive.Entries | Where-Object FullName -CEQ ($appDirectory + 'OmniKey.Windows.dll'))
                if ($managedApp.Count -ne 1) { throw 'The managed application DLL is missing or duplicated.' }
                foreach ($entry in @($archive.Entries | Where-Object { $_.FullName.StartsWith($appDirectory + 'OmniKey', [StringComparison]::OrdinalIgnoreCase) -and $_.FullName.EndsWith('.dll', [StringComparison]::OrdinalIgnoreCase) })) {
                    $dll = Join-Path $verifyDirectory ([IO.Path]::GetFileName($entry.FullName))
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $dll, $true)
                    Assert-Signature $dll
                }
            } finally { $archive.Dispose() }
        }
    } finally {
        if (Test-Path -LiteralPath $verifyDirectory) { Remove-Item -LiteralPath $verifyDirectory -Recurse -Force }
    }
}

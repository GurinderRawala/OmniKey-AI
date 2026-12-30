# Verify shipped artifacts, not the unsigned --packDir input. Velopack signs a copy.
function Test-OmniKeyReleaseArtifacts {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$ReleaseDirectory,
        [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$CertificateThumbprint
    )
    $ErrorActionPreference = 'Stop'
    $manifestPath = Join-Path $ReleaseDirectory 'releases.win.json'
    $setup = @(Get-ChildItem -LiteralPath $ReleaseDirectory -File -Filter '*Setup.exe')
    if ($setup.Count -ne 1 -or -not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        throw 'Installer or update feed is missing.'
    }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $full = @($manifest.Assets | Where-Object { $_.Version -eq $Version -and $_.Type -eq 'Full' })
    if ($full.Count -ne 1) { throw 'The update feed must advertise exactly one full package for the packaged version.' }
    $fileName = [string]$full[0].FileName
    if ([string]::IsNullOrWhiteSpace($fileName) -or $fileName -match '[/\\:]' -or
        -not $fileName.EndsWith('.nupkg', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Invalid full-package filename in update feed.'
    }
    $packagePath = Join-Path $ReleaseDirectory $fileName
    if (-not (Test-Path -LiteralPath $packagePath -PathType Leaf)) { throw 'The advertised full package is missing.' }
    $verifyDirectory = Join-Path $ReleaseDirectory ('.verify-' + [guid]::NewGuid().ToString('N'))
    $archive = $null
    try {
        New-Item -ItemType Directory -Path $verifyDirectory | Out-Null
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($packagePath)
        # Pinned Velopack 1.2.161 stores the signed payload under lib/app.
        # Extract only the exact executable; never expand untrusted archive paths.
        $entries = @($archive.Entries | Where-Object { $_.FullName -eq 'lib/app/OmniKey.Windows.exe' })
        if ($entries.Count -ne 1) { throw 'The full package must contain exactly one main executable at lib/app/OmniKey.Windows.exe.' }
        $executable = Join-Path $verifyDirectory 'OmniKey.Windows.exe'
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entries[0], $executable)
        $archive.Dispose(); $archive = $null
        foreach ($file in @($setup[0].FullName, $executable)) {
            $signature = Get-AuthenticodeSignature -LiteralPath $file
            if ($signature.Status -ne 'Valid' -or $null -eq $signature.SignerCertificate -or
                $signature.SignerCertificate.Thumbprint -ne $CertificateThumbprint) {
                throw "Signature verification failed for $([IO.Path]::GetFileName($file)). No artifacts may be published."
            }
        }
    }
    finally {
        if ($null -ne $archive) { $archive.Dispose() }
        if (Test-Path -LiteralPath $verifyDirectory) { Remove-Item -LiteralPath $verifyDirectory -Recurse -Force }
    }
}

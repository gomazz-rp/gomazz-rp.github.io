param(
    [Parameter(Mandatory = $true)][string]$Zip,
    [Parameter(Mandatory = $true)][string]$Repository,
    [string]$Tag = 'game-8.0',
    [string]$Name = 'gomazing-8.0.zip',
    [long]$PartBytes = 2000000000,
    [string]$Output = 'dist\release',
    [string]$Server = 'Launcher\server.json',
    [string]$Title = '',
    [string]$Notes = 'Gomazing 8.0 game archive',
    [switch]$Clobber,
    [switch]$SkipUpload
)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

function Invoke-Gh {
    param([string[]]$Arguments, [switch]$Quiet)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if ($Quiet) { & gh @Arguments 2>&1 | Out-Null }
        else { & gh @Arguments 2>&1 | ForEach-Object { Write-Host $_ } }
        return $LASTEXITCODE
    } finally { $ErrorActionPreference = $previous }
}

if ($Repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw 'Repository must be owner/repo.' }
if ($Tag -notmatch '^[A-Za-z0-9._-]+$') { throw 'Invalid tag.' }
if ($Name -notmatch '^[A-Za-z0-9._-]+$') { throw 'Invalid asset name.' }
if ($PartBytes -le 0 -or $PartBytes -ge 2147483648) { throw 'PartBytes must be positive and under 2 GiB (2147483648).' }

$zipPath = (Resolve-Path -LiteralPath $Zip).Path
$zipInfo = Get-Item -LiteralPath $zipPath
$configPath = Join-Path $PSScriptRoot $Server
$config = Get-Content -Raw -Encoding UTF8 -LiteralPath $configPath | ConvertFrom-Json
if ($zipInfo.Length -ne [long]$config.ArchiveBytes) {
    throw "ZIP size $($zipInfo.Length) does not match ArchiveBytes $($config.ArchiveBytes) in $Server."
}

$outDir = Join-Path $PSScriptRoot $Output
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
Get-ChildItem -LiteralPath $outDir -Filter "$Name.part*" -File | Remove-Item -Force

$parts = New-Object System.Collections.ArrayList
$whole = [System.Security.Cryptography.SHA256]::Create()
$source = [System.IO.File]::OpenRead($zipPath)
try {
    $buffer = New-Object byte[] (4 * 1024 * 1024)
    [long]$remaining = $zipInfo.Length
    $index = 1
    while ($remaining -gt 0) {
        $take = [Math]::Min($PartBytes, $remaining)
        $partName = "$Name.part$index"
        $partPath = Join-Path $outDir $partName
        $hash = [System.Security.Cryptography.SHA256]::Create()
        $target = [System.IO.FileStream]::new($partPath, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None, 1048576)
        try {
            [long]$left = $take
            while ($left -gt 0) {
                $want = [int][Math]::Min([long]$buffer.Length, $left)
                $read = $source.Read($buffer, 0, $want)
                if ($read -le 0) { throw "Unexpected end of ZIP while writing $partName." }
                $target.Write($buffer, 0, $read)
                [void]$hash.TransformBlock($buffer, 0, $read, $buffer, 0)
                [void]$whole.TransformBlock($buffer, 0, $read, $buffer, 0)
                $left -= $read
            }
        } finally { $target.Dispose() }
        [void]$hash.TransformFinalBlock([byte[]]@(), 0, 0)
        $hashHex = ([BitConverter]::ToString($hash.Hash)).Replace('-', '')
        $hash.Dispose()
        [void]$parts.Add([pscustomobject]@{
            Url = "https://github.com/$Repository/releases/download/$Tag/$partName"
            Bytes = [long]$take
            Sha256 = $hashHex
        })
        Write-Host ("Part {0}: {1:N0} bytes, SHA-256 {2}" -f $partName, $take, $hashHex)
        $remaining -= $take
        $index++
    }
} finally { $source.Dispose() }
[void]$whole.TransformFinalBlock([byte[]]@(), 0, 0)
$wholeHex = ([BitConverter]::ToString($whole.Hash)).Replace('-', '')
$whole.Dispose()
if ($wholeHex -ne ([string]$config.Sha256).ToUpperInvariant()) {
    throw "SHA-256 of $zipPath does not match Sha256 in $Server. Update ArchiveBytes, UnpackedBytes and Sha256 and run Manifest first."
}

if (-not $SkipUpload) {
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw 'GitHub CLI (gh) is required. Install it and run gh auth login.' }
    $exists = (Invoke-Gh -Arguments @('release', 'view', $Tag, '--repo', $Repository) -Quiet) -eq 0
    if (-not $exists) {
        $releaseTitle = if ($Title) { $Title } else { "Gomazing $Tag" }
        $code = Invoke-Gh -Arguments @('release', 'create', $Tag, '--repo', $Repository, '--title', $releaseTitle, '--notes', $Notes)
        if ($code -ne 0) { throw 'gh release create failed.' }
    }
    foreach ($part in $parts) {
        $partName = [System.IO.Path]::GetFileName(([uri]$part.Url).AbsolutePath)
        $partPath = Join-Path $outDir $partName
        for ($attempt = 1; $attempt -le 3; $attempt++) {
            $arguments = @('release', 'upload', $Tag, $partPath, '--repo', $Repository)
            if ($Clobber) { $arguments += '--clobber' }
            $code = Invoke-Gh -Arguments $arguments
            if ($code -eq 0) { break }
            if ($attempt -eq 3) { throw "Failed to upload $partName." }
            Write-Host "Upload of $partName failed, retrying..."
            Start-Sleep -Seconds (5 * $attempt)
        }
    }
}

$partArray = @($parts)
if ($config.PSObject.Properties['Parts']) { $config.Parts = $partArray }
else { $config | Add-Member -NotePropertyName Parts -NotePropertyValue $partArray }
[System.IO.File]::WriteAllText($configPath, ($config | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
Write-Host "Updated $Server with $($parts.Count) part(s). Run Manifest and build.ps1 next."

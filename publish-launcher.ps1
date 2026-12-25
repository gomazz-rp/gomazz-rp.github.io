param(
    [Parameter(Mandatory = $true)][string]$Repository,
    [string]$Tag = 'launcher-0.2.1',
    [string]$Version = '0.2.1',
    [string]$Exe = 'dist\Sergevsk Online.exe',
    [string]$Setup = 'dist\Sergevsk-Online-Setup.exe',
    [string]$ExeName = 'Sergevsk-Online.exe',
    [string]$UpdatesFile = 'обновления.txt',
    [string]$Branch = 'main',
    [string]$GameVersion = '',
    [string]$Title = '',
    [string]$Notes = 'Sergevsk Online launcher',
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
if ($Version -notmatch '^[0-9]+(\.[0-9]+){0,2}$') { throw 'Version must look like 0.2.1.' }
if ($ExeName -notmatch '^[A-Za-z0-9._-]+$') { throw 'Invalid asset name.' }

$exePath = (Resolve-Path -LiteralPath $Exe).Path
$outDir = Join-Path $PSScriptRoot 'dist\launcher-release'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$exeAsset = Join-Path $outDir $ExeName
Copy-Item -LiteralPath $exePath -Destination $exeAsset -Force
$assets = @($exeAsset)
$setupAsset = $null
$setupAsset = (Resolve-Path -LiteralPath $Setup).Path
$assets += $setupAsset

if (-not $SkipUpload) {
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw 'GitHub CLI (gh) is required. Install it and run gh auth login.' }
    $exists = (Invoke-Gh -Arguments @('release', 'view', $Tag, '--repo', $Repository) -Quiet) -eq 0
    if (-not $exists) {
        $releaseTitle = if ($Title) { $Title } else { "Sergevsk Online launcher $Version" }
        $code = Invoke-Gh -Arguments @('release', 'create', $Tag, '--repo', $Repository, '--title', $releaseTitle, '--notes', $Notes, '--draft', '--prerelease')
        if ($code -ne 0) { throw 'gh release create failed.' }
    }
    foreach ($asset in $assets) {
        $name = [System.IO.Path]::GetFileName($asset)
        for ($attempt = 1; $attempt -le 3; $attempt++) {
            $arguments = @('release', 'upload', $Tag, $asset, '--repo', $Repository)
            if ($Clobber) { $arguments += '--clobber' }
            $code = Invoke-Gh -Arguments $arguments
            if ($code -eq 0) { break }
            if ($attempt -eq 3) { throw "Failed to upload $name." }
            Write-Host "Upload of $name failed, retrying..."
            Start-Sleep -Seconds (5 * $attempt)
        }
    }
    $release = & gh release view $Tag --repo $Repository --json assets
    if ($LASTEXITCODE) { throw 'Could not verify uploaded release assets.' }
    $uploaded = ($release | ConvertFrom-Json).assets
    foreach ($asset in $assets) {
        $local = Get-Item -LiteralPath $asset
        $remote = $uploaded | Where-Object name -CEQ $local.Name
        $digest = 'sha256:' + (Get-FileHash -LiteralPath $asset -Algorithm SHA256).Hash
        if ($remote.state -ne 'uploaded' -or $remote.size -ne $local.Length -or $remote.digest -ne $digest) {
            throw "Uploaded asset does not match local file: $($local.Name)"
        }
    }
    $code = Invoke-Gh -Arguments @('release', 'edit', $Tag, '--repo', $Repository, '--draft=false', '--prerelease')
    if ($code -ne 0) { throw 'Could not publish the launcher release.' }
    foreach ($asset in $assets) {
        $name = [IO.Path]::GetFileName($asset)
        $public = "https://github.com/$Repository/releases/download/$Tag/$name"
        & curl.exe --fail --silent --show-error --location --head --retry 4 --max-time 60 --output NUL $public
        if ($LASTEXITCODE) { throw "Public download unavailable: $name" }
    }
}

$config = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot 'Launcher\server.json') | ConvertFrom-Json
if (-not $GameVersion) { $GameVersion = [string]$config.GameVersion }

$updatesPath = Join-Path $PSScriptRoot $UpdatesFile
$lines = New-Object System.Collections.Generic.List[string]
if (Test-Path -LiteralPath $updatesPath) {
    foreach ($line in [System.IO.File]::ReadAllLines($updatesPath, [Text.Encoding]::UTF8)) { [void]$lines.Add($line) }
}
while ($lines.Count -lt 4) { [void]$lines.Add('') }
$lines[0] = $Version
$lines[1] = $GameVersion
$lines[2] = "https://github.com/$Repository/releases/download/$Tag/$ExeName"
if (-not $lines[3]) { $lines[3] = "https://raw.githubusercontent.com/$Repository/$Branch/game.json" }
[System.IO.File]::WriteAllLines($updatesPath, $lines.ToArray(), [Text.UTF8Encoding]::new($false))

Write-Host "Published launcher $Version to $Repository tag $Tag ($($assets.Count) asset(s)). Updated $UpdatesFile."

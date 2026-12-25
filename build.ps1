param(
    [string]$Website,
    [switch]$SkipInstaller
)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$settings = Join-Path $PSScriptRoot 'Launcher\server.json'
$config = Get-Content -Raw -Encoding UTF8 -LiteralPath $settings | ConvertFrom-Json
if ($Website) {
    if (([uri]$Website).Scheme -ne 'https') { throw 'Expected an HTTPS website URL.' }
    $config.Website = $Website
    [IO.File]::WriteAllText($settings, ($config | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
}
dotnet run --project Tests -c Release
if ($LASTEXITCODE) {throw 'Tests failed'}
dotnet run --project UiTests -c Release
if ($LASTEXITCODE) {throw 'UI tests failed'}
dotnet publish Launcher -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o dist
if ($LASTEXITCODE) {throw 'Publish failed'}
Get-Item -LiteralPath '.\dist\Sergevsk Online.exe' | Select-Object FullName, Length
if (-not $SkipInstaller) {
    $iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -First 1).Source
    if (-not $iscc) {
        foreach ($candidate in @(
            (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
            'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
            'C:\Program Files\Inno Setup 6\ISCC.exe')) {
            if (Test-Path -LiteralPath $candidate) { $iscc = $candidate; break }
        }
    }
    if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) not found. Install Inno Setup or pass -SkipInstaller.' }
    & $iscc (Join-Path $PSScriptRoot 'installer\Gomazing.iss')
    if ($LASTEXITCODE) { throw 'Installer build failed' }
    Get-Item -LiteralPath '.\dist\Sergevsk-Online-Setup.exe' | Select-Object FullName, Length
}

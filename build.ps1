param(
    [string]$Website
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
Get-Item -LiteralPath '.\dist\Gomazing 8.0.exe' | Select-Object FullName, Length

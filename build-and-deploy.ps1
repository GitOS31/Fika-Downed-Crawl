param(
    [string]$SptDir = "C:\SPT",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) {
    $dotnet = "dotnet"
}

$proj = Join-Path $PSScriptRoot "FikaDownedCrawl\FikaDownedCrawl.csproj"
$targetDir = Join-Path $SptDir "BepInEx\plugins\FikaDownedCrawl"

Write-Host "Building FikaDownedCrawl ($Configuration)..." -ForegroundColor Cyan
& $dotnet build $proj -c $Configuration -p:SptDir="$SptDir"
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }

New-Item -ItemType Directory -Force -Path $targetDir | Out-Null
Copy-Item -Force (Join-Path $PSScriptRoot "FikaDownedCrawl\bin\$Configuration\FikaDownedCrawl.dll") "$targetDir\FikaDownedCrawl.dll"

Write-Host "Deployed -> $targetDir\FikaDownedCrawl.dll" -ForegroundColor Green
Get-ChildItem $targetDir | Select-Object Name, Length, LastWriteTime

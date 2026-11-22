# Builds the installer: dist\ColorProfileKeeper-Setup-<version>.exe
# Needs Inno Setup 6:  winget install JRSoftware.InnoSetup
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

# 1. Publish the app without the .NET runtime. The installer downloads the shared
#    .NET Desktop Runtime if the PC doesn't have it yet (see [Code] in the .iss).
Remove-Item dist -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish ColorProfileKeeper.csproj -c Release -r win-x64 --self-contained false -o dist\app
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# 2. Find the Inno Setup compiler (winget may install it per-user or machine-wide).
$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 not found. Install it with: winget install JRSoftware.InnoSetup" }

# 3. Compile the installer script, using the version exactly as written in the csproj.
$version = ([xml](Get-Content ColorProfileKeeper.csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> in ColorProfileKeeper.csproj" }
& $iscc "/DAppVersion=$version" installer\ColorProfileKeeper.iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed" }

Get-ChildItem dist\*.exe | ForEach-Object { "Built $($_.FullName) ($([math]::Round($_.Length / 1MB, 1)) MB)" }

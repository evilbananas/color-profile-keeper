# Builds the installer: dist\ColorProfileKeeper-Setup-<version>.exe
# Needs Inno Setup 6:  winget install JRSoftware.InnoSetup
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

# 1. Publish the app without the .NET runtime. The installer downloads the shared
#    .NET Desktop Runtime if the PC doesn't have it yet (see [Code] in the .iss).
Remove-Item dist -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish src\ColorProfileKeeper.csproj -c Release -r win-x64 --self-contained false -o dist\app
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# 2. Find the Inno Setup compiler. winget may install it per-user or machine-wide, and the folder name has the major
#    version in it ("Inno Setup 6"), so take the newest version found in any of those places.
$iscc = @("$env:LOCALAPPDATA\Programs", ${env:ProgramFiles(x86)}, $env:ProgramFiles) |
    Where-Object { $_ } |
    ForEach-Object { Get-ChildItem -Path $_ -Filter 'Inno Setup *' -Directory -ErrorAction SilentlyContinue } |
    Where-Object { Test-Path (Join-Path $_.FullName 'ISCC.exe') } |
    Sort-Object { [int]($_.Name -replace '\D', '') } -Descending |
    ForEach-Object { Join-Path $_.FullName 'ISCC.exe' } |
    Select-Object -First 1
if (-not $iscc) { throw "Inno Setup not found. Install it with: winget install JRSoftware.InnoSetup" }

# 3. Compile the installer script, using the version exactly as written in the csproj.
$version = ([xml](Get-Content src\ColorProfileKeeper.csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> in ColorProfileKeeper.csproj" }
& $iscc "/DAppVersion=$version" installer\ColorProfileKeeper.iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed" }

Get-ChildItem dist\*.exe | ForEach-Object { "Built $($_.FullName) ($([math]::Round($_.Length / 1MB, 1)) MB)" }

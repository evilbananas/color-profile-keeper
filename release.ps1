# Sets a new version, commits and tags it, and pushes. The tag starts .github\workflows\release.yml.
# Usage: ./release.ps1 <x.y.z | patch | minor | major>
param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$csproj = Join-Path $PSScriptRoot 'src\ColorProfileKeeper.csproj'
$text = [IO.File]::ReadAllText($csproj)
$match = [regex]::Match($text, '<Version>(\d+)\.(\d+)\.(\d+)</Version>')
if (-not $match.Success) { throw "No x.y.z <Version> in ColorProfileKeeper.csproj" }
$current = $match.Value -replace '</?Version>'
$major, $minor, $patch = 1..3 | ForEach-Object { [int]$match.Groups[$_].Value }

$new = switch ($Version) {
    'major' { "$($major + 1).0.0" }
    'minor' { "$major.$($minor + 1).0" }
    'patch' { "$major.$minor.$($patch + 1)" }
    default {
        if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Use x.y.z, patch, minor or major, not '$Version'" }
        $Version
    }
}
if ([version]$new -le [version]$current) { throw "v$new isn't newer than the current version $current" }
if ((git branch --show-current) -ne 'main') { throw "Release from main" }
if (git status --porcelain) { throw "Commit or stash your changes first" }

# Check against GitHub, not just this clone. A tag pushed from elsewhere, or commits merged there, would make the
# push below fail after the bump is already committed and tagged here.
git fetch --quiet --tags origin
if ($LASTEXITCODE -ne 0) { throw "git fetch failed" }
if (git tag --list "v$new") { throw "Tag v$new already exists" }
if ((git rev-parse HEAD) -ne (git rev-parse origin/main)) { throw "main isn't in step with origin/main. Pull or push first." }

dotnet build $csproj -c Release
if ($LASTEXITCODE -ne 0) { throw "Build failed" }

[IO.File]::WriteAllText($csproj, $text.Replace($match.Value, "<Version>$new</Version>"))
git commit -q -m "Bump version to v$new" -- $csproj
if ($LASTEXITCODE -ne 0) { throw "git commit failed" }
git tag "v$new"
if ($LASTEXITCODE -ne 0) { throw "git tag failed. The version bump is committed but not tagged." }
git push --atomic origin HEAD "v$new"
if ($LASTEXITCODE -ne 0) { throw "Push failed. The commit and tag v$new are still local." }

"Pushed v$new. The release workflow builds the installer and publishes it."

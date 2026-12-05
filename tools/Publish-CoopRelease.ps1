<#
.SYNOPSIS
    Builds SR2MP and publishes it as a co-op release that every player's game downloads at startup.

.DESCRIPTION
    1. Pushes the current commit to the co-op fork (remote "coop").
    2. Builds SR2MP.dll in Release from a clean copy of that commit, with a fresh co-op build number
       (UTC yyyyMMddHHmm). Uncommitted changes in your checkout are never part of a release, so you
       can keep working while publishing.
    3. Creates the GitHub release "coop-<build>" with SR2MP.dll attached.
    4. Copies that same DLL into your own game's Mods folder (unless -SkipLocalInstall), because only
       identical builds can play together: a build you make yourself won't let the others join you.

.EXAMPLE
    .\tools\Publish-CoopRelease.ps1 -Notes "Pod blueprint notifications for everyone"
#>
param(
    [string]$Notes = "",
    [string]$Repository = "CasperClarke/SlimeRancher2Multiplayer",
    [string]$Remote = "coop",
    [string]$ModsFolder = "C:\Program Files (x86)\Steam\steamapps\common\Slime Rancher 2\Mods",
    # Don't copy the released DLL into your own Mods folder.
    [switch]$SkipLocalInstall
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Invoke-Checked([string]$what, [scriptblock]$block) {
    # Windows PowerShell 5.1 turns anything a program writes to stderr (git's progress output, for
    # one) into an error, which "Stop" would abort on. The exit code is what tells failure apart.
    $ErrorActionPreference = "Continue"
    & $block 2>&1 | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)" }
}

if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw "The GitHub CLI (gh) is not installed." }

if (git status --porcelain) {
    Write-Warning "You have uncommitted changes. They are NOT included: the release is built from the last commit."
}

$remotes = git remote
if ($remotes -notcontains $Remote) {
    Write-Host "Adding remote '$Remote' -> https://github.com/$Repository.git"
    Invoke-Checked "git remote add" { git remote add $Remote "https://github.com/$Repository.git" }
}

$branch = git rev-parse --abbrev-ref HEAD
$sha = git rev-parse HEAD
Write-Host "Pushing $branch ($($sha.Substring(0, 8))) to $Remote..."
Invoke-Checked "git push" { git push $Remote "HEAD:refs/heads/$branch" }

$build = (Get-Date).ToUniversalTime().ToString("yyyyMMddHHmm")
$tag = "coop-$build"
$snapshot = Join-Path ([System.IO.Path]::GetTempPath()) "sr2mp-release-$build"
# The updater looks for an asset named exactly SR2MP.dll, so the file keeps that name.
$outDir = Join-Path $root "SR2MP\bin\CoopRelease\$tag"
$dll = Join-Path $outDir "SR2MP.dll"

Write-Host "Building co-op build $build from a clean copy of $($sha.Substring(0, 8))..."
Invoke-Checked "git worktree add" { git worktree add --detach $snapshot $sha }
try {
    # The game's libraries are not in git; the build needs a copy of them.
    Copy-Item (Join-Path $root "SR2MP\libraries") (Join-Path $snapshot "SR2MP\libraries") -Recurse

    Invoke-Checked "dotnet build" {
        dotnet build (Join-Path $snapshot "SR2MP\SR2MP.csproj") -c Release -nologo -v q -clp:ErrorsOnly "-p:CoopBuild=$build"
    }

    $built = Join-Path $snapshot "SR2MP\bin\Release\net6.0\SR2MP.dll"
    if (-not (Test-Path $built)) { throw "Built DLL not found at $built" }

    New-Item -ItemType Directory -Force $outDir | Out-Null
    Copy-Item $built $dll -Force
}
finally {
    git worktree remove --force $snapshot
    if (Test-Path $snapshot) { Remove-Item $snapshot -Recurse -Force -ErrorAction SilentlyContinue }
}

if (-not $Notes) { $Notes = (git log -1 --pretty=%s) }

Write-Host "Creating release $tag on $Repository..."
# Windows PowerShell 5.1 passes quotation marks inside an argument to programs unescaped, which split
# the notes into several arguments; a file keeps them whole.
$notesFile = Join-Path ([System.IO.Path]::GetTempPath()) "sr2mp-release-notes-$build.md"
[System.IO.File]::WriteAllText($notesFile, $Notes, (New-Object System.Text.UTF8Encoding $false))
try {
    Invoke-Checked "gh release create" {
        gh release create $tag $dll --repo $Repository --target $sha --title "Co-op build $build" --notes-file $notesFile
    }
}
finally {
    Remove-Item $notesFile -ErrorAction SilentlyContinue
}

if (-not $SkipLocalInstall) {
    if (Get-Process SlimeRancher2 -ErrorAction SilentlyContinue) {
        Write-Warning "The game is running, so your own Mods folder was not updated. Copy $dll there after closing it."
    } elseif (Test-Path $ModsFolder) {
        Copy-Item $dll (Join-Path $ModsFolder "SR2MP.dll") -Force
        Write-Host "Installed the released DLL in $ModsFolder"
    } else {
        Write-Warning "Mods folder not found at $ModsFolder; copy $dll there yourself."
    }
}

Write-Host ""
Write-Host "Published $tag. Players get it the next time they start the game."
Write-Host "Released DLL (to hand out manually): $dll"

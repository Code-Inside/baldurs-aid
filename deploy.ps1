<#
.SYNOPSIS
    Publishes the locally built site/ folder to GitHub Pages.

.DESCRIPTION
    The generated images and texts are not part of the repository, so the site cannot be built by a
    GitHub workflow. This script pushes a copy of site/ as a single commit to the Pages branch instead.
    The branch is overwritten on every run, so it never accumulates history.

    Run the build first:  dotnet run -c Release --project src/BaldursAid -- build
    One-time setup on GitHub:  Settings > Pages > Deploy from a branch > gh-pages, folder / (root)
    The custom domain comes from site/CNAME: GitHub drops the domain if the branch has no CNAME file.

.PARAMETER Remote
    Name of a git remote, or the URL of a repository (to keep the generated files out of this one).

.PARAMETER Branch
    Branch that GitHub Pages serves.
#>
param(
    [string]$Remote = "origin",
    [string]$Branch = "gh-pages"
)

$ErrorActionPreference = "Stop"

function Invoke-Git {
    git @args
    if ($LASTEXITCODE -ne 0) { throw "git $($args -join ' ') failed" }
}

$site = Join-Path $PSScriptRoot "site"
if (-not (Test-Path (Join-Path $site "data.js"))) {
    throw "site/data.js is missing. Run the build first."
}

$url = git -C $PSScriptRoot remote get-url $Remote 2>$null
if ($LASTEXITCODE -ne 0) { $url = $Remote }

$staging = Join-Path ([IO.Path]::GetTempPath()) "baldurs-aid-pages"
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
Copy-Item $site $staging -Recurse
New-Item (Join-Path $staging ".nojekyll") -ItemType File | Out-Null   # serve the files as they are, without Jekyll

try {
    Invoke-Git -C $staging init --quiet --initial-branch $Branch
    Invoke-Git -C $staging add --all
    Invoke-Git -C $staging commit --quiet --message "Publish site"
    Invoke-Git -C $staging push --force $url "${Branch}:${Branch}"
    Write-Host "Published site/ to $url ($Branch)."
}
finally {
    Remove-Item $staging -Recurse -Force
}

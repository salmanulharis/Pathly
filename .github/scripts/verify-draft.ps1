# The last check before a draft becomes public. The workflow runs it after the owner's approval, so it trusts nothing that
# was found before: it reads main, the checklist and the draft again. It changes nothing itself.
param([Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
$repository = if ($env:GITHUB_REPOSITORY) { $env:GITHUB_REPOSITORY } else { 'salmanulharis/Pathly' }

function Read-Main {
    git fetch --quiet origin '+refs/heads/main:refs/remotes/origin/main'
    if ($LASTEXITCODE) { throw 'The current state of main could not be read.' }
    git rev-parse refs/remotes/origin/main
}
function Read-Draft {
    $answer = gh api "repos/$repository/releases?per_page=100"
    if ($LASTEXITCODE) { throw 'The draft could not be read.' }
    $all = ($answer -join "`n") | ConvertFrom-Json
    $found = @($all | ForEach-Object { $_ } | Where-Object { $_.tag_name -eq "v$Version" })
    if ($found.Count -ne 1) { throw "There must be exactly one draft of $Version, but there are $($found.Count)." }
    $found[0]
}
# Everything about a draft that decides what would be published.
function Get-Print($draft) {
    (@($draft.id, $draft.draft, $draft.prerelease, $draft.target_commitish) + @($draft.assets | Sort-Object name | ForEach-Object { $_.name, $_.id, $_.size, $_.digest, $_.updated_at })) -join '|'
}

# 1. The approval belongs to the commit the run was started from. If main moved on, it may be out of date.
$run = git rev-parse HEAD
$main = Read-Main
if ($main -ne $run) {
    $what = @(git diff --name-only $run $main) -join ', '
    throw "main has changed since this run was started ($what). Start a new run, so that the approval covers it."
}

# 2. The checklist, completely, as it is now.
$hardware = & "$PSScriptRoot\hardware.ps1"
$commit = $hardware.Commit
$built = git show -s --format=%cs $commit
if ($LASTEXITCODE) { throw "The commit $commit from the checklist doesn't exist." }
& "$PSScriptRoot\check-approval.ps1" -Version $Version -Publish -NotBefore $built

# 3. The source. Only texts, tests and checks may be newer than the packages.
git merge-base --is-ancestor $commit $main
if ($LASTEXITCODE) { throw "The packages were built from $commit, which isn't part of main." }
$changed = @(git diff --name-only $commit $main | Where-Object { $_ -notmatch '^(docs/|website/|tests/|README\.md$|\.github/)' -or $_ -match '^\.github/(workflows/|scripts/get-inno-setup\.ps1$)' })
if ($changed) { throw "Changed since the packages were built, so they have to be built and tested again: $($changed -join ', ')" }

# 4. The draft: the tested files from the tested commit, and nothing else.
$draft = Read-Draft
if (-not $draft.draft -or $draft.prerelease) { throw "v$Version isn't a draft of a final release." }
if ($draft.target_commitish -ne $commit) { throw "The draft was built from $($draft.target_commitish), but the files that were tested from $commit." }
$packages = "Pathly-$Version-Lightweight-x64.zip", "Pathly-$Version-Portable-x64.zip", "Pathly-$Version-Setup-x64.exe"
if (Compare-Object $packages @($hardware.Files.Keys)) { throw 'The checklist must name exactly the three packages of this version, with their checksums.' }
$difference = Compare-Object ($packages + 'SHA256SUMS.txt') @($draft.assets.name)
if ($difference) { throw "The draft has missing or unexpected files: $($difference.InputObject -join ', ')" }

# 5. Their content. SHA256SUMS.txt alone proves nothing: whoever replaces a package can replace it too.
if (Test-Path $Folder) { throw "$Folder already exists. The files have to be downloaded afresh." }
New-Item -ItemType Directory $Folder | Out-Null
gh release download "v$Version" --repo $repository --dir $Folder
if ($LASTEXITCODE) { throw 'The files of the draft could not be downloaded.' }
$sums = @{}
foreach ($line in Get-Content "$Folder\SHA256SUMS.txt") { $hash, $name = $line -split '  ', 2; $sums["$name"] = $hash }
if (Compare-Object $packages @($sums.Keys)) { throw 'SHA256SUMS.txt must list exactly the three packages.' }
foreach ($name in $packages) {
    $hash = (Get-FileHash "$Folder\$name" -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $hardware.Files[$name]) { throw "$name isn't the file that was tested." }
    if ($hash -ne $sums[$name]) { throw "$name doesn't match SHA256SUMS.txt." }
    if ("sha256:$hash" -ne ($draft.assets | Where-Object name -eq $name).digest) { throw "$name doesn't match the checksum GitHub has for it." }
}

# 6. All of this took a while, so look once more.
if ((Read-Main) -ne $main) { throw 'main changed during these checks. Start a new run.' }
if ((Get-Print (Read-Draft)) -ne (Get-Print $draft)) { throw 'The draft changed during these checks. Start a new run.' }
"The draft of $Version may be published: 12 checks approved, 3 packages are the tested ones, built from $commit."

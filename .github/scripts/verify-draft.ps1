# Checks the draft release on GitHub: the right files, unchanged, and built from source that is still current.
# Changes nothing. Needs gh, signed in with write access, because nobody else can see a draft.
param([Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
$release = gh release view "v$Version" --json isDraft,isPrerelease,tagName,targetCommitish,assets | ConvertFrom-Json
if ($LASTEXITCODE -or -not $release) { throw "There is no draft for $Version. Run the workflow with the stage 'draft' first." }
if (-not $release.isDraft -or $release.isPrerelease) { throw "v$Version isn't a draft of a final release." }

$packages = "Pathly-$Version-Lightweight-x64.zip", "Pathly-$Version-Portable-x64.zip", "Pathly-$Version-Setup-x64.exe"
$difference = Compare-Object ($packages + 'SHA256SUMS.txt') @($release.assets.name)
if ($difference) { throw "The draft has missing or unexpected files: $($difference.InputObject -join ', ')" }

New-Item -ItemType Directory -Force $Folder | Out-Null
gh release download "v$Version" --dir $Folder --clobber
if ($LASTEXITCODE) { throw 'The files of the draft could not be downloaded.' }
$sums = @{}
foreach ($line in Get-Content "$Folder\SHA256SUMS.txt") { $hash, $name = $line -split '  ', 2; $sums[$name] = $hash }
if ($sums.Count -ne 3) { throw 'SHA256SUMS.txt must list the three packages.' }
foreach ($name in $packages) {
    if ((Get-FileHash "$Folder\$name" -Algorithm SHA256).Hash -ne $sums[$name]) { throw "$name doesn't match its checksum." }
}

# Texts may change while a draft is being tested, the program may not.
$commit = $release.targetCommitish
if ($commit -notmatch '^[0-9a-f]{40}$') { throw "The draft names '$commit' instead of an exact commit." }
git merge-base --is-ancestor $commit HEAD
if ($LASTEXITCODE) { throw "The draft was built from $commit, which isn't part of this branch." }
$changed = @(git diff --name-only $commit HEAD | Where-Object { $_ -notmatch '^(docs/|website/|README\.md$)' })
if ($changed) { throw "Changed since the draft was built, so it has to be built and tested again: $($changed -join ', ')" }
"The draft of $Version is intact: 3 packages match their checksums, built from $commit."

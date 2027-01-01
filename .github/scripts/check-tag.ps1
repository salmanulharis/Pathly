# Decides whether a pushed tag may become a release. From 1.0.0 on, docs/HARDWARE-CHECKLIST.md has to be complete as well.
param([Parameter(Mandatory)][string]$Tag)
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path "$PSScriptRoot\..\.."

# 1. The tag.
if ($Tag -cnotmatch '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z') { throw "'$Tag' is not a version tag like v1.0.0." }
if ($env:GITHUB_REF -cne "refs/tags/$Tag") { throw "This run was started by $env:GITHUB_REF, not by the tag $Tag." }
$version = $Tag.Substring(1)
$head = git rev-parse HEAD
$target = gh api "repos/$env:GITHUB_REPOSITORY/commits/tags/$Tag" --jq .sha
if ($LASTEXITCODE) { throw "GitHub could not be asked for the tag $Tag." }
if ($target -ne $head) { throw "$Tag points to $target, but this run uses $head." }

# 2. Its commit.
git fetch --quiet origin '+refs/heads/main:refs/remotes/origin/main'
if ($LASTEXITCODE) { throw 'The current state of main could not be read.' }
git merge-base --is-ancestor $head refs/remotes/origin/main
if ($LASTEXITCODE) { throw "$Tag points to $head, which isn't part of main." }
$current = ([xml](Get-Content "$repo\Directory.Build.props")).Project.PropertyGroup[0].Version
if ($current -cne $version) { throw "Directory.Build.props says $current, not $version." }
$null = & "$PSScriptRoot\release-text.ps1" # refuses if the release notes don't have this version

# 3. Nothing is replaced. Drafts are only listed for a token that may write.
$answer = gh api "repos/$env:GITHUB_REPOSITORY/releases?per_page=100"
if ($LASTEXITCODE) { throw 'GitHub could not be asked for the existing releases.' }
$existing = @(($answer -join "`n") | ConvertFrom-Json | ForEach-Object { $_ } | Where-Object { $_.tag_name -eq $Tag })
if ($existing) { throw "There is already a $(if ($existing[0].draft) { 'draft' } else { 'release' }) for $Tag." }

if ([version]$version -lt [version]'1.0.0') { "$Tag may be built, as a pre-release."; return }

# 4. The checks on real equipment, done with a build of a commit that has the same program.
$hardware = & "$PSScriptRoot\hardware.ps1"
if ($hardware.Approved -cne $version) { throw "docs/HARDWARE-CHECKLIST.md does not approve $version for release." }
$missing = @($hardware.Checks | Where-Object { -not $_.IsDone })
if ($missing) { throw "These checks on real equipment aren't done: $(($missing | ForEach-Object { "$($_.Number) $($_.What) ($($_.Result))" }) -join '; ')." }
$tested = $hardware.Commit
if (-not $tested) { throw 'docs/HARDWARE-CHECKLIST.md does not name the tested commit.' }
git merge-base --is-ancestor $tested $head
if ($LASTEXITCODE) { throw "The tested commit $tested isn't part of $Tag." }
$changed = @(git -C $repo diff --name-only --no-renames $tested $head -- src installer publish.ps1 Directory.Build.props)
if ($LASTEXITCODE) { throw "The changes since the tested commit $tested could not be read." }
if ($changed) { throw "Changed since the tested commit, so the checks have to be done again: $($changed -join ', ')" }
# A check from before that commit wasn't done with it. All days are UTC.
$first = [DateTimeOffset]::FromUnixTimeSeconds([long](git show -s --format=%ct $tested)).UtcDateTime.Date; $last = [DateTime]::UtcNow.Date
$misdated = @($hardware.Checks | Where-Object { $_.Date -and ($_.Date -lt $first -or $_.Date -gt $last) })
if ($misdated) { throw "These checks are dated before the tested commit ($($first.ToString('yyyy-MM-dd'))), or in the future (UTC): $(($misdated | ForEach-Object { "$($_.Number) $($_.What) ($($_.Date.ToString('yyyy-MM-dd')))" }) -join '; ')." }
"$Tag may be built: all $($hardware.Checks.Count) checks are done, with $tested."

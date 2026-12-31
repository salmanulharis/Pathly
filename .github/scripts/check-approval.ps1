# Decides whether a version may be prepared as a draft or, with -Publish, made public.
param([Parameter(Mandatory)][string]$Version, [switch]$Publish)
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path "$PSScriptRoot\..\.."
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "'$Version' is not a version number like 1.0.0." }
if ($env:GITHUB_REF -and $env:GITHUB_REF -ne 'refs/heads/main') { throw 'Releases are made from main only.' }

$current = ([xml](Get-Content "$repo\Directory.Build.props")).Project.PropertyGroup[0].Version
if ($current -ne $Version) { throw "Directory.Build.props says $current, not $Version." }

if ($env:GH_TOKEN) {
    $tags = gh api "repos/$env:GITHUB_REPOSITORY/git/matching-refs/tags/v$Version" --jq '.[].ref'
    if ($LASTEXITCODE) { throw 'Could not ask GitHub for the existing versions.' }
    if ($tags -contains "refs/tags/v$Version") { throw "v$Version has already been released." }
}
if (-not $Publish) { "$Version can be prepared as a draft."; return }

$hardware = & "$PSScriptRoot\hardware.ps1"
if ($hardware.Approved -ne $Version) { throw "docs/HARDWARE-CHECKLIST.md does not approve $Version for release." }
$isBeta = [version]$Version -lt [version]'1.0.0'
$missing = @($hardware.Checks | Where-Object { -not $_.IsDone })
if ($missing -and -not $isBeta) { throw "These checks on real equipment aren't done: $(($missing | ForEach-Object { "$($_.Number) $($_.What) ($($_.Result))" }) -join '; ')." }
# A check from before the packages were built wasn't done with them. All days are UTC.
$first = $hardware.Built.Date; $last = [DateTime]::UtcNow.Date
$misdated = @($hardware.Checks | Where-Object { $_.Date -and ($_.Date -lt $first -or $_.Date -gt $last) })
if ($misdated -and -not $isBeta) { throw "These checks are dated before the packages were built ($($first.ToString('yyyy-MM-dd'))), or in the future (UTC): $(($misdated | ForEach-Object { "$($_.Number) $($_.What) ($($_.Date.ToString('yyyy-MM-dd')))" }) -join '; ')." }
"$Version is approved."

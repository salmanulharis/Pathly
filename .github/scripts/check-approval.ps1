# Stops a release that nobody has approved after the checks on real hardware.
param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path "$PSScriptRoot\..\.."
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "'$Version' is not a version number like 1.0.0." }
if ($env:GITHUB_REF -and $env:GITHUB_REF -ne 'refs/heads/main') { throw 'Releases are made from main only.' }

$current = ([xml](Get-Content "$repo\Directory.Build.props")).Project.PropertyGroup[0].Version
if ($current -ne $Version) { throw "Directory.Build.props says $current, not $Version." }

$record = [regex]::Matches((Get-Content "$repo\docs\HARDWARE-CHECKLIST.md" -Raw), '(?m)^Approved for release: (\S+)\s*$')
if ($record.Count -ne 1 -or $record[0].Groups[1].Value -ne $Version) { throw "docs/HARDWARE-CHECKLIST.md does not approve $Version for release." }

if ($env:GH_TOKEN) {
    gh api "repos/$env:GITHUB_REPOSITORY/git/matching-refs/tags/v$Version" --jq '.[].ref' | Where-Object { $_ -eq "refs/tags/v$Version" } | ForEach-Object { throw "v$Version has already been released." }
    if ($LASTEXITCODE) { throw 'Could not ask GitHub for the existing versions.' }
}
"$Version is approved."

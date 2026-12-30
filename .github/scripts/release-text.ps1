# Puts together the text of a release: what changed, taken from docs/RELEASE-NOTES.md, and how to install and check it.
param([Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path "$PSScriptRoot\..\.."
$version = ([xml](Get-Content "$repo\Directory.Build.props")).Project.PropertyGroup[0].Version
$notes = [IO.File]::ReadAllText("$repo\docs\RELEASE-NOTES.md").Replace("`r`n", "`n")
$changes = [regex]::Match($notes, "(?ms)^## $([regex]::Escape($version))\n(.+?)(?=^## |\z)")
if (-not $changes.Success) { throw "docs/RELEASE-NOTES.md has no section for $version." }
$text = $changes.Groups[1].Value.Trim() + "`n`n" + [IO.File]::ReadAllText("$PSScriptRoot\release-text.md").Replace("`r`n", "`n").Replace('{version}', $version)
[IO.File]::WriteAllText([IO.Path]::Combine((Get-Location).Path, $Out), $text)

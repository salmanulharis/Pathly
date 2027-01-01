# Puts together the text of a release: what is new, from docs/RELEASE-NOTES.md, how to install and check it, and the
# results on real hardware exactly as the checklist has them. Without -Out it returns the text.
param([string]$Out)
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path "$PSScriptRoot\..\.."
$version = ([xml](Get-Content "$repo\Directory.Build.props")).Project.PropertyGroup[0].Version
$notes = [IO.File]::ReadAllText("$repo\docs\RELEASE-NOTES.md").Replace("`r`n", "`n")
$changes = [regex]::Match($notes, "(?ms)^## $([regex]::Escape($version))(?: [^\n]*)?\n((?!## ).+?)(?=^## |\z)")
if (-not $changes.Groups[1].Value.Trim()) { throw "docs/RELEASE-NOTES.md has no section for $version, or it is empty." }

$hardware = & "$PSScriptRoot\hardware.ps1"
$done = @($hardware.Checks | Where-Object IsDone).Count
$table = @("$done of $($hardware.Checks.Count) checks are complete.", '', '| Check | Result |', '|---|---|') + @($hardware.Checks | ForEach-Object { "| $($_.What) | $($_.Result) |" })
$body = [IO.File]::ReadAllText("$PSScriptRoot\release-text.md").Replace("`r`n", "`n").Replace('{version}', $version).Replace('{hardware}', $table -join "`n")
$text = $changes.Groups[1].Value.Trim() + "`n`n" + $body
if ($Out) { [IO.File]::WriteAllText([IO.Path]::Combine((Get-Location).Path, $Out), $text) } else { $text }

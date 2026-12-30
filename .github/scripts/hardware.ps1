# Reads docs/HARDWARE-CHECKLIST.md: the approved version, the files that were tested, and the result of every check.
$text = [IO.File]::ReadAllText((Resolve-Path "$PSScriptRoot\..\..\docs\HARDWARE-CHECKLIST.md")).Replace("`r`n", "`n")
$approved = [regex]::Matches($text, '(?m)^Approved for release: (\S+)[ \t]*$')
if ($approved.Count -ne 1) { throw 'The checklist needs exactly one line "Approved for release: <version or none>".' }
$commit = [regex]::Matches($text, '(?m)^Tested files were built from: ([0-9a-f]{40})[ \t]*$')
if ($commit.Count -ne 1) { throw 'The checklist needs exactly one line "Tested files were built from: <full commit>".' }
$files = @{}
foreach ($line in [regex]::Matches($text, '(?m)^Tested file: ([0-9a-f]{64})  (\S+)[ \t]*$')) { $files[$line.Groups[2].Value] = $line.Groups[1].Value }

# Only one way to write "passed" counts, so a half-finished or old result can't be mistaken for one.
$checks = @([regex]::Matches($text, '(?m)^\| (\d+) \| ([^|]+) \| ([^|]*) \|') | ForEach-Object {
    $what = $_.Groups[2].Value.Trim(); $result = $_.Groups[3].Value.Trim()
    $passed = [regex]::Match($result, '^Passed, (\d{4}-\d\d-\d\d), \S')
    $contradicts = $result -match '(?i)\b(open|failed|simulated|pending|partly|skipped|not tested)\b'
    [pscustomobject]@{
        Number = [int]$_.Groups[1].Value; What = $what; Result = $result
        Date = $(if ($passed.Success) { $passed.Groups[1].Value })
        IsDone = -not $contradicts -and ($passed.Success -or ($what -eq 'Windows 10' -and $result -eq 'Not claimed'))
    }
})
if (($checks.Number -join ',') -ne ((1..12) -join ',')) { throw 'The checklist must contain the checks 1 to 12, in order.' }
[pscustomobject]@{ Approved = $approved[0].Groups[1].Value; Commit = $commit[0].Groups[1].Value; Files = $files; Checks = $checks }

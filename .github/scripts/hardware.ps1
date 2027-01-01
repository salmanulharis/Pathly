# Reads docs/HARDWARE-CHECKLIST.md: the approved version, the commit that was tested, and the result of every check.
$text = [IO.File]::ReadAllText((Resolve-Path "$PSScriptRoot\..\..\docs\HARDWARE-CHECKLIST.md")).Replace("`r`n", "`n")
$approved = [regex]::Matches($text, '(?m)^Approved for release: (\S+)[ \t]*$')
if ($approved.Count -ne 1) { throw 'The checklist needs exactly one line "Approved for release: <version or none>".' }
$commit = [regex]::Matches($text, '(?m)^Tested commit: ([0-9a-f]{40}|none)[ \t]*$')
if ($commit.Count -ne 1) { throw 'The checklist needs exactly one line "Tested commit: <full commit or none>".' }

$culture = [Globalization.CultureInfo]::InvariantCulture
# Only one way to write "passed" counts, so a half-finished or old result can't be mistaken for one.
$checks = @([regex]::Matches($text, '(?m)^\| (\d+) \| ([^|]+) \| ([^|]*) \|') | ForEach-Object {
    $what = $_.Groups[2].Value.Trim(); $result = $_.Groups[3].Value.Trim()
    $passed = [regex]::Match($result, '^Passed, ([0-9]{4}-[0-9]{2}-[0-9]{2}), \S')
    $day = [DateTime]::MinValue
    $isPassed = $passed.Success -and [DateTime]::TryParseExact($passed.Groups[1].Value, 'yyyy-MM-dd', $culture, 'None', [ref]$day) # 2027-02-30 isn't a day
    $contradicts = $result -match '(?i)\b(open|failed|simulated|pending|partly|skipped|not tested)\b'
    [pscustomobject]@{
        Number = [int]$_.Groups[1].Value; What = $what; Result = $result
        Date = $(if ($isPassed) { $day })
        IsDone = -not $contradicts -and ($isPassed -or ($what -eq 'Windows 10' -and $result -eq 'Not claimed'))
    }
})
if (($checks.Number -join ',') -ne ((1..15) -join ',')) { throw 'The checklist must contain the checks 1 to 15, in order.' }
[pscustomobject]@{ Approved = $approved[0].Groups[1].Value; Commit = $(if ($commit[0].Groups[1].Value -ne 'none') { $commit[0].Groups[1].Value }); Checks = $checks }

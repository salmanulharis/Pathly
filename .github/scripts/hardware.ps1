# Reads docs/HARDWARE-CHECKLIST.md: the approved version, and the result of every check.
$text = [IO.File]::ReadAllText((Resolve-Path "$PSScriptRoot\..\..\docs\HARDWARE-CHECKLIST.md")).Replace("`r`n", "`n")
$approved = [regex]::Matches($text, '(?m)^Approved for release: (\S+)[ \t]*$')
if ($approved.Count -ne 1) { throw 'The checklist needs exactly one line "Approved for release: <version or none>".' }
$checks = @([regex]::Matches($text, '(?m)^\| (\d+) \| ([^|]+) \| ([^|]+) \|') | ForEach-Object {
    $what = $_.Groups[2].Value.Trim(); $result = $_.Groups[3].Value.Trim()
    [pscustomobject]@{
        Number = [int]$_.Groups[1].Value; What = $what; Result = $result
        IsDone = ($result -match '^Passed\b' -and $result -notmatch '(?i)\bopen\b|\bfailed\b|\bsimulated\b|\bnot tested\b') -or ($what -eq 'Windows 10' -and $result -match '^Not claimed\b')
    }
})
if (($checks.Number -join ',') -ne ((1..12) -join ',')) { throw 'The checklist must contain the checks 1 to 12, in order.' }
[pscustomobject]@{ Approved = $approved[0].Groups[1].Value; Checks = $checks }

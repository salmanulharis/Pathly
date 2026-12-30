# Writes the result of a test run to the summary page of the workflow.
param([Parameter(Mandatory)][string]$Trx)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Trx)) { '### Tests did not run' >> $env:GITHUB_STEP_SUMMARY; return }
$run = ([xml](Get-Content $Trx -Raw)).TestRun
$tests = @($run.Results.UnitTestResult)
$count = { param($outcome) @($tests | Where-Object outcome -eq $outcome).Count }
$lines = @("### Tests: $(& $count 'Passed') passed, $(& $count 'Failed') failed, $(& $count 'NotExecuted') skipped", '')
foreach ($test in $tests | Where-Object outcome -eq 'Failed') { $lines += "- **Failed:** $($test.testName)", '', '```', $test.Output.ErrorInfo.Message, '```' }
foreach ($test in $tests | Where-Object outcome -eq 'NotExecuted') { $lines += "- Skipped: $($test.testName). $($test.Output.ErrorInfo.Message)" }
$lines >> $env:GITHUB_STEP_SUMMARY
$lines

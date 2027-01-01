# Tests the release gate with a made-up repository, a made-up draft and a stand-in for gh. Nothing contacts GitHub.
# Run by Pathly.Tests, or directly: powershell -ExecutionPolicy Bypass -File tests/release-gate.ps1
$ErrorActionPreference = 'Stop'
$source = Resolve-Path "$PSScriptRoot\.."
$root = Join-Path ([IO.Path]::GetTempPath()) "PathlyTests\gate-$([guid]::NewGuid().ToString('N'))"
# Global, because the gate calls the stand-in below from scripts of its own.
$global:failed = 0
foreach ($name in 'GITHUB_REF', 'GITHUB_TOKEN') { Remove-Item "Env:$name" -ErrorAction SilentlyContinue }
$env:GITHUB_REPOSITORY = 'example/pathly'; $env:GH_TOKEN = 'not a real one'
$env:GIT_CONFIG_NOSYSTEM = '1'; $env:GIT_CONFIG_GLOBAL = Join-Path $root 'no-settings'
$packages = 'Pathly-1.0.0-Portable-x64.zip', 'Pathly-1.0.0-Lightweight-x64.zip', 'Pathly-1.0.0-Setup-x64.exe'
$betaPackages = 'Pathly-0.9.0-Portable-x64.zip', 'Pathly-0.9.0-Lightweight-x64.zip', 'Pathly-0.9.0-Setup-x64.exe'

# Made from a commit that is a week older. The checks are dated today, unless a test says otherwise.
$global:day = [DateTime]::UtcNow.Date.AddDays(-3); $global:buildTime = $day.AddHours(12)
function Format-Day($offset) { $day.AddDays($offset).ToString('yyyy-MM-dd') }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
function Write-Zip($path, $text) {
    $zip = [IO.Compression.ZipFile]::Open($path, 'Create')
    try {
        $entry = $zip.CreateEntry('Pathly.exe'); $entry.LastWriteTime = [DateTimeOffset]::new($buildTime.AddMinutes(-1), [TimeSpan]::Zero)
        $writer = [IO.StreamWriter]::new($entry.Open()); $writer.Write($text); $writer.Dispose()
    } finally { $zip.Dispose() }
}
function Write-Text($path, $text) { New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null; [IO.File]::WriteAllText($path, $text) }
function Get-Sha($path) { (Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Save-Commit($folder, $message) {
    git -C $folder add -A; git -C $folder -c user.name=Test -c user.email=test@example.com commit --quiet --allow-empty -m $message
    if ($LASTEXITCODE) { throw 'The test repository could not be prepared.' }
    git -C $folder rev-parse HEAD
}
# Someone pushes to main from another computer.
function Push-Change([scriptblock]$change) { & $change $global:other; [void](Save-Commit $global:other 'Change'); git -C $global:other push --quiet origin HEAD:main }
function Edit-Checklist($folder, $from, $to) {
    $file = "$folder\docs\HARDWARE-CHECKLIST.md"; $text = [IO.File]::ReadAllText($file); $new = [regex]::Replace($text, $from, $to)
    if ($new -eq $text) { throw "The test changed nothing: $from" }
    [IO.File]::WriteAllText($file, $new)
}
function Update-Asset($name, $content) {
    Write-Text "$global:remote\$name" $content
    $asset = $global:draft.assets | Where-Object name -eq $name
    $asset.digest = "sha256:$(Get-Sha "$global:remote\$name")"; $asset.id += 1000
}

# Stands in for GitHub. onRead lets something happen just before the draft is read for the n-th time.
function gh {
    $global:LASTEXITCODE = 0
    $line = $args -join ' '
    if ($line -match 'matching-refs/tags/') { return $global:tags }
    if ($line -match '^api repos/example/pathly/releases\?per_page=100$') {
        $global:reads++
        if ($global:onRead[$global:reads]) { & $global:onRead[$global:reads] }
        return ConvertTo-Json @($global:releases) -Depth 5
    }
    if ($line -match '^release download v\d+\.\d+\.\d+ --repo example/pathly --dir (.+)$') { Copy-Item "$global:remote\*" $Matches[1]; return }
    throw "The gate called gh in an unexpected way: $line"
}

# A repository and packages for which everything is in order. Made once, every test gets a copy.
$template = Join-Path $root 'template'
function New-Template {
    $remote = "$template\assets"; $other = "$template\other"
    git init --quiet --bare --initial-branch=main "$template\origin.git"
    git init --quiet --initial-branch=main $other; git -C $other remote add origin '../origin.git'
    Copy-Item "$source\.github" "$other\.github" -Recurse
    Write-Text "$other\Directory.Build.props" '<Project><PropertyGroup><Version>1.0.0</Version></PropertyGroup><PropertyGroup /></Project>'
    Write-Text "$other\src\app.cs" 'program'
    $env:GIT_COMMITTER_DATE = "$(Format-Day -7)T12:00:00Z"
    try { $global:built = Save-Commit $other 'Build' } finally { Remove-Item Env:GIT_COMMITTER_DATE }

    New-Item -ItemType Directory $remote | Out-Null
    foreach ($name in $packages) { if ($name -like '*.zip') { Write-Zip "$remote\$name" "content of $name" } else { Write-Text "$remote\$name" "content of $name" } }
    Write-Text "$remote\SHA256SUMS.txt" (($packages | ForEach-Object { "$(Get-Sha "$remote\$_")  $_`n" }) -join '')

    # The real checklist, filled in.
    $today = [DateTime]::UtcNow.ToString('yyyy-MM-dd')
    $text = [IO.File]::ReadAllText("$source\docs\HARDWARE-CHECKLIST.md").Replace("`r`n", "`n")
    $text = [regex]::Replace($text, '(?m)^Approved for release: .*$', 'Approved for release: 1.0.0')
    $text = [regex]::Replace($text, '(?m)^Tested file: .*\n', '')
    $files = ($packages | ForEach-Object { "`nTested file: $(Get-Sha "$remote\$_")  $_" }) -join ''
    $text = [regex]::Replace($text, '(?m)^Tested files were built from: .*$', "Tested files were built from: $global:built$files")
    $text = [regex]::Replace($text, '(?m)^Tested files were built at: .*$', "Tested files were built at: $($buildTime.ToString('s'))Z")
    $text = [regex]::Replace($text, '(?m)^(\| \d+ \| [^|]+ \|) [^|]* \|', "`$1 Passed, $today, test equipment |")
    Write-Text "$other\docs\HARDWARE-CHECKLIST.md" $text
    [void](Save-Commit $other 'Approve'); git -C $other push --quiet origin HEAD:main
}
function New-Case {
    $case = Join-Path $root ([guid]::NewGuid().ToString('N').Substring(0, 8))
    Copy-Item $template $case -Recurse -Force
    $global:remote = "$case\assets"; $global:other = "$case\other"; $global:work = "$case\work"
    $id = 0
    $global:draft = [pscustomobject]@{
        id = 7; draft = $true; prerelease = $false; tag_name = 'v1.0.0'; target_commitish = $global:built
        assets = @(Get-ChildItem $global:remote | ForEach-Object { [pscustomobject]@{ id = ++$id; name = $_.Name; size = $_.Length; digest = "sha256:$(Get-Sha $_.FullName)"; updated_at = 'then'; created_at = "$($buildTime.AddMinutes(1).ToString('s'))Z"; uploader = [pscustomobject]@{ login = 'github-actions[bot]' } } })
    }
    $global:releases = @($global:draft); $global:tags = @(); $global:reads = 0; $global:onRead = @{}
}
# The run starts here: this is the copy of the source it works with until the end.
function Start-Run { Copy-Item $global:other $global:work -Recurse -Force }
function Invoke-Gate {
    Push-Location $global:work
    try { @(& "$global:work\.github\scripts\verify-draft.ps1" -Version 1.0.0 -Folder "$(Split-Path $global:work)\download")[-1] } catch { "REFUSED: $($_.Exception.Message)" } finally { Pop-Location }
}
function Test-Gate($name, $expected, [scriptblock]$before = {}, [scriptblock]$whileWaiting = {}) {
    New-Case; & $before; Start-Run; & $whileWaiting
    $answer = Invoke-Gate
    $ok = $answer -match $expected
    if (-not $ok) { $global:failed++ }
    "$(if ($ok) { 'PASS' } else { 'FAIL' })  $name -> $answer"
}
$allowed = '^The draft of 1\.0\.0 may be published'

try {
    New-Item -ItemType Directory -Force $root | Out-Null
    New-Template
    # The real checklist, filled in by New-Template, must parse as 15 checks with all done.
    $tmplText = [IO.File]::ReadAllText("$template\other\docs\HARDWARE-CHECKLIST.md").Replace("`r`n", "`n")
    $tmplNums = @([regex]::Matches($tmplText, '(?m)^\| (\d+) \|') | ForEach-Object { [int]$_.Groups[1].Value })
    if (($tmplNums -join ',') -ne (1..15 -join ',')) { "FAIL  Real checklist table has 15 checks in order -> found $($tmplNums.Count)"; $global:failed++ } else { "PASS  Real checklist table has 15 checks in order" }
    Test-Gate 'Everything in order' $allowed
    Test-Gate 'Windows 10 not claimed' $allowed { Push-Change { Edit-Checklist $args[0] '(\| Windows 10 \|) [^|]+' '$1 Not claimed ' } }
    Test-Gate 'Texts and tests newer than the packages' $allowed { Push-Change { Write-Text "$($args[0])\README.md" 'new'; Write-Text "$($args[0])\tests\new.cs" 'new' } }

    # While the approval is pending
    Test-Gate 'A passed check is reopened while waiting' '^REFUSED: main has changed.*HARDWARE-CHECKLIST' {} { Push-Change { Edit-Checklist $args[0] '(reports as fixed \|) [^|]+' '$1 Failed ' } }
    Test-Gate 'The approval is withdrawn while waiting' '^REFUSED: main has changed.*HARDWARE-CHECKLIST' {} { Push-Change { Edit-Checklist $args[0] 'release: 1\.0\.0' 'release: none' } }
    Test-Gate 'The program changes while waiting' '^REFUSED: main has changed.*src/app\.cs' {} { Push-Change { Write-Text "$($args[0])\src\app.cs" 'other' } }
    Test-Gate 'A package is replaced while waiting' "^REFUSED: Pathly-1\.0\.0-Setup-x64\.exe isn't the file that was tested" {} { Update-Asset $packages[2] 'other' }
    Test-Gate 'Another file is added while waiting' '^REFUSED: The draft has missing or unexpected files: extra\.exe' {} { Write-Text "$remote\extra.exe" 'x'; $draft.assets += [pscustomobject]@{ id = 99; name = 'extra.exe'; size = 1; digest = 'x'; updated_at = 'now' } }
    Test-Gate 'The draft points to another commit' '^REFUSED: The draft was built from' {} { $draft.target_commitish = 'f' * 40 }
    Test-Gate 'The version is released by hand while waiting' '^REFUSED: v1\.0\.0 has already been released' {} { $global:tags = @('refs/tags/v1.0.0') }
    Test-Gate 'main changes during the last check' '^REFUSED: main changed during these checks' {} { $global:onRead[1] = { Push-Change { Edit-Checklist $args[0] 'release: 1\.0\.0' 'release: none' } } }
    Test-Gate 'The draft changes during the last check' '^REFUSED: The draft changed during these checks' {} { $global:onRead[2] = { Update-Asset $packages[0] 'other' } }

    # The checklist
    Test-Gate 'A passed check becomes incomplete' "^REFUSED: These checks on real equipment aren't done: 2 External" { Push-Change { Edit-Checklist $args[0] '(reports as fixed \|) [^|]+' '$1 Simulated, open ' } }
    Test-Gate 'Passed without date and equipment' "^REFUSED: These checks.*3 Network" { Push-Change { Edit-Checklist $args[0] '(\| Network share \|) [^|]+' '$1 Passed over loopback ' } }
    Test-Gate 'Passed, but partly open' "^REFUSED: These checks.*3 Network" { Push-Change { Edit-Checklist $args[0] '(\| Network share \| [^|]+) \|' '$1, NAS open |' } }
    Test-Gate 'An empty result' "^REFUSED: These checks.*13 Narrator" { Push-Change { Edit-Checklist $args[0] '(\| Narrator \|) [^|]+' '$1  ' } }
    Test-Gate 'Not claimed for anything but Windows 10' "^REFUSED: These checks.*13 Narrator" { Push-Change { Edit-Checklist $args[0] '(\| Narrator \|) [^|]+' '$1 Not claimed ' } }
    Test-Gate 'A check is missing' '^REFUSED: The checklist must contain the checks 1 to 15' { Push-Change { Edit-Checklist $args[0] '(?m)^\| 7 .*\n' '' } }
    Test-Gate 'No approval' '^REFUSED: .*does not approve 1\.0\.0' { Push-Change { Edit-Checklist $args[0] 'release: 1\.0\.0' 'release: none' } }

    # The days of the checks. The packages were built on day 0, from a commit of day -7.
    function Set-Day($text) { Push-Change { Edit-Checklist $args[0] '(\| 1 \| [^|]+ \| Passed,) [^,]+' "`$1 $text" }.GetNewClosure() }
    Test-Gate 'A check from long before the build' '^REFUSED: These checks are dated before.*1 USB' { Set-Day '2020-01-15' }
    Test-Gate 'A check between the commit and the build' '^REFUSED: These checks are dated before.*1 USB' { Set-Day (Format-Day -5) }
    Test-Gate 'A check on the day before the build' '^REFUSED: These checks are dated before.*1 USB' { Set-Day (Format-Day -1) }
    Test-Gate 'A check on the day of the build' $allowed { Set-Day (Format-Day 0) }
    Test-Gate 'A check on the day after the build' $allowed { Set-Day (Format-Day 1) }
    Test-Gate 'A check dated tomorrow' '^REFUSED: These checks are dated.*in the future.*1 USB' { Set-Day ([DateTime]::UtcNow.AddDays(1).ToString('yyyy-MM-dd')) }
    Test-Gate 'A day that doesn''t exist' "^REFUSED: These checks on real equipment aren't done: 1 USB.*-02-30" { Set-Day "$([DateTime]::UtcNow.Year)-02-30" }
    Test-Gate 'A date in another order' "^REFUSED: These checks on real equipment aren't done: 1 USB" { Set-Day $day.ToString('dd-MM-yyyy') }

    # The build time itself
    function Set-BuildTime($text) { Push-Change { Edit-Checklist $args[0] '(built at:) \S+' "`$1 $text" }.GetNewClosure() }
    Test-Gate 'An earlier build time, to make an old check count' '^REFUSED: The checklist says the packages were built at .+, but they contain files from' { Set-BuildTime "$(Format-Day -5)T12:00:00Z"; Set-Day (Format-Day -5) }
    Test-Gate 'A build time after the upload' "^REFUSED: .+ was uploaded at .+, which doesn't fit the build time" { Set-BuildTime "$(Format-Day 1)T12:00:00Z" }
    Test-Gate 'A build time that isn''t one' '^REFUSED: The checklist needs exactly one line "Tested files were built at' { Set-BuildTime "$(Format-Day 0)T25:00:00Z" }
    Test-Gate 'No build time' '^REFUSED: The checklist needs exactly one line "Tested files were built at' { Push-Change { Edit-Checklist $args[0] '(?m)^Tested files were built at: .*\n' '' } }
    Test-Gate 'A newer installer, with its checksum but the old build time' "^REFUSED: Pathly-1\.0\.0-Setup-x64\.exe was uploaded at .+, which doesn't fit" {
        $old = Get-Sha "$remote\$($packages[2])"; Update-Asset $packages[2] 'newer'; $new = Get-Sha "$remote\$($packages[2])"
        Update-Asset 'SHA256SUMS.txt' ([IO.File]::ReadAllText("$remote\SHA256SUMS.txt").Replace($old, $new))
        ($draft.assets | Where-Object name -eq $packages[2]).created_at = "$(Format-Day 1)T12:00:00Z"
        Push-Change { Edit-Checklist $args[0] $old $new }.GetNewClosure()
    }
    Test-Gate 'A package uploaded by hand' "^REFUSED: Pathly-1\.0\.0-Setup-x64\.exe wasn't uploaded by the release workflow" {} { ($draft.assets | Where-Object name -eq $packages[2]).uploader.login = 'someone' }

    # Source and files
    Test-Gate 'The program is newer than the packages' '^REFUSED: Changed since the packages were built.*src/app\.cs' { Push-Change { Write-Text "$($args[0])\src\app.cs" 'other' } }
    Test-Gate 'A workflow is newer than the packages' '^REFUSED: Changed since the packages were built.*\.github/workflows/ci\.yml' { Push-Change { Write-Text "$($args[0])\.github\workflows\ci.yml" 'other' } }
    Test-Gate 'The checklist names another commit' "^REFUSED: The draft was built from" { $approve = git -C $other rev-parse HEAD; Push-Change { Edit-Checklist $args[0] 'built from: [0-9a-f]{40}' "built from: $approve" } }
    Test-Gate 'The checklist names an unknown commit' "^REFUSED: The commit f{40} from the checklist doesn't exist" { Push-Change { Edit-Checklist $args[0] 'built from: [0-9a-f]{40}' "built from: $('f' * 40)" } }
    Test-Gate 'Package and SHA256SUMS.txt replaced together' "^REFUSED: Pathly-1\.0\.0-Portable-x64\.zip isn't the file that was tested" {} {
        $old = Get-Sha "$remote\$($packages[0])"; Update-Asset $packages[0] 'other'
        Update-Asset 'SHA256SUMS.txt' ([IO.File]::ReadAllText("$remote\SHA256SUMS.txt").Replace($old, (Get-Sha "$remote\$($packages[0])")))
    }
    Test-Gate 'A wrong checksum in SHA256SUMS.txt' "^REFUSED: Pathly-1\.0\.0-Portable-x64\.zip doesn't match SHA256SUMS\.txt" {} { Update-Asset 'SHA256SUMS.txt' ([IO.File]::ReadAllText("$remote\SHA256SUMS.txt").Replace((Get-Sha "$remote\$($packages[0])"), '0' * 64)) }
    Test-Gate 'GitHub has another checksum' "^REFUSED: Pathly-1\.0\.0-Setup-x64\.exe doesn't match the checksum GitHub has" {} { ($draft.assets | Where-Object name -eq $packages[2]).digest = "sha256:$('0' * 64)" }
    Test-Gate 'Two drafts of the same version' '^REFUSED: There must be exactly one draft of 1\.0\.0, but there are 2' {} { $global:releases = @($draft, $draft) }
    Test-Gate 'No draft' '^REFUSED: There must be exactly one draft of 1\.0\.0, but there are 0' {} { $global:releases = @() }

    # The workflows themselves: one way to publish, behind the approval, right after the checks.
    function Test-That($name, $ok) { if (-not $ok) { $global:failed++ }; "$(if ($ok) { 'PASS' } else { 'FAIL' })  $name" }
    $workflows = @{}; Get-ChildItem "$source\.github\workflows" | ForEach-Object { $workflows[$_.Name] = [IO.File]::ReadAllText($_.FullName).Replace("`r`n", "`n") }
    $release = $workflows['release.yml']; $publish = $release.Substring($release.IndexOf("`n  publish:`n")); $rest = $release.Substring(0, $release.Length - $publish.Length)
    Test-That 'Publishing needs the approved environment and passing checks' ($publish -match "(?m)^    environment: release\b" -and $publish -match "(?m)^    needs: checks$" -and $rest -match "(?ms)^  checks:.+?needs: gate$")
    Test-That 'The last check runs before publishing, in the same job, and can''t be ignored' ($publish -match '(?s)verify-draft\.ps1 -Version \$env:VERSION -Folder draft\n.+--draft=false' -and $publish -notmatch 'continue-on-error|always\(\)|failure\(\)|\|\| ')
    Test-That 'Nothing else in the workflows publishes' (([regex]::Matches(($workflows.Values -join "`n"), 'draft=false')).Count -eq 1 -and $rest -match 'gh release create .+ --draft ' -and ([regex]::Matches(($workflows.Values -join "`n"), 'gh release (create|edit)|gh api -X|--method')).Count -eq 2)
    Test-That 'Only the release workflow may write' (@($workflows.Keys | Where-Object { $_ -ne 'release.yml' -and $workflows[$_] -match 'contents: write|write-all' }).Count -eq 0)

    # The steps that call gh, taken from release.yml and run as they are, in a process of their own. Only gh is a stand-in.
    function Get-StepScript($name) {
        $found = [regex]::Matches($release, "(?m)^      - name: $([regex]::Escape($name))\n(?:        .*\n)*?        run: \|\n((?:          .*(?:\n|\z)|\n)+)")
        if ($found.Count -ne 1) { throw "release.yml must have exactly one step '$name' with a script, but has $($found.Count)." }
        $found[0].Groups[1].Value -replace '(?m)^          ', ''
    }
    function Test-GhCalls($name, $step, $version, [object[]]$expected) {
        $folder = Join-Path $root ([guid]::NewGuid().ToString('N').Substring(0, 8))
        Write-Text "$folder\artifacts\SHA256SUMS.txt" 'sums'
        $standIn = "`$ErrorActionPreference = 'Stop'`nfunction gh { `$global:LASTEXITCODE = 0; Add-Content -LiteralPath '$folder\calls.txt' (ConvertTo-Json @(`$args) -Compress) }`n"
        [IO.File]::WriteAllText("$folder\step.ps1", $standIn + (Get-StepScript $step), [Text.UTF8Encoding]::new($true))
        $env:VERSION = $version; $env:GITHUB_SHA = 'abc'; $env:GITHUB_STEP_SUMMARY = "$folder\summary.md"
        Push-Location $folder
        try { $output = & (Get-Process -Id $PID).Path -NoProfile -ExecutionPolicy Bypass -File "$folder\step.ps1"; $code = $LASTEXITCODE }
        finally { Pop-Location; Remove-Item Env:VERSION, Env:GITHUB_SHA, Env:GITHUB_STEP_SUMMARY }
        $calls = @(if (Test-Path "$folder\calls.txt") { Get-Content "$folder\calls.txt" }) -join "`n"
        $wanted = @($expected | ForEach-Object { ConvertTo-Json @($_) -Compress }) -join "`n"
        $ok = $code -eq 0 -and $calls -ceq $wanted
        if (-not $ok) { $global:failed++ }
        "$(if ($ok) { 'PASS' } else { 'FAIL' })  $name$(if (-not $ok) { " -> exit code $code $output`n  expected: $wanted`n  called:   $calls" })"
    }
    foreach ($case in @{ Version = '0.9.0'; Create = @('--prerelease'); Edit = @('--prerelease', '--latest=false') }, @{ Version = '1.0.0'; Create = @(); Edit = @('--latest') }) {
        $v = $case.Version
        $list = @('api', 'repos/example/pathly/releases', '--paginate', '--jq', '.[].tag_name')
        $create = @('release', 'create', "v$v") + @("Pathly-$v-Portable-x64.zip", "Pathly-$v-Lightweight-x64.zip", "Pathly-$v-Setup-x64.exe", 'SHA256SUMS.txt' | ForEach-Object { "artifacts/$_" }) + '--draft' + $case.Create + @('--target', 'abc', '--title', "Pathly $v", '--notes-file', 'release.md')
        $edit = @('release', 'edit', "v$v", '--draft=false') + $case.Edit + @('--notes-file', 'release.md')
        Test-GhCalls "The draft step of release.yml calls gh correctly for $v" 'Store them as a draft' $v @($list, $create)
        Test-GhCalls "The publish step of release.yml calls gh correctly for $v" 'Make it public' $v @(, $edit)
    }

    # Pre-release (beta) versions: < 1.0.0 may publish with open hardware checks.
    $betaTemplate = Join-Path $root 'beta-template'
    function New-BetaTemplate {
        $remote = "$betaTemplate\assets"; $other = "$betaTemplate\other"
        git init --quiet --bare --initial-branch=main "$betaTemplate\origin.git"
        git init --quiet --initial-branch=main $other; git -C $other remote add origin '../origin.git'
        Copy-Item "$source\.github" "$other\.github" -Recurse
        Write-Text "$other\Directory.Build.props" '<Project><PropertyGroup><Version>0.9.0</Version></PropertyGroup><PropertyGroup /></Project>'
        Write-Text "$other\src\app.cs" 'program'
        $env:GIT_COMMITTER_DATE = "$(Format-Day -7)T12:00:00Z"
        try { $global:betaBuilt = Save-Commit $other 'Build' } finally { Remove-Item Env:GIT_COMMITTER_DATE }

        New-Item -ItemType Directory $remote | Out-Null
        foreach ($name in $betaPackages) { if ($name -like '*.zip') { Write-Zip "$remote\$name" "content of $name" } else { Write-Text "$remote\$name" "content of $name" } }
        Write-Text "$remote\SHA256SUMS.txt" (($betaPackages | ForEach-Object { "$(Get-Sha "$remote\$_")  $_`n" }) -join '')

        $today = [DateTime]::UtcNow.ToString('yyyy-MM-dd')
        $text = [IO.File]::ReadAllText("$source\docs\HARDWARE-CHECKLIST.md").Replace("`r`n", "`n")
        $text = [regex]::Replace($text, '(?m)^Approved for release: .*$', 'Approved for release: 0.9.0')
        $text = [regex]::Replace($text, '(?m)^Tested file: .*\n', '')
        $files = ($betaPackages | ForEach-Object { "`nTested file: $(Get-Sha "$remote\$_")  $_" }) -join ''
        $text = [regex]::Replace($text, '(?m)^Tested files were built from: .*$', "Tested files were built from: $global:betaBuilt$files")
        $text = [regex]::Replace($text, '(?m)^Tested files were built at: .*$', "Tested files were built at: $($buildTime.ToString('s'))Z")
        Write-Text "$other\docs\HARDWARE-CHECKLIST.md" $text
        [void](Save-Commit $other 'Approve'); git -C $other push --quiet origin HEAD:main
    }
    function New-BetaCase {
        $case = Join-Path $root ([guid]::NewGuid().ToString('N').Substring(0, 8))
        Copy-Item $betaTemplate $case -Recurse -Force
        $global:remote = "$case\assets"; $global:other = "$case\other"; $global:work = "$case\work"
        $id = 0
        $global:draft = [pscustomobject]@{
            id = 7; draft = $true; prerelease = $true; tag_name = 'v0.9.0'; target_commitish = $global:betaBuilt
            assets = @(Get-ChildItem $global:remote | ForEach-Object { [pscustomobject]@{ id = ++$id; name = $_.Name; size = $_.Length; digest = "sha256:$(Get-Sha $_.FullName)"; updated_at = 'then'; created_at = "$($buildTime.AddMinutes(1).ToString('s'))Z"; uploader = [pscustomobject]@{ login = 'github-actions[bot]' } } })
        }
        $global:releases = @($global:draft); $global:tags = @(); $global:reads = 0; $global:onRead = @{}
    }
    function Invoke-BetaGate {
        Push-Location $global:work
        try { @(& "$global:work\.github\scripts\verify-draft.ps1" -Version 0.9.0 -Folder "$(Split-Path $global:work)\download")[-1] } catch { "REFUSED: $($_.Exception.Message)" } finally { Pop-Location }
    }
    function Test-BetaGate($name, $expected, [scriptblock]$before = {}, [scriptblock]$whileWaiting = {}) {
        New-BetaCase; & $before; Start-Run; & $whileWaiting
        $answer = Invoke-BetaGate
        $ok = $answer -match $expected
        if (-not $ok) { $global:failed++ }
        "$(if ($ok) { 'PASS' } else { 'FAIL' })  $name -> $answer"
    }
    $betaAllowed = '^The draft of 0\.9\.0 may be published'

    New-BetaTemplate
    Test-BetaGate 'Beta accepted with open hardware checks' $betaAllowed
    Test-BetaGate 'Beta refused without approval' '^REFUSED: .*does not approve 0\.9\.0' { Push-Change { Edit-Checklist $args[0] 'release: 0\.9\.0' 'release: none' } }
    Test-BetaGate 'Beta refused with changed files' "^REFUSED: Pathly-0\.9\.0-Portable-x64\.zip isn't the file that was tested" {} {
        $old = Get-Sha "$remote\$($betaPackages[0])"; Update-Asset $betaPackages[0] 'other'
        Update-Asset 'SHA256SUMS.txt' ([IO.File]::ReadAllText("$remote\SHA256SUMS.txt").Replace($old, (Get-Sha "$remote\$($betaPackages[0])")))
    }
    Test-BetaGate 'Beta must be a pre-release' '^REFUSED: v0\.9\.0 must be a pre-release' {} { $draft.prerelease = $false }
    Test-Gate '1.0.0 refused with open hardware checks' "^REFUSED: These checks on real equipment aren't done" { Push-Change { Edit-Checklist $args[0] '(\| 2 \| [^|]+ \| Passed,) [^|]+' '$1 Open ' } }
}
finally {
    if (Test-Path $root) { Get-ChildItem $root -Recurse -Force -File | ForEach-Object { $_.IsReadOnly = $false }; Remove-Item $root -Recurse -Force }
}
"$global:failed failed"
exit $global:failed

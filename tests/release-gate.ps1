# Tests the release workflow with a made-up repository, a made-up draft and a stand-in for gh. Nothing contacts GitHub.
# The triggers, steps and commands are read from the real files in .github/workflows.
# Run by Pathly.Tests, or directly: powershell -ExecutionPolicy Bypass -File tests/release-gate.ps1
$ErrorActionPreference = 'Stop'
$source = Resolve-Path "$PSScriptRoot\.."
$root = Join-Path ([IO.Path]::GetTempPath()) "PathlyTests\gate-$([guid]::NewGuid().ToString('N'))"
# Global, because the scripts under test call the stand-in below.
$global:failed = 0
foreach ($name in 'GITHUB_TOKEN', 'GITHUB_OUTPUT', 'GITHUB_STEP_SUMMARY') { Remove-Item "Env:$name" -ErrorAction SilentlyContinue }
$env:GITHUB_REPOSITORY = 'example/pathly'; $env:GH_TOKEN = 'not a real one'
$env:GIT_CONFIG_NOSYSTEM = '1'; $env:GIT_CONFIG_GLOBAL = Join-Path $root 'no-settings'

$global:day = [DateTime]::UtcNow.Date.AddDays(-3) # of the tested commit
function Format-Day($offset) { $day.AddDays($offset).ToString('yyyy-MM-dd') }
function Write-Text($path, $text) { New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null; [IO.File]::WriteAllText($path, $text) }
function Get-Sha($path) { (Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Save-Commit($folder, $message) {
    git -C $folder add -A; git -C $folder -c user.name=Test -c user.email=test@example.com commit --quiet --allow-empty -m $message
    if ($LASTEXITCODE) { throw 'The test repository could not be prepared.' }
    git -C $folder rev-parse HEAD
}
# A change that is merged to main before the tag is made.
function Push-Change([scriptblock]$change) { & $change $global:work; [void](Save-Commit $global:work 'Change'); git -C $global:work push --quiet origin HEAD:main }
function Edit-File($file, $from, $to) {
    $text = [IO.File]::ReadAllText($file); $new = [regex]::Replace($text, $from, $to)
    if ($new -eq $text) { throw "The test changed nothing: $from" }
    [IO.File]::WriteAllText($file, $new)
}
function Edit-Checklist($from, $to) { Push-Change { Edit-File "$($args[0])\docs\HARDWARE-CHECKLIST.md" $from $to }.GetNewClosure() }
function Set-Version($version) {
    Push-Change {
        Edit-File "$($args[0])\Directory.Build.props" '<Version>.*</Version>' "<Version>$version</Version>"
        Write-Text "$($args[0])\docs\RELEASE-NOTES.md" "# Release notes`n`n## $version Beta`n`nNew.`n"
    }.GetNewClosure()
}
function Write-Result($name, $ok, $answer) { if (-not $ok) { $global:failed++ }; "$(if ($ok) { 'PASS' } else { 'FAIL' })  $name$(if ($answer) { " -> $answer" })" }

# Stands in for GitHub. onRead lets something happen just before the releases are read for the n-th time.
function gh {
    $global:LASTEXITCODE = 0
    $line = $args -join ' '
    if ($line -match '^api repos/example/pathly/commits/tags/v[0-9.]+ --jq \.sha$') { return $global:tagTarget }
    if ($line -eq 'api repos/example/pathly/releases?per_page=100') {
        $global:reads++
        if ($global:onRead[$global:reads]) { & $global:onRead[$global:reads] }
        return ConvertTo-Json @($global:releases) -Depth 5
    }
    if ($line -match '^release download v[0-9.]+ --repo example/pathly --dir (.+)$') { Copy-Item "$global:remote\*" $Matches[1]; return }
    throw "gh was called in an unexpected way: $line"
}

# ---------- The tag ----------

# A repository for which 1.0.0 is in order. Made once, every test gets a copy.
$template = Join-Path $root 'template'
function New-Template {
    $work = "$template\work"
    git init --quiet --bare --initial-branch=main "$template\origin.git"
    git init --quiet --initial-branch=main $work; git -C $work remote add origin '../origin.git'
    Copy-Item "$source\.github" "$work\.github" -Recurse
    Write-Text "$work\Directory.Build.props" '<Project><PropertyGroup><Version>1.0.0</Version></PropertyGroup><PropertyGroup /></Project>'
    Write-Text "$work\publish.ps1" 'build'; Write-Text "$work\src\app.cs" 'program'; Write-Text "$work\installer\Pathly.iss" 'installer'
    Write-Text "$work\docs\RELEASE-NOTES.md" "# Release notes`n`n## 1.0.0`n`nNew.`n"
    Copy-Item "$source\docs\HARDWARE-CHECKLIST.md" "$work\docs"
    $env:GIT_COMMITTER_DATE = "$(Format-Day 0)T12:00:00Z"
    try { $tested = Save-Commit $work 'Tested' } finally { Remove-Item Env:GIT_COMMITTER_DATE }

    # The real checklist, whatever its state is, once with everything open and once filled in.
    $text = [IO.File]::ReadAllText("$source\docs\HARDWARE-CHECKLIST.md").Replace("`r`n", "`n")
    $global:openChecklist = $text -replace '(?m)^Approved for release: .*$', 'Approved for release: none' -replace '(?m)^Tested commit: .*$', 'Tested commit: none' -replace '(?m)^(\| \d+ \| [^|]+ \|) [^|]* \|', '$1 Not tested, open |'
    Write-Text "$work\docs\HARDWARE-CHECKLIST.md" ($text -replace '(?m)^Approved for release: .*$', 'Approved for release: 1.0.0' -replace '(?m)^Tested commit: .*$', "Tested commit: $tested" -replace '(?m)^(\| \d+ \| [^|]+ \|) [^|]* \|', "`$1 Passed, $(Format-Day 1), test equipment |")
    [void](Save-Commit $work 'Approve'); git -C $work push --quiet origin HEAD:main
}
function New-Case {
    $case = Join-Path $root ([guid]::NewGuid().ToString('N').Substring(0, 8))
    Copy-Item $template $case -Recurse -Force
    $global:work = "$case\work"; $global:releases = @([pscustomobject]@{ tag_name = 'v0.9.0'; draft = $false }); $global:reads = 0; $global:onRead = @{}; $global:tagTarget = $null
}
function Test-Tag($name, $tag, $expected, [scriptblock]$before = {}) {
    New-Case; . $before
    if (-not $global:tagTarget) { $global:tagTarget = git -C $work rev-parse HEAD }
    if (-not $ref) { $ref = "refs/tags/$tag" }
    $env:GITHUB_REF = $ref
    Push-Location $work
    try { $answer = @(& "$work\.github\scripts\check-tag.ps1" -Tag $tag)[-1] } catch { $answer = "REFUSED: $($_.Exception.Message)" } finally { Pop-Location }
    Write-Result $name ($answer -match $expected) $answer
}

# ---------- The draft ----------

function New-Draft($version) {
    $global:tag = "v$version"; $global:work = "$template\work"; $global:tagTarget = git -C $work rev-parse HEAD
    $global:remote = Join-Path $root "assets-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
    $global:names = "Pathly-$version-Portable-x64.zip", "Pathly-$version-Lightweight-x64.zip", "Pathly-$version-Setup-x64.exe", 'SHA256SUMS.txt'
    foreach ($name in $names) { Write-Text "$remote\$name" "content of $name" }
    $global:sums = ($names | ForEach-Object { "$(Get-Sha "$remote\$_")  $_" }) -join ';'
    $id = 0
    $global:draft = [pscustomobject]@{
        id = 7; draft = $true; prerelease = [version]$version -lt [version]'1.0.0'; tag_name = $tag
        assets = @($names | ForEach-Object { [pscustomobject]@{ id = ++$id; name = $_; size = 1; digest = "sha256:$(Get-Sha "$remote\$_")"; updated_at = 'then' } })
    }
    $global:releases = @($draft, [pscustomobject]@{ tag_name = 'v0.9.0'; draft = $false }); $global:reads = 0; $global:onRead = @{}
}
function Update-Asset($name, $content) {
    Write-Text "$remote\$name" $content
    $asset = $draft.assets | Where-Object name -eq $name
    $asset.digest = "sha256:$(Get-Sha "$remote\$name")"; $asset.id += 1000
}
function Test-Draft($name, $version, $expected, [scriptblock]$change = {}) {
    New-Draft $version; & $change
    Push-Location $work
    try { $answer = @(& "$work\.github\scripts\verify-draft.ps1" -Tag $tag -Sums $sums -Folder (Join-Path $root "download-$([guid]::NewGuid().ToString('N'))"))[-1] } catch { $answer = "REFUSED: $($_.Exception.Message)" } finally { Pop-Location }
    Write-Result $name ($answer -match $expected) $answer
}

# ---------- The workflows ----------

$workflows = @{}; Get-ChildItem "$source\.github\workflows" | ForEach-Object { $workflows[$_.Name] = [IO.File]::ReadAllText($_.FullName).Replace("`r`n", "`n") }
# The lines of a top-level key, without comments.
function Get-Block($text, $key) { ([regex]::Match($text, "(?m)^${key}:[^\n]*\n(?:(?:[ #][^\n]*)?\n)*").Value -replace '(?m)\s*#.*$', '' -replace '\n{2,}', "`n").Trim() }
function Get-Job($name) { [regex]::Match($workflows['release.yml'], "(?m)^  ${name}:\n(?:(?:    [^\n]*)?\n)+").Value }
function Get-StepScript($name) {
    $found = [regex]::Matches($workflows['release.yml'], "(?m)^      - name: $([regex]::Escape($name))\n(?:        .*\n)*?        run: \|\n((?:          .*(?:\n|\z)|\n)+)")
    if ($found.Count -ne 1) { throw "release.yml must have exactly one step '$name' with a script, but has $($found.Count)." }
    $found[0].Groups[1].Value -replace '(?m)^          ', ''
}
# Runs the real script of a step in a process of its own. Only gh is a stand-in, and every argument is compared.
function Test-GhCall($name, $step, $version, [string[]]$expected, [switch]$HasSums) {
    $folder = Join-Path $root ([guid]::NewGuid().ToString('N').Substring(0, 8))
    $names = "Pathly-$version-Portable-x64.zip", "Pathly-$version-Lightweight-x64.zip", "Pathly-$version-Setup-x64.exe", 'SHA256SUMS.txt'
    foreach ($file in $names) { Write-Text "$folder\artifacts\$file" "content of $file" }
    $standIn = "`$ErrorActionPreference = 'Stop'`nfunction gh { `$global:LASTEXITCODE = 0; Add-Content -LiteralPath '$folder\calls.txt' (ConvertTo-Json @(`$args) -Compress) }`n"
    [IO.File]::WriteAllText("$folder\step.ps1", $standIn + (Get-StepScript $step), [Text.UTF8Encoding]::new($true))
    $env:TAG = "v$version"; $env:GITHUB_OUTPUT = "$folder\output.txt"; $env:GITHUB_STEP_SUMMARY = "$folder\summary.md"
    Push-Location $folder
    try { $output = & (Get-Process -Id $PID).Path -NoProfile -ExecutionPolicy Bypass -File "$folder\step.ps1"; $code = $LASTEXITCODE }
    finally { Pop-Location; Remove-Item Env:TAG, Env:GITHUB_OUTPUT, Env:GITHUB_STEP_SUMMARY }
    $calls = @(if (Test-Path "$folder\calls.txt") { Get-Content "$folder\calls.txt" }) -join "`n"
    $wanted = ConvertTo-Json $expected -Compress
    $ok = $code -eq 0 -and $calls -ceq $wanted
    Write-Result $name $ok $(if (-not $ok) { "exit code $code $output`n  expected: $wanted`n  called:   $calls" })
    if ($HasSums) {
        $sums = 'sums=' + (($names | ForEach-Object { "$(Get-Sha "$folder\artifacts\$_")  $_" }) -join ';')
        Write-Result "$name, and passes the checksums on" ((Get-Content "$folder\output.txt" -Raw).Trim() -ceq $sums)
    }
}

try {
    New-Item -ItemType Directory -Force $root | Out-Null

    # Commits, pull requests and merges
    $release = $workflows['release.yml']; $others = @($workflows.Keys | Where-Object { $_ -ne 'release.yml' })
    Write-Result 'CI runs for pull requests, pushes to main and as part of a release, nothing else' ((Get-Block $workflows['ci.yml'] 'on') -ceq "on:`n  push:`n    branches: [main]`n  pull_request:`n  workflow_call:")
    Write-Result 'Only a pushed tag starts the release workflow' ((Get-Block $release 'on') -ceq "on:`n  push:`n    tags: ['v[0-9]+.[0-9]+.[0-9]+']")
    foreach ($name in $others) {
        $text = $workflows[$name]
        Write-Result "$name doesn't start for tags" ((Get-Block $text 'on') -notmatch 'tags|release|create:|workflow_run|schedule')
        Write-Result "$name can't build packages" ($text -notmatch 'publish\.ps1|inno|iscc|dotnet publish|dotnet pack|actions/upload-artifact')
        Write-Result "$name can't make a release" ($text -notmatch 'gh (release|api)|release\.yml|contents: write|write-all|action-gh-release|create-release' -and $text -match '(?m)^permissions:\n  contents: read$')
    }

    # The filter in release.yml. In it, only + and [] are special, and it has to match the whole name.
    $filter = '^' + [regex]::Match($release, "tags: \['([^']+)'\]").Groups[1].Value.Replace('.', '\.') + '\z'
    foreach ($tag in 'v0.9.1', 'v1.0.0', 'v10.20.30') { Write-Result "$tag starts the release workflow" ($tag -cmatch $filter) }
    foreach ($tag in 'v1.0.0-rc1', 'v1.0.0-beta', 'v0.9.1-rc1', 'v1.0', '1.0.0', 'v1.0.0.0', 'V1.0.0', 'main') { Write-Result "$tag doesn't start the release workflow" ($tag -cnotmatch $filter) }

    # The order of the run
    $build = Get-Job 'build'; $publish = Get-Job 'publish'
    Write-Result 'The release workflow has the jobs gate, checks, build and publish' ((@([regex]::Matches((Get-Block $release 'jobs'), '(?m)^  (\w+):') | ForEach-Object { $_.Groups[1].Value }) -join ',') -ceq 'gate,checks,build,publish')
    Write-Result 'Each job waits for the one before' ((Get-Job 'checks') -match '(?m)^    needs: gate$' -and (Get-Job 'checks') -match 'uses: \./\.github/workflows/ci\.yml' -and $build -match '(?m)^    needs: checks$' -and $publish -match '(?m)^    needs: build$')
    Write-Result 'The tag is checked first, and again before building' ((Get-Job 'gate') -match 'run: \.github/scripts/check-tag\.ps1 -Tag \$env:TAG' -and $build -match '(?s)run: \.github/scripts/check-tag\.ps1 -Tag \$env:TAG\n.+run: \./publish\.ps1\n.+name: Store them as a draft')
    Write-Result 'Publishing needs the approved environment' ($publish -match '(?m)^    environment: release\b')
    Write-Result 'The draft is compared with the build right before publishing' ($publish -match '(?s)SUMS: \$\{\{ needs\.build\.outputs\.sums \}\}\n.+run: \.github/scripts/verify-draft\.ps1 -Tag \$env:TAG -Sums \$env:SUMS -Folder draft\n      - name: Make it public\n' -and $build -match 'sums: \$\{\{ steps\.draft\.outputs\.sums \}\}' -and $build -match '(?m)^        id: draft$')
    Write-Result 'No failure is ignored' ($release -notmatch 'continue-on-error|always\(\)|failure\(\)|cancelled\(\)|(?m)^ +(- )?if:')
    Write-Result 'There is one way to publish, and nothing is attached to the run' (([regex]::Matches(($workflows.Values -join "`n"), 'draft=false')).Count -eq 1 -and $publish -match 'draft=false' -and ([regex]::Matches($release, 'gh (release|api)')).Count -eq 2 -and $release -notmatch 'upload-artifact')
    Write-Result 'Only the jobs for the draft and for publishing may write' (([regex]::Matches($release, 'contents: write')).Count -eq 2 -and $build -match 'contents: write' -and $publish -match 'contents: write' -and $release -notmatch 'write-all')

    foreach ($case in @{ Version = '0.9.1'; Create = @('--prerelease'); Edit = @('--prerelease', '--latest=false') }, @{ Version = '1.0.0'; Create = @(); Edit = @('--latest') }) {
        $v = $case.Version
        $files = "Pathly-$v-Portable-x64.zip", "Pathly-$v-Lightweight-x64.zip", "Pathly-$v-Setup-x64.exe", 'SHA256SUMS.txt' | ForEach-Object { "artifacts/$_" }
        Test-GhCall "The draft of $v is stored correctly" 'Store them as a draft' $v (@('release', 'create', "v$v") + $files + @('--draft', '--verify-tag') + $case.Create + @('--title', "Pathly $v", '--notes-file', 'release.md')) -HasSums
        Test-GhCall "$v is made public correctly" 'Make it public' $v (@('release', 'edit', "v$v", '--draft=false', '--verify-tag') + $case.Edit)
    }

    # The tag
    New-Template
    $allowed = '^v1\.0\.0 may be built: all 15 checks are done'
    Test-Tag 'Everything in order' 'v1.0.0' $allowed
    foreach ($tag in 'v1.0.0-rc1', 'v1.0.0-beta', 'v1.0', '1.0.0', 'v1.0.0.0', 'v01.0.0', 'V1.0.0', "v1.0.0`n") { Test-Tag "The tag $($tag.Trim())$(if ($tag -match '\n') { ' with a line break' })" $tag "^REFUSED: '.+\s?' is not a version tag" }
    Test-Tag 'Started by a branch' 'v1.0.0' '^REFUSED: This run was started by refs/heads/main' { $ref = 'refs/heads/main' }
    Test-Tag 'The tag was moved' 'v1.0.0' '^REFUSED: v1\.0\.0 points to f{40}' { $global:tagTarget = 'f' * 40 }
    Test-Tag 'A wrong version' 'v1.0.1' '^REFUSED: Directory\.Build\.props says 1\.0\.0, not 1\.0\.1'
    Test-Tag 'A commit outside main' 'v1.0.0' "^REFUSED: v1\.0\.0 points to .+, which isn't part of main" { [void](Save-Commit $work 'Not pushed') }
    Test-Tag 'An older commit of main' 'v1.0.0' $allowed { Push-Change { Write-Text "$($args[0])\README.md" 'new' }; git -C $work checkout --quiet HEAD~1 }
    Test-Tag 'No release notes' 'v1.0.0' '^REFUSED: docs/RELEASE-NOTES\.md has no section for 1\.0\.0' { Push-Change { Write-Text "$($args[0])\docs\RELEASE-NOTES.md" "## 1.0.01`n`nOther.`n`n## 1.0.0-rc1`n`nOther.`n" } }
    Test-Tag 'Empty release notes' 'v1.0.0' '^REFUSED: docs/RELEASE-NOTES\.md has no section for 1\.0\.0' { Push-Change { Write-Text "$($args[0])\docs\RELEASE-NOTES.md" "## 1.0.0`n`n## 0.9.0`n`nOld.`n" } }
    Test-Tag 'An existing release' 'v1.0.0' '^REFUSED: There is already a release for v1\.0\.0' { $global:releases += [pscustomobject]@{ tag_name = 'v1.0.0'; draft = $false } }
    Test-Tag 'An existing draft' 'v1.0.0' '^REFUSED: There is already a draft for v1\.0\.0' { $global:releases += [pscustomobject]@{ tag_name = 'v1.0.0'; draft = $true } }

    # Below 1.0.0
    Test-Tag '0.9.1 with open checks and without approval' 'v0.9.1' '^v0\.9\.1 may be built, as a pre-release' { Set-Version '0.9.1'; Push-Change { Write-Text "$($args[0])\docs\HARDWARE-CHECKLIST.md" $openChecklist } }
    Test-Tag '0.9.1 that already exists' 'v0.9.1' '^REFUSED: There is already a release for v0\.9\.1' { Set-Version '0.9.1'; $global:releases += [pscustomobject]@{ tag_name = 'v0.9.1'; draft = $false } }

    # The checklist, from 1.0.0 on
    Test-Tag 'Nothing tested and nothing approved' 'v1.0.0' '^REFUSED: docs/HARDWARE-CHECKLIST\.md does not approve 1\.0\.0' { Push-Change { Write-Text "$($args[0])\docs\HARDWARE-CHECKLIST.md" $openChecklist } }
    Test-Tag 'Approved, but for another version' 'v1.0.0' '^REFUSED: .*does not approve 1\.0\.0' { Edit-Checklist 'release: 1\.0\.0' 'release: 1.0.1' }
    foreach ($number in 1..15) { Test-Tag "Check $number is open" 'v1.0.0' "^REFUSED: These checks on real equipment aren't done: $number [^;]+$" { Edit-Checklist "(?m)^(\| $number \| [^|]+ \|) [^|]+" '$1 Simulated, open ' } }
    Test-Tag 'Passed without date and equipment' 'v1.0.0' "^REFUSED: These checks.*3 Network" { Edit-Checklist '(\| Network share \|) [^|]+' '$1 Passed over loopback ' }
    Test-Tag 'Passed, but partly open' 'v1.0.0' "^REFUSED: These checks.*3 Network" { Edit-Checklist '(\| Network share \| [^|]+) \|' '$1, NAS open |' }
    Test-Tag 'An empty result' 'v1.0.0' "^REFUSED: These checks.*13 Narrator" { Edit-Checklist '(\| Narrator \|) [^|]+' '$1  ' }
    Test-Tag 'Windows 10 not claimed' 'v1.0.0' $allowed { Edit-Checklist '(\| Windows 10 \|) [^|]+' '$1 Not claimed ' }
    Test-Tag 'Not claimed for anything but Windows 10' 'v1.0.0' "^REFUSED: These checks.*13 Narrator" { Edit-Checklist '(\| Narrator \|) [^|]+' '$1 Not claimed ' }
    Test-Tag 'A check is missing' 'v1.0.0' '^REFUSED: The checklist must contain the checks 1 to 15' { Edit-Checklist '(?m)^\| 7 .*\n' '' }

    # The days of the checks
    function Set-Day($text) { Edit-Checklist '(\| 1 \| [^|]+ \| Passed,) [^,]+' "`$1 $text" }
    Test-Tag 'A check on the day before the tested commit' 'v1.0.0' '^REFUSED: These checks are dated before.*1 USB' { Set-Day (Format-Day -1) }
    Test-Tag 'A check on the day of the tested commit' 'v1.0.0' $allowed { Set-Day (Format-Day 0) }
    Test-Tag 'A check dated tomorrow' 'v1.0.0' '^REFUSED: These checks are dated.*in the future.*1 USB' { Set-Day ([DateTime]::UtcNow.AddDays(1).ToString('yyyy-MM-dd')) }
    Test-Tag 'A day that doesn''t exist' 'v1.0.0' "^REFUSED: These checks on real equipment aren't done: 1 USB.*-02-30" { Set-Day "$([DateTime]::UtcNow.Year)-02-30" }
    Test-Tag 'A date in another order' 'v1.0.0' "^REFUSED: These checks on real equipment aren't done: 1 USB" { Set-Day $day.ToString('dd-MM-yyyy') }

    # The tested commit
    Test-Tag 'No tested commit' 'v1.0.0' '^REFUSED: .*does not name the tested commit' { Edit-Checklist 'commit: [0-9a-f]{40}' 'commit: none' }
    Test-Tag 'A shortened tested commit' 'v1.0.0' '^REFUSED: The checklist needs exactly one line "Tested commit' { Edit-Checklist '(commit: [0-9a-f]{7})[0-9a-f]{33}' '$1' }
    Test-Tag 'An unknown tested commit' 'v1.0.0' "^REFUSED: The tested commit f{40} isn't part of v1\.0\.0" { Edit-Checklist 'commit: [0-9a-f]{40}' "commit: $('f' * 40)" }
    Test-Tag 'Texts, tests and workflows changed after the tested commit' 'v1.0.0' $allowed { Push-Change { Write-Text "$($args[0])\README.md" 'new'; Write-Text "$($args[0])\tests\new.cs" 'new'; Write-Text "$($args[0])\.github\workflows\ci.yml" 'new' } }
    foreach ($file in 'src/app.cs', 'src/new.cs', 'installer/Pathly.iss', 'publish.ps1') { Test-Tag "$file changed after the tested commit" 'v1.0.0' "^REFUSED: Changed since the tested commit.*: $([regex]::Escape($file))$" { Push-Change { Write-Text "$($args[0])\$file" 'other' } } }
    Test-Tag 'Directory.Build.props changed after the tested commit' 'v1.0.0' '^REFUSED: Changed since the tested commit.*: Directory\.Build\.props$' { Push-Change { Edit-File "$($args[0])\Directory.Build.props" '<PropertyGroup />' '<PropertyGroup></PropertyGroup>' } }

    # The draft
    Test-Draft 'The untouched draft of 1.0.0' '1.0.0' '^The draft for v1\.0\.0 may be published'
    Test-Draft 'The untouched draft of 0.9.1' '0.9.1' '^The draft for v0\.9\.1 may be published'
    Test-Draft '0.9.1 must be a pre-release' '0.9.1' '^REFUSED: v0\.9\.1 must be a pre-release' { $draft.prerelease = $false }
    Test-Draft '1.0.0 must not be a pre-release' '1.0.0' '^REFUSED: v1\.0\.0 must not be a pre-release' { $draft.prerelease = $true }
    Test-Draft 'A package was replaced' '1.0.0' "^REFUSED: Pathly-1\.0\.0-Setup-x64\.exe isn't the file that was built" { Update-Asset $names[2] 'other' }
    Test-Draft 'A package and SHA256SUMS.txt were replaced' '1.0.0' "^REFUSED: .+ isn't the file that was built" { Update-Asset $names[0] 'other'; Update-Asset 'SHA256SUMS.txt' 'other' }
    Test-Draft 'Only SHA256SUMS.txt was replaced' '1.0.0' "^REFUSED: SHA256SUMS\.txt isn't the file that was built" { Update-Asset 'SHA256SUMS.txt' 'other' }
    Test-Draft 'GitHub has another checksum' '1.0.0' "^REFUSED: Pathly-1\.0\.0-Setup-x64\.exe doesn't match the checksum GitHub has" { ($draft.assets | Where-Object name -eq $names[2]).digest = "sha256:$('0' * 64)" }
    Test-Draft 'A file was added' '1.0.0' '^REFUSED: The draft has missing or unexpected files: extra\.exe' { $draft.assets += [pscustomobject]@{ id = 99; name = 'extra.exe'; size = 1; digest = 'x'; updated_at = 'now' } }
    Test-Draft 'A file was removed' '1.0.0' '^REFUSED: The draft has missing or unexpected files: SHA256SUMS\.txt' { $draft.assets = @($draft.assets | Where-Object name -ne 'SHA256SUMS.txt') }
    Test-Draft 'Two drafts' '1.0.0' '^REFUSED: There must be exactly one draft for v1\.0\.0, but there are 2' { $global:releases = @($draft, $draft) }
    Test-Draft 'No draft' '1.0.0' '^REFUSED: There must be exactly one draft for v1\.0\.0, but there are 0' { $global:releases = @() }
    Test-Draft 'Published by hand' '1.0.0' '^REFUSED: v1\.0\.0 is already public' { $draft.draft = $false }
    Test-Draft 'The tag was moved' '1.0.0' '^REFUSED: v1\.0\.0 was moved since' { $global:tagTarget = 'f' * 40 }
    Test-Draft 'The draft changes during the check' '1.0.0' '^REFUSED: The draft changed during these checks' { $global:onRead[2] = { Update-Asset $names[0] 'other' } }
    Test-Draft 'The tag is moved during the check' '1.0.0' '^REFUSED: v1\.0\.0 was moved during' { $global:onRead[2] = { $global:tagTarget = 'f' * 40 } }
    Test-Draft 'No checksums from the build' '1.0.0' '^REFUSED: The checksums from the build are missing or damaged' { $global:sums = ' ' }
    Test-Draft 'Incomplete checksums from the build' '1.0.0' '^REFUSED: The checksums from the build must name exactly' { $global:sums = ($sums -split ';')[0..2] -join ';' }
}
finally {
    if (Test-Path $root) { Get-ChildItem $root -Recurse -Force -File | ForEach-Object { $_.IsReadOnly = $false }; Remove-Item $root -Recurse -Force }
}
"$global:failed failed"
exit $global:failed

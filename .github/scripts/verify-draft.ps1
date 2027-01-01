# The last check before a draft becomes public. The workflow runs it after the owner's approval. The draft must still hold
# exactly the files that the same run built: -Sums has their checksums, as "<sha256>  <name>", separated by semicolons.
param([Parameter(Mandatory)][string]$Tag, [Parameter(Mandatory)][string]$Sums, [Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference = 'Stop'
$repository = $env:GITHUB_REPOSITORY

function Read-Draft {
    $answer = gh api "repos/$repository/releases?per_page=100"
    if ($LASTEXITCODE) { throw 'The draft could not be read.' }
    $found = @(($answer -join "`n") | ConvertFrom-Json | ForEach-Object { $_ } | Where-Object { $_.tag_name -eq $Tag })
    if ($found.Count -ne 1) { throw "There must be exactly one draft for $Tag, but there are $($found.Count)." }
    $found[0]
}
function Read-Target {
    gh api "repos/$repository/commits/tags/$Tag" --jq .sha
    if ($LASTEXITCODE) { throw "GitHub could not be asked for the tag $Tag." }
}
# Everything about a draft that decides what would be published.
function Get-Print($draft) {
    (@($draft.id, $draft.draft, $draft.prerelease) + @($draft.assets | Sort-Object name | ForEach-Object { $_.name, $_.id, $_.size, $_.digest, $_.updated_at })) -join '|'
}

$version = $Tag.Substring(1)
$built = @{}
foreach ($line in $Sums -split ';') {
    if ($line -cnotmatch '^([0-9a-f]{64})  (\S+)\z') { throw 'The checksums from the build are missing or damaged.' }
    $built[$Matches[2]] = $Matches[1]
}
$names = "Pathly-$version-Lightweight-x64.zip", "Pathly-$version-Portable-x64.zip", "Pathly-$version-Setup-x64.exe", 'SHA256SUMS.txt'
if (Compare-Object $names @($built.Keys)) { throw 'The checksums from the build must name exactly the three packages and SHA256SUMS.txt.' }

$head = git rev-parse HEAD
if ((Read-Target) -ne $head) { throw "$Tag was moved since the packages were built." }
$draft = Read-Draft
$isBeta = [version]$version -lt [version]'1.0.0'
if (-not $draft.draft) { throw "$Tag is already public." }
if ($draft.prerelease -ne $isBeta) { throw "$Tag must$(if (-not $isBeta) { ' not' }) be a pre-release." }
$difference = Compare-Object $names @($draft.assets | ForEach-Object name)
if ($difference) { throw "The draft has missing or unexpected files: $($difference.InputObject -join ', ')" }

if (Test-Path $Folder) { throw "$Folder already exists. The files have to be downloaded afresh." }
New-Item -ItemType Directory $Folder | Out-Null
gh release download $Tag --repo $repository --dir $Folder
if ($LASTEXITCODE) { throw 'The files of the draft could not be downloaded.' }
foreach ($name in $names) {
    if ((Get-FileHash "$Folder\$name" -Algorithm SHA256).Hash -ne $built[$name]) { throw "$name isn't the file that was built." }
    if (($draft.assets | Where-Object name -eq $name).digest -ne "sha256:$($built[$name])") { throw "$name doesn't match the checksum GitHub has for it." }
}

# The download took a while, so look once more.
if ((Get-Print (Read-Draft)) -ne (Get-Print $draft)) { throw 'The draft changed during these checks.' }
if ((Read-Target) -ne $head) { throw "$Tag was moved during these checks." }
"The draft for $Tag may be published: its $($names.Count) files are the ones this run built from $head."

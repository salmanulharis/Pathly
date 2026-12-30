<#
Builds everything that is handed out, into artifacts\ :
    Pathly-<version>-Portable-x64.zip      runs on any 64-bit Windows 10/11 PC, nothing to install
    Pathly-<version>-Lightweight-x64.zip   much smaller, needs the .NET 10 Desktop Runtime
    Pathly-<version>-Setup-x64.exe         installs the portable version for the current user
    SHA256SUMS.txt
Needs the .NET 10 SDK and Inno Setup 6. Nothing is signed or uploaded.
#>
param(
    # Where ISCC.exe is, if it isn't in a usual place. Inno Setup can also be unpacked anywhere with its /PORTABLE=1 option.
    [string]$InnoCompiler = $env:INNO_COMPILER,
    [switch]$SkipInstaller
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$artifacts = Join-Path $PSScriptRoot 'artifacts'
$version = ([xml](Get-Content "$PSScriptRoot\Directory.Build.props")).Project.PropertyGroup[0].Version
$native = 'D3DCompiler_47_cor3.dll', 'PenImc_cor3.dll', 'PresentationNative_cor3.dll', 'vcruntime140_cor3.dll', 'wpfgfx_cor3.dll'
$expected = @{ Portable = @('Pathly.exe', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt') + $native; Lightweight = 'Pathly.exe', 'LICENSE.txt', 'READ ME FIRST.txt' }

if (-not $SkipInstaller) {
    if (-not $InnoCompiler) {
        $InnoCompiler = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" | Where-Object { Test-Path $_ } | Select-Object -First 1
    }
    if (-not $InnoCompiler -or -not (Test-Path $InnoCompiler)) { throw 'Inno Setup 6 was not found. Install it, pass -InnoCompiler <path to ISCC.exe>, or use -SkipInstaller.' }
}

# Virus scanners tend to look at a new program just after it was written or ran.
function Wait-Unlocked([string]$file) {
    for ($try = 1; ; $try++) {
        try { [IO.File]::Open($file, 'Open', 'Read', 'None').Dispose(); return } catch { if ($try -eq 120) { throw }; Start-Sleep -Milliseconds 250 }
    }
}

# A build that doesn't show its window must never be handed over.
function Test-Start([string]$exe) {
    $env:PATHLY_SETTINGS_DIR = Join-Path ([IO.Path]::GetTempPath()) "PathlyTests\build-$([guid]::NewGuid().ToString('N'))"
    try {
        $app = Start-Process $exe -PassThru -WindowStyle Minimized
        $null = $app.Handle # keeps the exit code available
        $clock = [Diagnostics.Stopwatch]::StartNew()
        do {
            Start-Sleep -Milliseconds 100
            $app.Refresh()
            if ($app.HasExited) { throw "$exe stopped at start-up (exit code $($app.ExitCode))." }
            if ($clock.Elapsed.TotalSeconds -gt 30) { $app.Kill(); throw "$exe didn't show its window." }
        } until ($app.MainWindowTitle -eq 'Pathly')
        Start-Sleep -Milliseconds 700 # late start-up work
        $app.Refresh()
        if ($app.HasExited) { throw "$exe stopped just after start-up (exit code $($app.ExitCode))." }
        [void]$app.CloseMainWindow()
        if (-not $app.WaitForExit(10000)) { $app.Kill(); throw "$exe didn't close." }
        if ($app.ExitCode) { throw "$exe closed with exit code $($app.ExitCode)." }
    }
    finally {
        if (Test-Path $env:PATHLY_SETTINGS_DIR) { Remove-Item $env:PATHLY_SETTINGS_DIR -Recurse -Force }
        Remove-Item Env:PATHLY_SETTINGS_DIR
    }
    Wait-Unlocked $exe
}

$results = @()
foreach ($kind in 'Portable', 'Lightweight') {
    $out = Join-Path $artifacts "Pathly-$kind-x64"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    dotnet publish "$PSScriptRoot\src\Pathly\Pathly.csproj" -c Release "-p:$kind=true" -o $out --nologo -v q
    if ($LASTEXITCODE) { throw "The $kind build failed." }
    Copy-Item "$PSScriptRoot\LICENSE" "$out\LICENSE.txt"
    if ($kind -eq 'Portable') {
        # This version contains Microsoft's .NET runtime, so its terms and notices go with it.
        $dotnet = Split-Path (Get-Command dotnet).Source
        $notices = foreach ($file in "$PSScriptRoot\THIRD-PARTY-NOTICES.md", "$dotnet\LICENSE.txt", "$dotnet\ThirdPartyNotices.txt") { [IO.File]::ReadAllText($file).Trim() }
        [IO.File]::WriteAllText("$out\THIRD-PARTY-NOTICES.txt", ($notices -join "`r`n`r`n$('=' * 80)`r`n`r`n") + "`r`n")
    }
    if ($kind -eq 'Lightweight') {
        Set-Content (Join-Path $out 'READ ME FIRST.txt') -Encoding utf8 -Value "This version needs the .NET 10 Desktop Runtime (x64), free from Microsoft:`r`nhttps://dotnet.microsoft.com/download/dotnet/10.0`r`nIf it is missing, starting Pathly shows a message with the download link."
    }
    $difference = Compare-Object $expected[$kind] @(Get-ChildItem $out -Recurse -File | ForEach-Object { $_.FullName.Substring($out.Length + 1) })
    if ($difference) { throw "The $kind build has missing or unexpected files: $($difference | ForEach-Object { $_.SideIndicator + ' ' + $_.InputObject })" }
    $info = (Get-Item "$out\Pathly.exe").VersionInfo
    if ($info.FileVersion -ne "$version.0" -or $info.ProductVersion -ne $version -or $info.ProductName -ne 'Pathly') { throw "The $kind build says it is $($info.ProductName) $($info.ProductVersion) ($($info.FileVersion))." }
    Test-Start "$out\Pathly.exe"

    $zip = Join-Path $artifacts "Pathly-$version-$kind-x64.zip"
    if (Test-Path $zip) { Remove-Item $zip }
    [IO.Compression.ZipFile]::CreateFromDirectory($out, $zip)
    # What people get is the zip, so that is what has to work.
    $unpacked = Join-Path ([IO.Path]::GetTempPath()) "PathlyTests\zip-$([guid]::NewGuid().ToString('N'))"
    try {
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $unpacked)
        Test-Start "$unpacked\Pathly.exe"
    }
    finally { if (Test-Path $unpacked) { Remove-Item $unpacked -Recurse -Force } }
    $results += $zip
}

if (-not $SkipInstaller) {
    $setup = Join-Path $artifacts "Pathly-$version-Setup-x64.exe"
    if (Test-Path $setup) { Remove-Item $setup }
    & $InnoCompiler /Q "/DVersion=$version" "/DSource=$artifacts\Pathly-Portable-x64" "/DOutput=$artifacts" "$PSScriptRoot\installer\Pathly.iss"
    if ($LASTEXITCODE) { throw 'The installer could not be built.' }
    Wait-Unlocked $setup
    if ((Get-Item $setup).VersionInfo.ProductVersion.Trim() -ne $version) { throw 'The installer has the wrong version.' }
    $results += $setup
}

# Last, so the sums describe exactly what is handed out.
$sums = $results | ForEach-Object { "$((Get-FileHash $_ -Algorithm SHA256).Hash.ToLowerInvariant())  $(Split-Path $_ -Leaf)`n" }
[IO.File]::WriteAllText("$artifacts\SHA256SUMS.txt", -join $sums)
$results | ForEach-Object { '{0,-40} {1,6:N1} MB' -f (Split-Path $_ -Leaf), ((Get-Item $_).Length / 1MB) }

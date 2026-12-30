# Builds both releases into artifacts\ and reports their sizes. Needs the .NET 10 SDK.
#   Pathly-Portable-x64     runs on any 64-bit Windows 10/11 PC, nothing to install
#   Pathly-Lightweight-x64  much smaller, needs the .NET 10 Desktop Runtime
$ErrorActionPreference = 'Stop'
foreach ($kind in 'Portable', 'Lightweight') {
    $out = Join-Path $PSScriptRoot "artifacts\Pathly-$kind-x64"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    dotnet publish "$PSScriptRoot\src\Pathly\Pathly.csproj" -c Release "-p:$kind=true" -o $out --nologo -v q
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    if ($kind -eq 'Lightweight') {
        Set-Content (Join-Path $out 'READ ME FIRST.txt') -Encoding utf8 -Value "This version needs the .NET 10 Desktop Runtime (x64), free from Microsoft:`r`nhttps://dotnet.microsoft.com/download/dotnet/10.0`r`nIf it is missing, starting Pathly shows a message with the download link."
    }
    # A build that doesn't start must never be handed over.
    $env:PATHLY_SETTINGS_DIR = Join-Path ([IO.Path]::GetTempPath()) "PathlyTests\build-$([guid]::NewGuid().ToString('N'))"
    $app = Start-Process "$out\Pathly.exe" -PassThru -WindowStyle Minimized
    Start-Sleep -Seconds 3
    if ($app.HasExited) { throw "The $kind build doesn't start (exit code $($app.ExitCode))." }
    [void]$app.CloseMainWindow()
    if (-not $app.WaitForExit(5000)) { $app.Kill(); $app.WaitForExit() }
    # Virus scanners tend to look at a new program just after it ran.
    for ($try = 1; ; $try++) {
        try { [IO.File]::Open("$out\Pathly.exe", 'Open', 'Read', 'None').Dispose(); break } catch { if ($try -eq 60) { throw }; Start-Sleep -Milliseconds 500 }
    }
    if (Test-Path $env:PATHLY_SETTINGS_DIR) { Remove-Item $env:PATHLY_SETTINGS_DIR -Recurse -Force }
    Remove-Item Env:PATHLY_SETTINGS_DIR
    Compress-Archive "$out\*" "$out.zip" -Force -ErrorAction Stop
    $extracted = (Get-ChildItem $out -File | Measure-Object Length -Sum).Sum
    '{0,-12} {1,6:N1} MB extracted  {2,6:N1} MB zipped' -f $kind, ($extracted / 1MB), ((Get-Item "$out.zip").Length / 1MB)
    Get-ChildItem $out | ForEach-Object { '    {0,-28} {1,7:N1} MB' -f $_.Name, ($_.Length / 1MB) }
}

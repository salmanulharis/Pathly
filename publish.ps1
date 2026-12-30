# Builds the portable release into artifacts\Pathly. Needs the .NET 10 SDK.
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'artifacts\Pathly'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet publish "$PSScriptRoot\src\Pathly\Pathly.csproj" -c Release -p:Portable=true -o $out --nologo -v q
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Get-ChildItem $out | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }

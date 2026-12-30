# Unpacks one exact version of Inno Setup into a temporary folder and tells publish.ps1 where it is.
$ErrorActionPreference = 'Stop'
$version = '6.7.3'
$sha256 = '9C73C3BAE7ED48D44112A0F48E66742C00090BDB5BEF71D9D3C056C66E97B732'
$temp = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$setup = Join-Path $temp "innosetup-$version.exe"
$folder = Join-Path $temp "innosetup-$version"

$ProgressPreference = 'SilentlyContinue'
Invoke-WebRequest "https://github.com/jrsoftware/issrc/releases/download/is-$($version.Replace('.', '_'))/innosetup-$version.exe" -OutFile $setup -UseBasicParsing
$actual = (Get-FileHash $setup -Algorithm SHA256).Hash
if ($actual -ne $sha256) { throw "Inno Setup has an unexpected checksum: $actual" }

$run = Start-Process $setup "/PORTABLE=1 /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER /DIR=`"$folder`"" -Wait -PassThru
if ($run.ExitCode -or -not (Test-Path "$folder\ISCC.exe")) { throw "Inno Setup could not be unpacked (exit code $($run.ExitCode))." }
if ($env:GITHUB_ENV) { "INNO_COMPILER=$folder\ISCC.exe" >> $env:GITHUB_ENV }
"$folder\ISCC.exe"

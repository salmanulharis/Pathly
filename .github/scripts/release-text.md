## Which file?
| File | For |
|---|---|
| `Pathly-{version}-Portable-x64.zip` | Most people. Unzip and start `Pathly.exe`. |
| `Pathly-{version}-Setup-x64.exe` | Installs for your account, with a Start menu entry. No administrator rights needed. |
| `Pathly-{version}-Lightweight-x64.zip` | PCs that already have the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64). |

Pathly needs 64-bit Windows.

## Check your download
In PowerShell, compare the result with the line for that file in `SHA256SUMS.txt`:

    Get-FileHash .\Pathly-{version}-Portable-x64.zip

The files aren't signed with a paid certificate, so Windows SmartScreen may show a warning at the first start.

Please read the [known limitations](https://github.com/salmanulharis/Pathly#known-limitations) before you move or delete important files.

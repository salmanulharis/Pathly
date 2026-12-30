## Which file?
| File | For |
|---|---|
| `Pathly-{version}-Portable-x64.zip` | Most people. Unzip into a folder of its own and start `Pathly.exe`. |
| `Pathly-{version}-Setup-x64.exe` | Installs for your account, with a Start menu entry. No administrator rights needed. |
| `Pathly-{version}-Lightweight-x64.zip` | PCs that already have the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64). |

## Requirements
64-bit Windows. Pathly is developed and tested on Windows 11. See below for what was checked on real equipment.

## Check your download
In PowerShell, compare the result with the line for that file in `SHA256SUMS.txt`:

    Get-FileHash .\Pathly-{version}-Portable-x64.zip

The files aren't signed with a paid certificate, so Windows SmartScreen may show a warning at the first start.

## Keyboard shortcuts
| Keys | Action |
|---|---|
| Ctrl+V | Add the paths on the clipboard to the list |
| Ctrl+L, Ctrl+F, F5 | Open the full input, search the results, check everything again |
| Ctrl+C, Ctrl+X | Copy or cut the selected files for Explorer |
| Ctrl+Shift+C | Copy the selected paths as text |
| Enter, Alt+Enter | Open, show details |
| Del | Move to the Recycle Bin, after asking |
| Ctrl+Z | Undo a change to the list. It never moves or restores files. |

## Privacy
No account, telemetry, update check or log. Pathly contacts only the web addresses and network locations in your list. Checked paths are never saved. Recent destinations are saved only if you turn that on.

## Known limitations
- Deleting is refused on network locations and removable drives, for items larger than the Recycle Bin, and on drives whose Recycle Bin size Windows hasn't recorded.
- Another program can still change a file in the last few milliseconds before Windows acts on it.
- FAT and exFAT drives record less about each file, so a swapped file is harder to notice there.
- Links inside a copied folder arrive as empty folders. Pathly says so before it starts.
- On drives that can't identify files, files are added but never replaced.

[All limitations](https://github.com/salmanulharis/Pathly#known-limitations)

## Checks on real equipment
{hardware}

Details are in the [checklist](https://github.com/salmanulharis/Pathly/blob/main/docs/HARDWARE-CHECKLIST.md).

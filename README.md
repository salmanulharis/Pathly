# Pathly

Paste file paths, folder paths or links, see at once what exists, select, and act. A small Windows utility.

**Paste → Check → Select → Act**

1. **Paste** any list: one path or link per line, quoted or not, from an e-mail, a log or a spreadsheet. Files copied in Explorer work too.
2. **Check** happens by itself. Every line is shown as found, missing, online, or with the reason it can't be reached.
3. **Select** rows, or let “Select available” do it.
4. **Act**: open, copy, cut, copy to, move to, download, move to the Recycle Bin, locate missing files, export.

Buttons that act on real files are *Copy*, *Cut*, *Copy to…*, *Move to…*, *Paste files to…*, *Download…* and *Delete*, which asks first and uses the Recycle Bin. “Remove from list”, “Clear” and “Undo” only ever change the list.

## Which download?
| | Portable | Installer | Lightweight |
|---|---|---|---|
| File | `Pathly-<version>-Portable-x64.zip` | `Pathly-<version>-Setup-x64.exe` | `Pathly-<version>-Lightweight-x64.zip` |
| For | most people; USB sticks | those who want a Start menu entry | PCs that already have .NET 10 |
| Size, unpacked | about 142 MB | about 142 MB | under 1 MB |
| Needs | nothing | nothing | .NET 10 **Desktop Runtime** x64 |

None of them needs administrator rights. They aren't signed, so Windows SmartScreen may warn at the first start. `SHA256SUMS.txt` lets you confirm that a download is intact: `Get-FileHash <file>` in PowerShell.

- **Portable, Lightweight**: unzip to a folder and start `Pathly.exe`. Keep the DLLs beside it. To remove Pathly, delete the folder.
- **Installer**: installs for the current user in `%LOCALAPPDATA%\Programs\Pathly`, with a Start menu shortcut and, if you want, one on the desktop. Installing a newer version replaces the old one and keeps your preferences. Remove it in Settings > Apps.
- **Lightweight without the runtime**: Windows shows a message with Microsoft's download link. Nothing is installed by itself.

Preferences stay in `%LOCALAPPDATA%\Pathly` after removal. Delete that folder if you want them gone too.

## Requirements
64-bit Windows. Developed and tested on Windows 11. Windows 10 (version 1809 or later) is expected to work but hasn't been tested.

## Keyboard
| Keys | Action |
|---|---|
| Ctrl+V | Add the paths on the clipboard to the list (never moves or copies files) |
| Enter / Shift+Enter | Check / new line, in the input |
| Ctrl+L, Esc | Open or collapse the full input |
| Ctrl+F, F5 | Search results, recheck everything |
| Ctrl+C, Ctrl+X | Copy or cut the selected files for Explorer |
| Ctrl+Shift+C | Copy the selected paths as text |
| Enter, Alt+Enter | Open, show details |
| Del | Move to the Recycle Bin (asks first) |
| Ctrl+Z | Undo a change to the list (never moves or restores files) |

## More ways in and out
- **Drag files out** of the results into any folder or app. They are always copied, never moved.
- **Extract paths from text**, **Import a list** (TXT or CSV, including Pathly's own export) and **Base folder for relative paths** are in the Browse… and ••• menus.
- **Copy to…**, **Move to…**, **Paste files to…** and **Download…** accept a typed or pasted folder and can create it if you ask.

## Privacy
Pathly has no accounts, telemetry, update check or log. It contacts only the web addresses and network locations you enter. Preferences are stored in `%LOCALAPPDATA%\Pathly\settings.json`. Checked paths, links, the base folder and the undo history are never saved. Recent destinations are saved only if you turn that on.

## Known limitations
- **Deleting is refused wherever recycling isn't certain**: network locations, removable drives, items larger than the drive's Recycle Bin, folders that can't be read completely, and drives for which Windows hasn't recorded a Recycle Bin size. Pathly never deletes permanently. Such items can be deleted in File Explorer.
- Windows can't lock an item while it is checked and then deleted or replaced. Pathly checks again immediately before, but a change within the last few milliseconds can't be ruled out.
- Windows copies links to folders as empty folders. Pathly says so before it starts. Folders that contain links aren't moved to another drive.
- On drives that give files no identity (some network drives), files are added but never replaced.
- FAT and exFAT drives record less about each file, so detecting that a file changed there relies on its size, date and position.
- Undo covers the list, not files. Explorer's own Undo (Ctrl+Z in Explorer) covers copies, moves and recycling.

## Build
Needs the .NET 10 SDK, and [Inno Setup 6](https://jrsoftware.org/isinfo.php) for the installer.

    dotnet run --project src/Pathly
    powershell -ExecutionPolicy Bypass -File publish.ps1 [-InnoCompiler <ISCC.exe>] [-SkipInstaller]

`publish.ps1` builds both versions, starts each one, also from its unpacked zip, builds the installer and writes the checksums to `artifacts\`. It stops at the first problem. The version number is set once, in `Directory.Build.props`.

## Test
    dotnet test tests/Pathly.Tests                            # unit and integration tests, about 20 seconds
    dotnet build tests/Pathly.UiTests
    tests\Pathly.UiTests\bin\Debug\net10.0-windows\Pathly.UiTests.exe flow [part of a name]
    ...Pathly.UiTests.exe perf <scenario>                     # use a Release build; scenarios are listed in Perf.cs
    ...Pathly.UiTests.exe shots <folder>

`flow` and `perf` run on a private Windows window station with its own clipboard and keyboard, so they can't touch yours. `shots` opens windows behind the others and never uses the clipboard. A few tests move files to this PC's own `\\localhost\C$` share, which Windows treats as another volume; they are skipped where it isn't available. All tests work in new, uniquely named folders. Tests of deletion put a few small files in the Recycle Bin and restore exactly those through the Shell.

## Layout
- `src/Pathly.Core`: no UI. `Input` reads and writes lists, `Checking` finds out what exists, `Operations` copies, moves, recycles, downloads and locates.
- `src/Pathly`: the WPF app.
- `installer`: the Inno Setup script.
- `tests/Pathly.Tests`, `tests/Pathly.UiTests`.
- `docs`: release notes, and the checks that need real hardware.

# Pathly

Paste file paths, folder paths or links, see at once what exists, select, and act. Windows 10/11 x64.

## Run
- **Portable**: unzip and start `Pathly.exe`. Nothing to install. Keep the DLLs beside the executable.
- **Lightweight**: one small `Pathly.exe` that needs the .NET 10 Desktop Runtime (x64).

Neither needs administrator rights.

## Keyboard
| Keys | Action |
|---|---|
| Ctrl+V | Add the paths on the clipboard to the list (never moves or copies files) |
| Enter / Shift+Enter | Check / new line, in the input |
| Ctrl+L, Esc | Open or collapse the full input |
| Ctrl+F, F5 | Search results, recheck everything |
| Ctrl+C, Ctrl+X | Copy or cut the selected files for Explorer |
| Ctrl+Shift+C | Copy the selected paths as text |
| Enter, Del | Open, move to the Recycle Bin (asks first) |

## Build
Needs the .NET 10 SDK.

    dotnet run --project src/Pathly
    powershell -ExecutionPolicy Bypass -File publish.ps1     # both releases and their zips, in artifacts\

## Test
    dotnet test tests/Pathly.Tests                            # unit and integration tests, about 12 seconds
    dotnet build tests/Pathly.UiTests
    tests\Pathly.UiTests\bin\Debug\net10.0-windows\Pathly.UiTests.exe flow [part of a name]
    ...Pathly.UiTests.exe perf [memory]                       # use a Release build
    ...Pathly.UiTests.exe shots <folder>

`flow` and `perf` run on a private Windows window station with its own clipboard and keyboard, so they can't touch yours. `shots` opens windows behind the others and never uses the clipboard. All tests work in new, uniquely named folders. Tests of deletion put a few small files in the Recycle Bin and restore exactly those through the Shell.

## Layout
- `src/Pathly.Core`: no UI. `Input` reads and writes lists, `Checking` finds out what exists, `Operations` copies, moves, recycles, downloads and locates.
- `src/Pathly`: the WPF app.
- `tests/Pathly.Tests`, `tests/Pathly.UiTests`.

Preferences are stored in `%LOCALAPPDATA%\Pathly\settings.json`. Checked paths and links are never saved or logged. Recent destinations are saved only if you turn that on.

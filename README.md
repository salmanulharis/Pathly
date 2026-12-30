# Pathly

Paste file paths, folder paths or URLs, see at once what exists, select, and act. Windows 10/11 x64.

## Run
Unzip the portable build and start `Pathly.exe`. Nothing to install; no administrator rights. Keep the DLLs beside the executable.

## Build
Needs the .NET 10 SDK.

    dotnet run --project src/Pathly          # run from source
    dotnet test tests/Pathly.Tests           # automated tests
    powershell -ExecutionPolicy Bypass -File publish.ps1   # portable build in artifacts\Pathly

End-to-end UI checks take over the mouse, keyboard and clipboard for about two minutes:

    dotnet build tests/Pathly.UiDriver
    tests\Pathly.UiDriver\bin\Debug\net10.0-windows\Pathly.UiDriver.exe <full path to Pathly.exe> <screenshot folder> [flow|extra|drag|shots|perf]

## Layout
- `src/Pathly.Core`: no UI. `Input` parses text, `Checking` finds out what exists, `Operations` copies, moves, recycles and downloads.
- `src/Pathly`: the WPF app. View models, themes, clipboard and icons.
- `tests`: unit and integration tests, and the UI driver. They only touch disposable files.

Preferences are stored in `%LOCALAPPDATA%\Pathly\settings.json`. Paths and URLs are never saved or logged.

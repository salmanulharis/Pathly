# Contributing to Pathly

Thank you for helping. Pathly does one thing: check a list of paths and act on it. It isn't meant to become a file manager, so please open an issue before you work on a new feature.

## Especially useful
- Results from the [hardware checklist](docs/HARDWARE-CHECKLIST.md): external drives, network storage, Windows 10, a screen reader. Use copies of unimportant files.
- Bugs with exact steps.
- Clearer wording.

## Setting up
You need 64-bit Windows and the .NET 10 SDK.

    dotnet build Pathly.slnx
    dotnet run --project src/Pathly
    dotnet test tests/Pathly.Tests

[README.md](README.md#test) describes the tests of the real window and how to build the packages.

## Rules for changes
- **Never risk someone's files.** When something can't be determined, Pathly refuses and says why. There is no permanent deletion, and the Recycle Bin checks may not be weakened.
- A bug fix comes with a test that fails without it.
- Tests use new folders of their own with made-up content. They never touch the clipboard, settings or files of the person who runs them.
- No telemetry, background services, automatic updates, or packages at run time.
- Warnings count as errors. Follow the style of the code around your change.
- Don't include real names, paths or file lists in issues, tests or pictures.

Open a pull request against `main` and say what you tested, and on which version of Windows. Pull requests only run the tests. Packages are built when the owner [releases a version](docs/RELEASING.md). Your contribution is published under the [MIT License](LICENSE).

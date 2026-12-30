# Checks that need real hardware or accounts

A version is published only after these checks. The release workflow reads the next line, and refuses every version that isn't named there. It also refuses while a result in the table isn't written as passed. The table is copied into the text of the release.

Approved for release: none

These are the files to test. Only they can be published. They come from the workflow run that made the draft. The time is when that run finished building them.

```
Tested files were built from: 2c97e43dca9d2f042330842d25a99c75f98e21e0
Tested files were built at: 2026-12-30T09:55:07Z
Tested file: c10ca20633deb60a27b2b1179abd7a16e41e2a6d4a83919f0ba6a2037566c248  Pathly-1.0.0-Portable-x64.zip
Tested file: d7d16abe1dc92ca90e0064644a05e8a42c3280d955e8016c89aa20e1af4f833f  Pathly-1.0.0-Lightweight-x64.zip
Tested file: b223df29da8b39b0dc407ca50a4e125d90585a5be0eba1503e0cef8542da9bab  Pathly-1.0.0-Setup-x64.exe
```

If a single item is ever deleted without appearing in the Recycle Bin, stop the release.

How to write a result: `Passed, 2027-01-15, Samsung T7`, with your own date and equipment. This exact form is the only one that counts. The date is the day in UTC. It can't be before the day the files were built, or in the future. **Failed**. `Not claimed`, for Windows 10 only, if it stays untested and nothing says that it is supported. The words **Simulated** (the logic was tested with controlled input) and **open** (still to be done on real equipment) disappear once a check is done.

Test the files from the draft release, not a build of your own: they are the ones that get published.

The table shows the state for 1.0.0, whose file operations are the same as in 0.4.0. Development and automated tests use Windows 11 and one internal NTFS drive.

| # | Check | Result | What was done, and what remains |
|---|---|---|---|
| 1 | USB stick (removable) | Simulated, open | Deletion is refused for every drive type except "fixed" (automated). Remaining: steps A. |
| 2 | External USB disk that Windows reports as fixed | Simulated, open | Refused unless Windows has recorded a Recycle Bin size for it. Success needs proof that the item is in the bin. Remaining: steps B. **The most important open check.** |
| 3 | Network share | Passed over loopback, open | Real SMB through `\\localhost\C$`: check, copy, move, conflicts, refusal to delete. Remaining: another computer, a share that needs a password, a NAS that isn't Windows. |
| 4 | Transfer between volumes | Passed over loopback, open | Windows treats the share as another volume and really copies, then deletes. Files, folders, a locked file, links and unreadable folders were covered. Remaining: two real drives, and a FAT32 or exFAT target. |
| 5 | Interrupted transfer | Cancelling passed; unplugging Not tested, open | A cancelled move between volumes lost none of 200 files. Remaining: steps C. |
| 6 | OneDrive online-only files | Simulated, open | Recognised by attributes, never opened while checking. Remaining: steps D. |
| 7 | Dragging out with a real mouse | Simulated, open | The drag data and the copy-only rule are tested. Remaining: drag to the desktop, Explorer, an e-mail. |
| 8 | Two displays with different scaling | Simulated, open | 125, 150 and 175 % through Windows' own message. Remaining: move the window between two real displays. |
| 9 | Windows 10 | Not tested, open | Never tested, and the README says so. Remaining: start, paste, copy, delete, installer. |
| 10 | Narrator | Names, roles and states tested; open | Remaining: listen to the main workflow and one dialog. |
| 11 | Lightweight version without .NET 10 | Simulated, open | Started with the runtime hidden. Remaining: a PC that never had .NET. |
| 12 | Installer on a clean PC | Passed on a development PC, open | Install, upgrade while running, removal. Remaining: SmartScreen, a PC with an antivirus of another maker. |

Use only copies of unimportant files.

**A. USB stick.** Copy a test folder to the stick and check it in Pathly. Copy and move to and from it. Delete: it must be refused with "This drive has no Recycle Bin", and the files must still be there.

**B. External disk.** Delete one small file. Either it is refused and still there, or it appears in the Recycle Bin and can be restored. Then lower that drive's Recycle Bin size in Windows below the size of a second test file, and delete that file: it must be refused. Repeat with a folder.

**C. Interruption.** Move a folder of about 1 GB to the stick and pull the stick half-way. Every file must still exist at the source or be complete on the stick. Pathly must report a failure and stay usable.

**D. OneDrive.** Use "Free up space" on a test file. Checking it in Pathly must not download it. Then copy, move and delete it.

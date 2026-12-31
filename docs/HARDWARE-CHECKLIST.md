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

| # | Check | Priority | Result | What was done, and what remains |
|---|---|---|---|---|
| 1 | USB stick (removable) | MANDATORY | Simulated, open | Deletion is refused for every drive type except "fixed" (automated). Remaining: steps A. |
| 2 | External USB disk that Windows reports as fixed | MANDATORY | Simulated, open | Refused unless Windows has recorded a Recycle Bin size for it. Success needs proof that the item is in the bin. Remaining: steps B. **The most important open check.** |
| 3 | Network share | MANDATORY | Passed over loopback, open | Real SMB through `\\localhost\C$`: check, copy, move, conflicts, refusal to delete. Remaining: another computer, a share that needs a password, a NAS that isn't Windows. |
| 4 | Transfer between volumes | MANDATORY | Passed over loopback, open | Windows treats the share as another volume and really copies, then deletes. Files, folders, a locked file, links and unreadable folders were covered. Remaining: two real drives, and a FAT32 or exFAT target. Names must never be silently truncated: if the target file system cannot store the full name, the operation must fail with a clear error. |
| 5 | Interrupted transfer — cancel | MANDATORY | Cancelling passed, open | A cancelled move between volumes lost none of 200 files. Remaining: steps C (cancel path). |
| 6 | Interrupted transfer — unplug USB during MOVE | MANDATORY | Not tested, open | Move a folder to a USB drive and unplug the cable mid-transfer. Every file must still exist at the source or be complete on the target. Pathly must report a failure and stay usable. Remaining: steps C-USB. |
| 7 | Disconnected network during COPY/MOVE | MANDATORY | Not tested, open | Start a copy or move to a network share and disconnect the network adapter mid-transfer. No file must be lost: every file must remain at the source or be complete on the target. Pathly must report a failure and stay usable. Remaining: steps E. |
| 8 | Copy to nearly full drive | MANDATORY | Not tested, open | Copy a set of files to a drive with less free space than needed. The operation must fail cleanly with a clear error. Files already copied must remain intact; no source file may be lost. Remaining: steps F. |
| 9 | OneDrive online-only files | MANDATORY | Simulated, open | Recognised by attributes, never opened while checking. Remaining: steps D. |
| 10 | Dragging out with a real mouse | MANDATORY | Simulated, open | The drag data and the copy-only rule are tested. Remaining: drag to the desktop, Explorer, an e-mail. |
| 11 | Two displays with different scaling | OPTIONAL | Simulated, open | 125, 150, 175 and 200 % through Windows' own message (automated). Remaining: move the window between two real displays. |
| 12 | Windows 10 | OPTIONAL | Not tested, open | Never tested, and the README says so. `Not claimed` if it stays untested and nothing says that it is supported. Remaining: start, paste, copy, delete, installer. |
| 13 | Narrator | OPTIONAL | Names, roles and states tested; open | Remaining: listen to the main workflow and one dialog. |
| 14 | Lightweight version without .NET 10 | MANDATORY | Simulated, open | Started with the runtime hidden. Remaining: a PC that never had .NET. |
| 15 | Installer on a clean PC | MANDATORY | Passed on a development PC, open | Install, upgrade while running, removal. Remaining: SmartScreen, a PC with an antivirus of another maker. |

Use only copies of unimportant files.

**A. USB stick.** Copy a test folder to the stick and check it in Pathly. Copy and move to and from it. Delete: it must be refused with "This drive has no Recycle Bin", and the files must still be there.

**B. External disk.** Delete one small file. Either it is refused and still there, or it appears in the Recycle Bin and can be restored. Then lower that drive's Recycle Bin size in Windows below the size of a second test file, and delete that file: it must be refused. Repeat with a folder.

**C. Interruption.** Move a folder of about 1 GB to the stick and pull the stick half-way. Every file must still exist at the source or be complete on the stick. Pathly must report a failure and stay usable.

**C-USB. Unplug USB during MOVE.** Move a folder of about 1 GB to a USB drive. When approximately half of the files have transferred, unplug the USB cable. Every file must still exist at the source or be complete on the USB drive. Reconnect the drive and verify. Pathly must report a failure and stay usable.

**D. OneDrive.** Use "Free up space" on a test file. Checking it in Pathly must not download it. Then copy, move and delete it.

**E. Disconnected network during COPY/MOVE.** Start a copy of a large folder to a network share. Disable the network adapter in Windows (Settings > Network > Advanced > Disable) while the transfer is in progress. No source file may be lost. Pathly must report a failure and stay usable. Repeat with a move operation. Re-enable the adapter.

**F. Copy to nearly full drive.** Shrink a partition or use a small USB drive so that less than 50 MB is free. Copy a set of files totalling 100 MB or more to it. The operation must fail with a clear error once the drive is full. Files already copied must remain intact. No source file may be lost or truncated.

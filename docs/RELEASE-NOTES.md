# Release notes

## 0.9.0 Beta

> **Beta.** Not fully tested on USB, external and network drives. Use Copy there, not Move, and keep backups. Not tested on Windows 10. The app is unsigned, so SmartScreen may warn.

A public beta of Pathly, a small Windows app for lists of files. Paste paths, folders or links, see what really exists, and act on the ones you pick.

- **Check a whole list at once**: local files, network folders, relative paths and web links, from pasted text, dropped files, TXT or CSV.
- **Select** everything that was found, or search, filter, sort and pick.
- **Copy, move, download** or drag the files out. Before a file is replaced you see both versions, and a copy that would leave something out is announced before it starts.
- **Delete to the Recycle Bin only.** Pathly asks first, never deletes permanently, and refuses when recycling isn't certain.
- **Locate missing files** by name in a folder you choose.
- **Export** the results, or copy paths and names as text.

**Speed**
- Pasting 10,000 paths completes in about 120 ms with a UI pause under 60 ms.
- Sorting 10,000 items takes under 60 ms and never blocks the UI thread: sort keys are captured on the UI thread and sorted in the background.
- Pasting and sorting large lists no longer stalls the window.

**UI**
- New icon: a P made of a stem and a lens, replacing the check-mark logo.
- Column headers align exactly with cell content at every column width and DPI scale (125–200 %).
- Row stripes are removed for a calmer, more compact appearance.
- Spacing and density have been tightened throughout.

**Testing**
- USB, external and network drives have not been fully tested on real hardware. The hardware checklist tracks what has been verified with automated tests and loopback, and what remains to be tested on real equipment.

The functions are the same as in 0.5.0.

## 0.5.0

The first version with public source code. The functions are the same as in 0.4.0.

- New logo: a backslash and a slash, as in every path and link, that form a check mark. It replaces the icon of the program, the installer and the shortcuts.
- The license and the notices for Microsoft's .NET are included in every download that contains it.
- The installer's entry in Settings > Apps links to the website, the issue list and the releases.
- Pathly gives its real version number when it checks a web link. Before, the number was fixed.

## 0.4.0

No new features. This version makes file operations safer, polishes the wording, and adds an installer.

**Deleting**
- Folders are checked as thoroughly as files immediately before Windows deletes them: what they are, where they really are, and whether they still fit in the Recycle Bin.
- Anything that was replaced, turned into a link or became unreadable since the first check is left alone.
- Recycle Bin settings of an unexpected kind count as unknown, and unknown means nothing is deleted.
- The confirmation no longer promises that everything can be restored. It says what happens to items that can't be recycled.
- Checking many files before deleting them is much faster.

**Copying and moving**
- A folder that can't be inspected completely is no longer moved to another drive.
- A drive and a network share that leads to it are recognised as separate places, so links are checked there too.
- If a copy would leave something out, Pathly asks before it starts and reports the copy as incomplete.
- Links to files are never moved over another file or to another drive.
- Files are replaced only where the destination folder can be positively identified.

**Downloads and saving**
- Only the exact temporary file that Pathly created is ever renamed or removed.

**Window**
- Cancelling an operation also removes a question it was about to ask. Closing the window while a question is open works the first time.
- Signing out of Windows, or updating Pathly, waits for a running file operation.
- Undo finds entries whose files were moved after the entries had left the list.
- Short explanations of a problem are shown at once. Status colours are easier to read on selected rows.
- `\\?\` paths that would mean a different item without that prefix are rejected instead of being changed.

**Distribution**
- New: an installer for the current user that needs no administrator rights.
- File names contain the version, and checksums are provided.

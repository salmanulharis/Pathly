# Releasing a version

Nothing is published automatically. A push to `main` builds and checks all packages, but doesn't offer them for download.

## 1. Prepare a draft
1. Set the version in `Directory.Build.props` and describe it in [RELEASE-NOTES.md](RELEASE-NOTES.md) under a heading with the same number. Push to `main`.
2. On GitHub, open **Actions > Release > Run workflow**, enter the version and choose **draft**.

The workflow builds and checks the packages and stores them in a draft release. Only people who can write to the repository can see or download it. There is no tag yet, and the website ignores it.

## 2. Test it
1. Download the files from the draft and compare them with `SHA256SUMS.txt`.
2. Work through [HARDWARE-CHECKLIST.md](HARDWARE-CHECKLIST.md) with exactly these files, and record each result in the table.
3. If something has to be fixed in the program, delete the draft and start again. Changes in `docs`, `website` and `README.md` are fine.

## 3. Publish
1. When every check is done, change the line in the checklist to `Approved for release: <version>`. Push to `main`.
2. Run the workflow again with the same version and **publish**.
3. When the checks have passed, the run waits. Open it, choose **Review deployments** and approve `release`.
4. Remove the notice "There is no public download yet" from `README.md`.

The workflow refuses if a check is still open, if the files in the draft have changed, or if the program's source has changed since they were built. Otherwise it makes the draft public and creates the tag `v<version>` on the commit it was built from. The website then offers the downloads by itself.

**Don't press "Publish release" on the draft.** That would skip all these checks.

| File | |
|---|---|
| `Pathly-<version>-Portable-x64.zip` | Primary download |
| `Pathly-<version>-Lightweight-x64.zip` | Needs the .NET 10 Desktop Runtime |
| `Pathly-<version>-Setup-x64.exe` | Per-user installer |
| `SHA256SUMS.txt` | Checksums |

**To withdraw a version**, delete its release on GitHub. The website then offers the previous one, or none.

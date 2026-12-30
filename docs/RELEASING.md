# Releasing a version

Nothing is published automatically. A push to `main` builds and checks all packages, but doesn't offer them for download.

1. Work through [HARDWARE-CHECKLIST.md](HARDWARE-CHECKLIST.md) with the packages from `publish.ps1`, and record the results.
2. Set the version in `Directory.Build.props` and describe it in [RELEASE-NOTES.md](RELEASE-NOTES.md) under a heading with the same number.
3. When every check that matters has passed, change the line in the checklist to `Approved for release: <version>`. Push to `main`.
4. On GitHub, open **Actions > Release > Run workflow** and enter the version.
5. When all checks have passed, the run waits. Open it, choose **Review deployments** and approve `release`.

The workflow builds the packages again, starts each one, creates the tag `v<version>` and publishes the release with its checksums. The website finds it by itself: it offers the newest release that isn't a pre-release and has all four files.

| File | |
|---|---|
| `Pathly-<version>-Portable-x64.zip` | Primary download |
| `Pathly-<version>-Lightweight-x64.zip` | Needs the .NET 10 Desktop Runtime |
| `Pathly-<version>-Setup-x64.exe` | Per-user installer |
| `SHA256SUMS.txt` | Checksums |

The files that are published come from GitHub's build computer, so they aren't byte for byte the ones from step 1. For a last look, install the published version on a PC before you announce it.

**To withdraw a version**, delete its release on GitHub. The website then offers the previous one, or none.

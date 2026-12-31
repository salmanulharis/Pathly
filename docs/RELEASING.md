# Releasing a version

Nothing is published automatically. A push to `main` builds and checks all packages, but doesn't offer them for download.

## 1. Prepare a draft
1. Set the version in `Directory.Build.props` and describe it in [RELEASE-NOTES.md](RELEASE-NOTES.md) under a heading with the same number. Push to `main`.
2. On GitHub, open **Actions > Release > Run workflow**, enter the version and choose **draft**.

The workflow builds and checks the packages and stores them in a draft release. Only people who can write to the repository can see or download it. There is no tag yet, and the website ignores it.

3. Copy the commit and the three checksums from the summary of the run into [HARDWARE-CHECKLIST.md](HARDWARE-CHECKLIST.md). They tie the approval to these files.
4. Add the time the build finished: the end of the step **Build and validate the packages** in the job **Prepare the draft**. This command shows it, with the number of the run from its address:

   ```
   gh api repos/salmanulharis/Pathly/actions/runs/<number>/jobs --jq '.jobs[] | select(.name == "Prepare the draft") | .steps[] | select(.name == "Build and validate the packages") | .completed_at'
   ```

   No check from before that day counts. The workflow compares the time with the files inside the packages and with the time GitHub received them, so a wrong one is refused.

## 2. Test it
1. Download the files from the draft and compare them with `SHA256SUMS.txt`.
2. Work through [HARDWARE-CHECKLIST.md](HARDWARE-CHECKLIST.md) with exactly these files, and record each result in the table.
3. If something has to be fixed in the program, delete the draft and start again. Changes in `docs`, `website`, `tests` and `README.md` are fine. Changes in `.github/workflows` are not: GitHub doesn't let a workflow publish a version whose workflow files differ from those in `main`.

## 3. Publish
1. When every check is done, change the line in the checklist to `Approved for release: <version>`. Push to `main`.
2. Run the workflow again with the same version and **publish**. Don't push anything until it has finished.
3. When the checks have passed, the run waits. Set the rule "Release lock" to **Disabled** under **Settings > Rules > Rulesets**.
4. Open the run, choose **Review deployments** and approve `release`.
5. Set "Release lock" to **Active** again, whether the run succeeded or not.
6. After a stable (non-beta) release, update `README.md` and the website to remove any beta warning.

After your approval, the workflow checks everything again. It refuses if
- anything was pushed to `main` since the run was started, even a correction in the checklist,
- the draft, its files or its commit differ from what the checklist says,
- the build time in the checklist doesn't fit the packages and their upload,
- the program's source has changed since the packages were built.

For 1.0.0 and later, it also refuses if
- a check isn't written as passed, or its date isn't valid, is before the day the packages were built, or is in the future.

Versions below 1.0.0 skip the check-completion and check-date rules, so they can be published as pre-releases while hardware testing is still open. They are marked as GitHub pre-releases and are never "latest".

Then start a new run. Otherwise it makes the draft public and creates the tag `v<version>` on the commit it was built from. The website then offers the downloads by itself.

**Don't press "Publish release" on the draft.** That would skip all these checks. The rule "Release lock" stops it: while it is active, nobody can create a tag, and a release can't become public without one.

| File | |
|---|---|
| `Pathly-<version>-Portable-x64.zip` | Primary download |
| `Pathly-<version>-Lightweight-x64.zip` | Needs the .NET 10 Desktop Runtime |
| `Pathly-<version>-Setup-x64.exe` | Per-user installer |
| `SHA256SUMS.txt` | Checksums |

**To withdraw a version**, delete its release on GitHub. The website then offers the previous one, or none.

# Releasing a version

Commits, pull requests and merges only run tests. Packages are built only when an exact version tag like `v1.2.3` is pushed. Tags like `v1.2.3-rc1` do nothing.

1. **Set the version and notes.** Change the version in `Directory.Build.props` and describe it in [RELEASE-NOTES.md](RELEASE-NOTES.md) under a heading with the same number.
2. **Merge** this to `main` through a pull request.
3. **From 1.0.0 on, test first.** Build the packages with `publish.ps1` from that commit, do every check in [HARDWARE-CHECKLIST.md](HARDWARE-CHECKLIST.md), and merge the results, the tested commit and `Approved for release: <version>`. Versions below 1.0.0 skip this step. They become pre-releases and are never "latest".
4. **Push the tag**, on a commit of `main` that has all of this:

   ```
   git switch main
   git pull
   git tag v1.2.3
   git push origin v1.2.3
   ```

5. **Approve.** The run checks the tag, runs the tests, builds the packages and stores them in a private draft. Then it waits. If you want, download the files from the draft and try them. Open the run, choose **Review deployments** and approve `release`. The run compares the files with the ones it built and makes them public. The website then offers them by itself.

After the first version without "beta", remove the beta warnings from `README.md` and the website.

**Never press "Publish release" on a draft.** It would become public at once, without your approval of `release` and without the last check. Nothing else prevents it.

## If a run fails before the version is public
Look on the [Releases](https://github.com/salmanulharis/Pathly/releases) page first. If the version is public there, don't reuse its number: release a new one.

1. Delete the draft of this version, if there is one. Every run refuses to replace it.
2. If the cause was temporary, such as a network error, choose **Re-run all jobs** in the run.
3. If something has to be changed, delete the tag, merge the fix, and push the tag again on the new commit:

   ```
   git push origin --delete v1.2.3
   git tag -d v1.2.3
   ```

The same applies if you reject the approval.

## To withdraw a version
Delete its release on GitHub, but keep the tag. The website then offers the previous version, or none.

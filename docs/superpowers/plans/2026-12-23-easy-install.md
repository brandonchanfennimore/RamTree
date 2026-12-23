# Easy install: plan

**Spec:** `docs/superpowers/specs/2026-12-23-easy-install-design.md`

**Constraints:** C# 5 only (no `?.`, `$""` or `out var`), x64, no packages. Asset names are exactly `RAMTree-mac.zip` and `RAMTree.exe`.

- [ ] `windows/RAMTree.cs`: the app, with `--test` and `--screenshots <folder>` as on the Mac
- [ ] `windows/build.ps1`, `windows/AppIcon.ico`: build to `windows/RAMTree.exe`
- [x] `build.sh`: `ARCHS`, `DEST` and `VERSION` overrides; defaults unchanged
- [ ] `install.sh`, `install.ps1`: `RAMTREE_URL` overrides the download, for testing
- [ ] `.github/workflows/build.yml`: build, self-check and test-install on both systems; publish on a `v*` tag
- [x] `README.md`: install commands first, building from source second

**Checks that matter most**
- A reused process number is never quit.
- An app in the tray stays open after a normal close: offer to end it.
- Starting a game from Steam must not count it as Steam.
- Installing while RAMTree is running stops with a clear message.
- A failed download leaves the installed copy untouched.

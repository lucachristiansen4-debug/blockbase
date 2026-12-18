# BlockBase release instructions

The user explicitly asked that future BlockBase updates be published to `lucachristiansen4-debug/blockbase`. This is standing authorization for routine BlockBase source changes and release publishing.

- Keep `VERSION` as the current base version and use `BuildBlockBase.ps1` for local builds.
- A commit pushed to `main` starts `.github/workflows/release.yml`, builds a versioned installer, and publishes it as a GitHub Release.
- For every future requested BlockBase update, finish and build the change, upload the source changes and any required assets to the repository, then check the Actions run and resulting release before reporting completion.
- Do not include generated `.exe` files or `.blockbase-build` outputs in source commits; the workflow creates the release installer.

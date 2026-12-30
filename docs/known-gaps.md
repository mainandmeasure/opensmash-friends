# OpenSmash foundation fixture

The pre-commit foundation check uses the local test installation at
`D:/Games/PC Recompilations/Friends_Mods_Test/OpenSmash`. It requires
`dump/modules/main.reloc.bin`, which comes from preparing an authorized game
dump in that installation. The launcher repository does not generate or store
the binary. The maintainer of the local OpenSmash test installation owns
preparing the fixture.

Enable the versioned hook after checkout with
`git config core.hooksPath .githooks`. In a linked worktree that already uses
worktree-specific Git settings, use `git config --worktree core.hooksPath .githooks`
to keep the other worktrees on their existing hook configuration.

For a fixture-only commit while the local game dump is unavailable, use Git Bash.

```sh
git add -- friends_addon/tests/fixtures/
SKIP_FOUNDATION_CHECK=1 git commit -m "test: update catalog discovery fixtures" -- friends_addon/tests/fixtures/
```

The exception applies only when every path in the commit is under
`friends_addon/tests/fixtures/`. The release script still requires a foundation
stamp for the exact release inventory.

## WebView2 manual probe

The browser probe runs on a WinForms message loop. The automated test
environment rejected launching its visible window, so taskbar and foreground
behavior remain unverified. Browser diagnostics from the isolated desktop can
verify document readiness, feed status, and listing output without an
interactive window.

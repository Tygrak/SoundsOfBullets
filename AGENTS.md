# AGENTS.md

## Do not kill the user's Godot editor

The Godot editor and the headless test binary are the **same executable**. Any
`Get-Process *Godot* | Stop-Process` or `taskkill /IM Godot*.exe` closes the
user's editor windows along with your test runs. This already happened once.

Rules:

- Let test runs exit on their own (`--quit-after N`). They always do.
- If something must be stopped, use `tools\stop-test-godot.ps1` (`-DryRun` to
  preview). It skips anything with `--editor` and only matches `--headless` or
  `--position` runs.
- Never match on the process name alone.

## Test runs are silent

Any `SOB_*` env flag mutes the master bus (`DebugFlags.TestFlags`); `SOB_SOUND=1`
overrides it. Keep new hooks in that list.

## Build / test loop

```powershell
dotnet build
& "C:\Users\Admin\Desktop\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe" `
    --headless --path . --fixed-fps 60 --quit-after 1200
```

Set env flags in the same shell command as the run — they do not persist.
Screenshots need a windowed run parked off-screen (`--position 4200,3200`),
never `--headless`.

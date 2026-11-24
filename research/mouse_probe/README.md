# Raw mouse input probe

Checks that Godot's captured-mode mouse motion on Windows is raw device counts, unaffected by Windows pointer speed and "Enhance pointer precision". It gates the captured-mouse sensitivity work.

Run, from the repository root in PowerShell:

```powershell
$env:PRECISION_ARENA_GODOT = [Environment]::GetEnvironmentVariable('PRECISION_ARENA_GODOT','User'); & $env:PRECISION_ARENA_GODOT --path research/mouse_probe
```

Keys: Space toggles captured/visible, R resets totals, Escape quits. The label shows the mode, the summed `screen_relative` X/Y for each mode, and event counts.

## Procedure

Setup: mark two points A and B 10 cm apart on the desk. Keep the probe window focused throughout, and press R after every Space toggle and before every move.

- **Run A:** Windows pointer speed 10/11 with "Enhance pointer precision" on. In captured mode, move A to B once slowly and once fast, pressing R between moves. Do the same in visible mode.
- **Run B:** pointer speed 6/11 with "Enhance pointer precision" off. Repeat the captured moves.

**Pass:** all four captured totals agree within 5%, and the visible fast and slow totals differ by more than 10% in Run A (this shows acceleration is visible to the probe).

## Results

| Run | Mode | Move | X total | Y total | Events |
|-----|------|------|---------|---------|--------|
| A | captured | slow | | | |
| A | captured | fast | | | |
| A | visible | slow | | | |
| A | visible | fast | | | |
| B | captured | slow | | | |
| B | captured | fast | | | |

Verdict:

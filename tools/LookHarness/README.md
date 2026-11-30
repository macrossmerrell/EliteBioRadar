# LookHarness

A regression check for the planet looks. It takes every body in `LookVerdicts.log` (your RIGHT / WRONG marks), and works out each one's look with the app's own code:

- the same Scan parser;
- the same lighting star, distance and flux maths;
- the same shader choice and look functions.

It writes one line per body, then compares two runs.

**The rule it enforces:** after a look change, no body marked RIGHT may draw differently.

## Use

From the repository root:

```powershell
# 1. before touching PlanetRenderer.cs
dotnet run --project tools/LookHarness -c Release -- snapshot baseline

# 2. make the change, then
dotnet run --project tools/LookHarness -c Release -- check
```

`check` makes a `current` snapshot and compares it with `baseline`. For every body whose look changed, it lists the values that moved, with RIGHT bodies first.

| Exit code | Meaning |
|---|---|
| `0` | No RIGHT body moved |
| `2` | At least one RIGHT body moved |
| `1` | Usage error or missing file |

Other commands:

- `snapshot <name>`: write `out/<name>.txt`.
- `diff <old> <new>`: compare two snapshots.

## Options

| Option | Default |
|---|---|
| `--verdicts <path>` | `src/EliteBioRadar/bin/Release/net10.0-windows/BioRadar-App/LookVerdicts.log` |
| `--journals <folder>` | The game's journal folder under Saved Games |

## Notes

- `out/` is git-ignored. Snapshots hold your own exploration data and only make sense against your own journals.
- A body whose Scan is no longer in the journals is listed as `NO SCAN IN JOURNALS` and is never reported as changed.
- The harness is not in the solution, so building the app does not build it. `dotnet run` builds the app's classes first.

# Overshoot

A Windows desktop program that shows Betaflight blackbox logs and will help with PID and filter tuning.
It works offline. Your logs never leave your PC.

> **In development.** There is no download yet. The list below shows what already works.

## Status

- [x] **1. CSV import and log viewer**
- [ ] 2. Step response
- [ ] 3. Noise analysis
- [ ] 4. Raw log import (.bbl, .bfl)
- [ ] 5. Comparison and tuning hints
- [ ] 6. 3D replay
- [ ] 7. First release

## What works now

- Open blackbox CSV files by drag and drop or from the menu, also several at once
- Setpoint, gyro, P/I/D/F terms, motors and throttle in charts that zoom and move together
- Select a time range and read the values under the mouse
- Settings from the log, if the file contains them
- Clear messages about damaged rows, gaps and missing fields
- English, German and French
- A synthetic demo log, clearly labelled, to try the program without a real flight

Press **F1** in the program to see all shortcuts.

## Known limitations

- The import was tested with made-up CSV files that follow the known layouts, not yet with a CSV from a real flight.
- Raw .bbl and .bfl files cannot be opened yet. Export them as CSV first.
- Some CSV files contain no settings. Then PIDs and filters are unknown, and Overshoot says so.
- The French texts have not been checked by a native speaker.

## Build it yourself

You need Windows and Visual Studio 2026 with the ".NET desktop development" workload.
Open `Overshoot.slnx`, set `Overshoot.App` as the startup project and press **F5**.

| Folder | Content |
|---|---|
| `src/Overshoot.Core` | Reading logs and maths, without any user interface |
| `src/Overshoot.App` | The window, charts and texts |
| `tests/Overshoot.Tests` | Automatic tests |

## License

[MIT](LICENSE). Licenses of the packages used: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

<img src="docs/icon.png" width="72" align="left" alt="">

# Overshoot

A Windows program that analyses Betaflight blackbox logs for PID and filter tuning.
It works offline. Your logs never leave your PC.

**[Download Overshoot.exe](https://github.com/Delete-Lukas/overshoot/releases)** · Windows 10 or 11, 64 bit · nothing to install

> ⚠️ **Not tested on a real quad yet.** Nobody has flown a quad with the PIDs or filters that Overshoot suggests.
> The maths was only checked with automatic tests, simulated flights and a few public logs.
> Change little, write down your old values, and check the motor temperature after every change.
>
> The .exe is not signed, so Windows may warn you on the first start.

<!-- GIF placeholder: record a short tour, save it as docs/demo.gif and replace the next line with ![Overshoot](docs/demo.gif) -->
![Tune finder with the synthetic demo log](docs/tune.png)

*All pictures here show the built-in synthetic demo, not a real flight.*

## First steps

1. No log yet? **How do I record a good log?** on the start page explains the test flight.
2. Start `Overshoot.exe` and press **Ctrl+D** for the demo, or drop a `.bbl`, `.bfl` or blackbox `.csv` file on the window.
3. The **Tuning guide** shows one next step, with commands for Betaflight and commands to undo them.
4. Change it, fly the same test flight again and click **Open the flight after the change**. The guide says whether it helped.

**All tools** shows the pages for detailed analysis. Tick flights on the left to compare them (up to 4).
In the log viewer, hold **Shift** and drag to select a part of the flight. All pages then use only this part.

**F1** shows all shortcuts. Double-click a chart to make it big. **Ctrl+S** saves the page as PNG, **Ctrl+R** saves a report.

## What it can do

| Page | What you see |
|---|---|
| Tuning guide | For beginners: is the log good enough, what is the one next step, and did the last change help? |
| What do you feel? | Choose a problem like “bounces after a flick” and see common reasons and what your log says |
| Tune finder | Learns from a normal flight how your quad reacts, predicts what other PIDs would do and suggests one small step: calm, balanced or sharp |
| What if? | Move your real P, I, D and F values and see what could happen: predicted curves, your quickest stick move with the new values, and plain sentences. Dangerous values get a warning and no commands |
| Filter finder | Suggests low-pass frequencies for the vibrations of this flight, with noise and delay before and after |
| Motor check | Which motor or propeller shakes the quad, which motors work harder, and possible desyncs |
| Propwash | How much the quad shakes after each throttle cut. A click opens the moment in the log viewer |
| Ranking | All open flights with points, and what was changed between them |
| Dictionary | The words of the hobby in simple sentences |
| Log viewer | Setpoint, gyro, P/I/D/F, motors, throttle, plus motor speed, battery, stick rate or debug values; arming and flight mode markers |
| Step response | Reaction to a stick jump with spread, overshoot, delay, rise time, bandwidth and number of flight parts used |
| Spectrum | Noise before and after the filters, D-term, filter delay, motor speed lines |
| Freq × throttle, Freq × time | Which vibration appears at which throttle or moment |
| PID error | How often each error occurs, and the error at slow and fast turns |
| Tuning hints | Fixed rules with evidence, a confidence level and one small change to try |
| Statistics | How the quad was really flown |
| Settings | All settings of the flights side by side, with search |
| PID sliders | Changes PIDs together and writes the commands for Betaflight |
| Filter simulator | Noise and delay with other gyro filters, before you fly them |
| PID simulator | What P, I, D and F do, on a simplified quad |
| 3D replay | Estimated attitude, sticks, artificial horizon and your flight video next to the charts |

**File → Save report** writes one web page with the most important charts, which you can send to a friend. **Save flight as CSV** exports the values for other programs.

The program speaks English, German and French.

![What could happen with more D](docs/what-if.png)
![Motor check finds a damaged propeller](docs/motors.png)
![Step response of two flights](docs/step-response.png)
![Vibration at each throttle position](docs/throttle-map.png)
![3D replay](docs/replay.png)

## How it works

```mermaid
flowchart LR
    A[".bbl / .bfl"] --> B["Own log reader"]
    C[".csv"] --> D["CSV reader"]
    B --> E["Flight: time, values, settings"]
    D --> E
    E --> F["Step response<br>Wiener deconvolution"]
    E --> G["Noise<br>Fourier transform"]
    E --> H["Attitude<br>gyro + accelerometer"]
    E --> M["Model of the quad<br>learned from the flight"]
    M --> N["Tune finder<br>prediction"]
    N --> J
    F --> I["Tuning hints<br>fixed rules"]
    G --> I
    I --> L["Tuning guide<br>one next step"]
    F --> J["Charts, tables, PNG"]
    G --> J
    I --> J
    H --> K["3D replay"]
```

- Sample rate, PIDs and filters always come from the log. If something is missing, Overshoot says what and why.
- The step response asks: which reaction explains the gyro best, if the setpoint was the cause? Parts with little stick movement are skipped.
- The Tune finder compares its learned model with the measured reaction. If they do not match, it shows no prediction.
- The Motor check uses the different motor speeds (RPM telemetry) to tell which vibration comes from which motor.
- The tests fly a simulated quad with other PIDs and check that the prediction was right.
- The tests compare the maths with signals whose correct answer is known, for example a calculated quad with exactly 37 % overshoot.

## Compared with other programs

This is based on public descriptions from December 2026, not on using the programs side by side. Tell us if something is wrong.
Overshoot is not connected to these projects and contains none of their code.

| | Overshoot | Betaflight app | [PIDtoolbox](https://pidtoolbox.com/) / [PIDscope](https://github.com/dzikus/PIDscope) |
|---|---|---|---|
| Suggests PIDs | from a normal flight, with a prediction chart and undo commands | [experimental Autotune](https://betaflight.com/docs/wiki/release/Betaflight-2026-12-Release-Notes) from a special chirp flight | PIDscope: yes, from a chirp flight or ordinary flying |
| Suggests filters | yes, with noise and delay before and after | not found | PIDscope: yes |
| Names the motor that shakes | yes | not found | not found |
| Measures propwash | yes | not found | not found |
| Guide for beginners with one next step | yes | not found | not found |
| Exports video with overlay, flight path | **no** | yes | not found |
| Works on Mac and Linux | **no** | yes | PIDscope: yes |
| All source code is open | yes | yes | PIDscope: all except its filter advisor and model |
| Tested by many pilots | **no** | yes | PIDtoolbox: yes |

**Also missing in Overshoot:**
- ArduPilot and KISS logs. INAV logs may open, but were never tested.
- Analysis of chirp test flights
- Motor speed estimated from noise. Overshoot needs RPM telemetry in the log.
- Flying the PID simulator with a radio

## Known limitations

- **No suggestion was tested on a real quad.** The Tune finder and Filter finder were checked with simulated flights and five public logs.
- The Tune finder and the page “What if?” use a simple model with one motor time and one delay. It ignores wind, battery voltage and TPA. Two halves of the same flight can give different results.
- The limits for vibration, propwash and the points in the ranking are our own choice.
- The commands of the Filter finder need Betaflight 4.4 or newer.
- Only a few public logs were tested (Betaflight 3.2, 4.2, 4.5.1 and 4.5.2). Logs from Betaflight 2026.12 store some values differently; this was built from the source code, without a real log. A CSV export of a real flight was not tested.
- The limits of the tuning hints and the tuning guide are rules of thumb. They were not derived from test flights.
- The guide's commands were checked against the setting names in the source code of Betaflight 4.4, 4.5 and 2025.12, but not yet on a real quad.
- The log does not contain the motor temperature. The guide asks you for it.
- The 3D replay shows an estimate. The heading drifts, there is no position, and its directions could only partly be checked with real logs.
- The filter simulator covers only the gyro filters, without the dynamic notch.
- Stick rate works with the rates types "Betaflight" and "Actual" only.
- Which flight videos can be played depends on Windows.
- The French texts have not been checked by a native speaker.

## Build it yourself

You need Windows and Visual Studio 2026 with the ".NET desktop development" workload.
Open `Overshoot.slnx`, set `Overshoot.App` as the startup project and press **F5**.

| Folder | Content |
|---|---|
| `src/Overshoot.Core` | Reading logs and maths, without any user interface |
| `src/Overshoot.App` | The window, charts and texts |
| `tests/Overshoot.Tests` | Automatic tests |

A tag like `v0.3.0` makes GitHub run all tests and then publish the .exe.

## License

[MIT](LICENSE). Licenses of the packages used: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

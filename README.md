<img src="docs/icon.png" width="72" align="left" alt="">

# Overshoot

A Windows program that analyses Betaflight blackbox logs for PID and filter tuning.
It works offline. Your logs never leave your PC.

**[Download Overshoot.exe](https://github.com/Delete-Lukas/overshoot/releases)** · Windows 10 or 11, 64 bit · nothing to install

> Early version. The numbers were tested with calculated signals and a few public logs. Please check important results yourself.
> The .exe is not signed, so Windows may warn you on the first start.

<!-- GIF placeholder: record a short tour, save it as docs/demo.gif and replace the next line with ![Overshoot](docs/demo.gif) -->
![Step response of the synthetic demo log](docs/step-response.png)

*All pictures here show the built-in synthetic demo, not a real flight.*

## First steps

1. Start `Overshoot.exe` and press **Ctrl+D** for the demo, or drop a `.bbl`, `.bfl` or blackbox `.csv` file on the window.
2. Choose a page at the top.
3. Tick more flights on the left to compare them (up to 4). **+ Add** opens another file.
4. In the log viewer, hold **Shift** and drag to select a part of the flight. All pages then use only this part.

**F1** shows all shortcuts. Double-click a chart to make it big. **Ctrl+S** saves the page as PNG.

## What it can do

| Page | What you see |
|---|---|
| Log viewer | Setpoint, gyro, P/I/D/F, motors, throttle, plus motor speed, battery, stick rate or debug values; arming and flight mode markers |
| Step response | Reaction to a stick jump with spread, overshoot, delay, rise time, bandwidth and number of windows used |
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

The program speaks English, German and French.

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
    F --> I["Tuning hints<br>fixed rules"]
    G --> I
    F --> J["Charts, tables, PNG"]
    G --> J
    I --> J
    H --> K["3D replay"]
```

- Sample rate, PIDs and filters always come from the log. If something is missing, Overshoot says what and why.
- The step response asks: which reaction explains the gyro best, if the setpoint was the cause? Parts with little stick movement are skipped.
- The tests compare the maths with signals whose correct answer is known, for example a calculated quad with exactly 37 % overshoot.

## Compared with PIDtoolbox

[PIDtoolbox](https://pidtoolbox.com/) was the model for the feature list. Overshoot is not connected to it and contains none of its code.
This comparison is based on the public descriptions of PIDtoolbox, not on using both programs side by side.

**Also in Overshoot, that we did not find described there:** tuning hints with evidence and confidence, missing data explained in every chart, German and French.

**Missing in Overshoot:**
- ArduPilot and KISS logs. INAV logs may open, but were never tested.
- Disturbance curves from chirp test flights
- Motor speed estimated from noise. Overshoot needs RPM telemetry in the log.
- Flying the PID simulator with a radio

## Known limitations

- Only a few public logs were tested (Betaflight 3.2, 4.2, 4.5.1 and 4.5.2). A CSV export of a real flight was not tested.
- The limits of the tuning hints are rules of thumb. They were not derived from test flights.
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

A tag like `v0.1.0` makes GitHub run all tests and then publish the .exe.

## License

[MIT](LICENSE). Licenses of the packages used: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

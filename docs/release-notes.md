## ⚠️ Not tested on a real quad yet

Nobody has flown a quad with the PIDs or filters that this version suggests. It was only checked with automatic tests, simulated flights and a few public logs. Change little, write down your old values, and check the motor temperature after every change. If the quad sounds or feels wrong, land and undo the change.

## New in 0.2.0

- **Tuning guide** for beginners: one next step with commands, undo commands and a check whether it helped
- **What do you feel?** and a **Dictionary** in simple words
- **Tune finder**: learns from a normal flight how your quad reacts and predicts what other PIDs would do
- **Filter finder**: fitting low-pass frequencies, with noise and delay before and after
- **Motor check**: which motor or propeller shakes, which motors work harder, possible desyncs
- **Propwash**: how much the quad shakes after each throttle cut
- **Ranking** of all open flights, **report** as a web page, **CSV export**
- The demo now is a simulated quad, with a third flight that has a damaged propeller

Fixed:
- Logs with `blackbox_high_resolution` were shown ten times too large.
- Stick and throttle values of Betaflight 2026.12 are converted (not tested with a real log).
- In small windows, pages can now be scrolled.

## Download

Download **Overshoot.exe** and start it, nothing needs to be installed. Windows may warn you because the program is not signed. `Overshoot.exe.sha256` contains the checksum of the file.

Please also read the [known limitations](https://github.com/Delete-Lukas/overshoot#known-limitations).

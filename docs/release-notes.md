## ⚠️ Not tested on a real quad yet

Nobody has flown a quad with the PIDs or filters that this version suggests or predicts. It was only checked with automatic tests, simulated flights and a few public logs. Change little, write down your old values, and check the motor temperature after every change. If the quad sounds or feels wrong, land and undo the change.

## New in 0.3.0

**What if?** is a new page that shows what could happen if you change P, I, D or F:

- The sliders start at the real values from your log.
- Charts show now and new: the reaction to a stick jump, your own quickest stick move with the new values, and how much wind and propwash is left.
- A table says in plain words what you could notice, for example "Flicks stop more cleanly" or "The motors get warmer".
- If the quad could start to shake by itself, you get a warning and no commands. Otherwise you get the commands, and the commands to undo them.

It needs a flight with enough quick stick moves. If there are too few, the page says so. More than 30 % away from the values you flew, the prediction is much less certain.

## Fixed

- **Please update if you use the Tune finder of 0.2.0:** it often counted the I value as too weak, so the safety reserve looked better than it was. The reserve and the wind and propwash curves are now calculated with the I value from your log.

## Changed

- "Own values" moved from the Tune finder to the new page.

## Download

Download **Overshoot.exe** and start it, nothing needs to be installed. Windows may warn you because the program is not signed. `Overshoot.exe.sha256` contains the checksum of the file.

Please also read the [known limitations](https://github.com/Delete-Lukas/overshoot#known-limitations).

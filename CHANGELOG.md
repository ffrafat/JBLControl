# Changelog

What changed in each version of JBLControl. Downloads and older notes are on the
[releases page](https://github.com/ffrafat/JBLControl/releases).

## 0.10.1 (2026-12-21)

### Linux

- Fixed: on some setups the window opened empty and see-through (seen in a UTM virtual machine, and
  possible with other virtual or unusual graphics drivers). JBLControl now draws with the processor instead
  of the graphics card, which works everywhere. To try the graphics card instead, start it with
  `JBLCONTROL_RENDERING=glx`.

Mac and Windows are unchanged apart from the version number.

## 0.10.0 (2026-12-21)

### New: JBLControl for Linux (preview)

- A Linux version with the same features as the Mac and Windows apps: presets, the custom equalizer with
  saved curves and the lock, battery, volume, Keep Awake, nearby speakers, auto-connect, low-battery
  notifications, launch at login, update checks and Copy Diagnostics.
- A GNOME-style window that follows your system's light or dark theme and accent color, plus a tray icon on
  desktops that have one (KDE, Cinnamon, Xfce, Ubuntu's GNOME; on stock GNOME, the AppIndicator extension).
- Talks to your speaker through BlueZ, Linux's Bluetooth service. x64 and Arm64 tarballs with an
  `install.sh` that installs for your user only (no sudo).
- New and not yet tried with a real speaker: if it doesn't find or connect to yours, please send Copy
  Diagnostics in an issue.

### New icon

- A simpler icon on every platform: the speaker in white on orange. It's also used for the Windows tray,
  installer and Store art, the Linux menu entry, and the website.

### Mac, Windows and Linux

Requested by users on Reddit:

- **Saved EQ curves**: the equalizer's **Saved** menu stores your custom curve under a name and switches back
  to it later. Speakers with the same bands share their saved curves.
- **Lock equalizer** (Settings, or the ••• / tray menu): stops presets and the custom EQ from changing by
  accident, with an **Unlock** button under the speaker.
- **Battery colors**: green from 50%, yellow from 30%, then orange, and red at 20% and below; green while
  charging.
- The window's **Details** section folds away, and remembers it.

### Speaker support

- **Charge 4** is now recognized, with battery and info: it sends all its info in one frame
  ([#15](https://github.com/ffrafat/JBLControl/pull/15), by @silex27).
- **Go 4**: presets now switch, using the frame JBL One sends
  ([#19](https://github.com/ffrafat/JBLControl/pull/19), by @hribcek), and its firmware shows as 0.7.4.1
  instead of 48.55.52.49 ([#22](https://github.com/ffrafat/JBLControl/issues/22)).
- **Go 5, Boombox 4 and Flip/Charge Essential 3 SE** are now recognized: they advertise their model in a
  different place, so they used to show as "unknown pid=?". They stay Experimental, so changing their EQ
  still needs **Allow experimental EQ**.
- **Stuck on "connecting"?** Copy Diagnostics now includes a log of each connection step and why it failed,
  so these reports can be fixed.
- **Windows**: a PC whose Bluetooth adapter has no Bluetooth LE now says so, instead of "Bluetooth is off".

### Thanks

- @silex27 and @hribcek for the code and captures above.
- Everyone who sent reports and diagnostics: @xyy2111, @reyzent, @Pranjaldakh, @JblLover, @zatokaa,
  @douglas1, @hexenboy, @chenzikai416, @JamieW105, @azanqasim39, @Sekerak1, @jensharvahab, @tallybar01,
  @leonitsarm-cmd, @ThekingBossCas and @Vtube.
- The Reddit users whose requests became saved curves, the EQ lock and the battery colors.

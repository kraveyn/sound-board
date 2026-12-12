# Sound Board

A small see-through widget for Windows that lets the right sound win. Everything that makes sound
lines up in a rack. When something higher in the rack starts playing, everything below it fades to
silence, then fades back to where it was when it stops.

Example: Spotify plays all day at the bottom of the rack. An Instagram reel starts in your browser,
Spotify fades out. The reel ends, Spotify fades back in.

![Welcome](screenshots/1-welcome.png) ![A higher source fades the one below it](screenshots/2-faded.png) ![Two browser tabs as two sources](screenshots/3-tabs.png) ![Fade timing](screenshots/4-fade-timing.png)

## Run it

Double-click `dist\SoundBoard.exe`. Nothing to install: it uses .NET Framework 4.8 and the Edge
WebView2 Runtime, which Windows 11 already has.

1. **Welcome**: press *Start listening*.
2. **Listen**: play the things you use together. Each one drops into the rack by itself.
3. **Rack**: it arranges itself. Music goes to the bottom, everything else lands on top.
4. **Arrange**: drag the units into the order you want, then press *Looks good*.

The **×** button hides the widget to the tray; it keeps working there. Right-click the tray icon for
*Open*, *Auto-fade*, *Start with Windows* and *Quit*. Quitting puts every volume back.

## How the rack decides

- **Top wins.** Going down from the top, the first source that is playing wins, and every source
  under it fades out to 0 (in 0.3 s unless you change it, see *Fade timing*).
- **Coming back.** When the winner goes quiet (after a short hold: 1.5 s for apps, 0.5 s for tabs),
  everything below fades back in (1 s unless you change it) to exactly the volume it had before.
- **New sources** are marked *New*: music apps and music sites go to the bottom, anything else to the top.
- **Bypass** (the shield on a unit, on hover): that source never fades, and never fades anything else.
- The **Auto** switch turns fading off without quitting.

## Fade timing

Pick how fast things go quiet and how gently they come back: click the little curve at the bottom
right of the widget (it shows the current times, like `0.3s · 1s`), or **···** then *Fade timing…*.

- **Fade out** (when something higher starts): instant to 3 s, 0.3 s to start with.
- **Fade in** (after it stops): instant to 5 s, 1 s to start with.
- **Presets**: *Snappy* (0.1 s out, 0.4 s in), *Smooth* (0.3 s, 1 s) and *Gentle* (0.8 s, 3 s).

The picture in the sheet follows your times. Changes apply right away and are kept in
`dist\data\settings.json` (`fadeOutMs`, `fadeInMs`, in milliseconds). Both fades follow a curve that
sounds even to the ear rather than a straight line.

Apps fade on their Windows volume. Browser tabs fade too when the connector below is installed: it
turns the page's own video and audio down, mutes the tab while it waits, and sets the page's volume
back, so nothing changes in the page for you. Sound a page makes some other way (some games) can't be
turned down gradually, so it is simply muted at the end of the fade out. Without the connector, the
whole browser is one source and fades like an app.

## Split browser tabs (recommended)

Without the connector, a browser is one source. With it, each tab that plays sound becomes its own
source, named after the site and what is playing (Instagram · Reel, YouTube · Short, and so on).

Opera GX: open `opera://extensions`, turn on **Developer mode**, click **Load unpacked** and pick
`dist\browser-extension`. Chrome, Edge and Brave work the same way (`chrome://extensions`,
`edge://extensions`, `brave://extensions`). The widget's *Split tabs* sheet has buttons for each step.

The connector only talks to the widget on this PC (127.0.0.1, ports 47731 to 47734). Tabs of the same
site share one slot. Firefox isn't supported yet.

The connector asks to *read and change data on all websites*. It uses that only to turn a page's video
and audio down and back up during a fade. Updating from 0.1: press the reload arrow on the connector's
card on the extensions page.

## Rebuild

```powershell
pwsh -File build.ps1          # everything: icons, tests, UI, the app
pwsh -File build.ps1 -SkipUi  # just the Windows app
```

The UI needs Node.js; the Windows app is compiled with the C# compiler that ships with Windows.
Output goes to `dist\`. To work on the UI in a browser with pretend sounds: `cd ui`, `npm run dev`.

If Sound Board is running while you build, the build renames its `SoundBoard.exe` to
`SoundBoard.old-<time>.exe` so it can keep running. Quit it from the tray and start `SoundBoard.exe`
again to use the new build; the next build deletes the old copy.

## Folders

| Folder | What it is |
| --- | --- |
| `host\` | The Windows app in C#: window, tray, audio engine (Windows audio sessions), connector server |
| `ui\` | The widget's screens: React, Tailwind and shadcn/ui, bundled into one `dist\ui\index.html` |
| `browser-extension\` | The per-tab connector (Manifest V3) |
| `tools\` | Icon generator and a listen-only probe that prints what the engine hears |
| `dist\` | The built app. Settings and a log are kept in `dist\data\` (or `%LOCALAPPDATA%\SoundBoard`) |

## Options

- `SOUNDBOARD_BACKDROP=acrylic|mica|blur|none` (environment variable), or `"backdrop"` in
  `dist\data\settings.json`. The default is Windows 11 acrylic, which stays see-through while other
  windows have focus.
- `SOUNDBOARD_DEVTOOLS=1` turns on the web inspector for the widget.
- `SoundBoard.exe --hidden` starts in the tray (that's what *Start with Windows* uses).

## Checked on this laptop (Windows 11, build 26300)

- 39 automated checks of the ranking and fade rules pass (`build.ps1` runs them), including fade
  lengths, turning a fade around halfway, and the allowed range of times.
- Two quiet test tones: the newer one landed on top and the older one went to volume 0, then back to
  its old volume once the top one stopped.
- The connector in a throwaway Brave profile: two tabs showed up as two sources, and the lower tab was
  turned down while the upper one played.
- Tab fades (0.2), with a 2 s fade out and a 3 s fade in, measured in the page: its volume went from
  0.8 to 0 in 2 s, the tab was muted and the page's volume set back to 0.8, then it came back up over
  3 s. A fade out turned around halfway went back up from where it was, without muting.
- The *Fade timing* sheet in the browser preview: the sliders, presets, the curve, the button at the
  bottom and the menu item.
- The window stays frosted and see-through while it isn't focused.

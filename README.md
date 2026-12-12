# Sound Board

A small see-through widget for Windows that lets the right sound win. Everything that makes sound
lines up in a rack. When something higher in the rack starts playing, everything below it fades to
silence, then fades back to where it was when it stops.

Example: Spotify plays all day at the bottom of the rack. An Instagram reel starts in your browser,
Spotify fades out. The reel ends, Spotify fades back in.

![Welcome](screenshots/1-welcome.png) ![A higher source fades the one below it](screenshots/2-faded.png) ![Two browser tabs as two sources](screenshots/3-tabs.png)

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
  under it is turned down to 0. Apps fade out in about 0.3 s; browser tabs are muted.
- **Coming back.** When the winner goes quiet (after a short hold: 1.5 s for apps, 0.5 s for tabs),
  everything below fades back in, over about 0.9 s, to exactly the volume it had before.
- **New sources** are marked *New*: music apps and music sites go to the bottom, anything else to the top.
- **Bypass** (the shield on a unit, on hover): that source never fades, and never fades anything else.
- The **Auto** switch turns fading off without quitting.

## Split browser tabs (recommended)

Without the connector, a browser is one source. With it, each tab that plays sound becomes its own
source, named after the site and what is playing (Instagram · Reel, YouTube · Short, and so on).

Opera GX: open `opera://extensions`, turn on **Developer mode**, click **Load unpacked** and pick
`dist\browser-extension`. Chrome, Edge and Brave work the same way (`chrome://extensions`,
`edge://extensions`, `brave://extensions`). The widget's *Split tabs* sheet has buttons for each step.

The connector only talks to the widget on this PC (127.0.0.1, ports 47731 to 47734). Tabs of the same
site share one slot. Firefox isn't supported yet.

## Rebuild

```powershell
pwsh -File build.ps1          # everything: icons, tests, UI, the app
pwsh -File build.ps1 -SkipUi  # just the Windows app
```

The UI needs Node.js; the Windows app is compiled with the C# compiler that ships with Windows.
Output goes to `dist\`. To work on the UI in a browser with pretend sounds: `cd ui`, `npm run dev`.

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

- 30 automated checks of the ranking rules pass (`build.ps1` runs them).
- Two quiet test tones: the newer one landed on top and the older one went to volume 0, then back to
  its old volume once the top one stopped.
- The connector in a throwaway Brave profile: two tabs showed up as two sources, and the lower tab was
  muted while the upper one played.
- The window stays frosted and see-through while it isn't focused.

# Sound Board

A small see-through widget for Windows that plays one sound at a time. Everything that makes sound
lines up in a rack. When something starts playing, whatever is below it in the rack fades out and
**pauses**, then plays again from where it stopped once the sound above it ends. What can't be paused
is muted instead.

Example: Spotify plays all day at the bottom of the rack. An Instagram reel starts in your browser,
Spotify fades out and pauses. The reel ends, Spotify plays again and fades back in.

![Welcome](screenshots/1-welcome.png) ![YouTube plays, Spotify waits paused](screenshots/2-paused.png) ![The widget folded up into its bar](screenshots/3-chip.png) ![Fade timing](screenshots/4-fade-timing.png)

## Run it

Double-click `dist\SoundBoard.exe`. Nothing to install: it uses .NET Framework 4.8 and the Edge
WebView2 Runtime, which Windows 11 already has.

1. **Welcome**: press *Start listening*.
2. **Listen**: play the things you use together. Each one lands in the rack as a deck of its own.
3. **Rack**: it arranges itself. Music goes to the bottom, everything else lands on top.
4. **Arrange**: drag the decks into the order you want, then press *Looks good*.

## The widget

- **Always on screen, in front of every app**, maximized and full-screen ones included. Click any other
  app and everything but the widget's title fades, then the widget folds up into that title: a small
  *Sound Board* bar, right where the title was. Rest the pointer on the bar and the widget opens from
  there; move away and it folds back up. Click inside it (or click the bar) and it stays open until you
  click somewhere else.
- **The title stays put.** Opening, the widget grows out of its bar without moving the title. Only
  when it wouldn't fit on the screen (the bar near an edge) does it move, and only as far as it must;
  folding up, it goes back to the bar's spot. Drag the bar, or the open widget by its title, to put it
  somewhere else.
- **Over full-screen games and videos** it stays as the bar, even when kept open, and opens again when
  you leave them. Put the bar somewhere you don't need, like a corner. Another window that stays on
  top (Task Manager, a picture-in-picture video) doesn't cover it for long; the Start menu, the
  taskbar, menus and screenshot tools are left alone.
- **Not in Alt+Tab.** Like the taskbar and the tray, it stays out of Alt+Tab and Task View: the bar
  and the tray icon open it.
- **Pin** (top right): keeps the widget open when you click another app.
- **–** (top right): folds it up into its bar now, kept open or not. Alt+F4 does the same. To take it
  off the screen altogether, quit Sound Board.
- **Power** (the round button next to the status): turns Sound Board off without quitting. Anything it
  paused plays again, and the widget looks faded until you turn it back on.
- **All sound** (the bar at the top of the rack): Windows' own master volume. The speaker button mutes.
- **Each deck's bar**: that app's own volume in Windows, or that tab's volume in your browser. A tab
  keeps its volume when its page reloads, and new tabs of the site start at the last one you set.
- **Player buttons** (⏮ ⏯ ⏭, on the deck's name line while you hover it): the app's or tab's own
  previous, play or pause, and next. Apps get them through Windows' media controls (the media keys'
  own), tabs through the connector: the site's own next and previous where it has them (YouTube,
  YouTube Music, Spotify and SoundCloud on the web, and any site that offers them to the media keys),
  and back to the start of the video otherwise. A button the player doesn't offer is greyed out, and a
  deck with no player at all has none.
- **↗** (on the deck, on hover): jumps to that app or tab.
- **Right-click a deck** (or the keyboard's menu key): *Spotlight*, *Bypass* and *Jump to it*.
- **⋮** (top right): *Fade timing…*, *Split browser tabs…*, *Replay the intro*, *Quit Sound Board*.

Click the tray icon to open the widget. Right-click it for *Open Sound Board*, *Power on*, *Start with
Windows* and *Quit*.
Quitting plays everything it paused again and puts every volume back.

## How the rack decides

- **The rack is the order.** Each app or tab that makes sound gets a deck in it. Going down from the
  top, the first deck that is playing keeps playing, and every deck under it fades out (0.3 s unless you change it, see *Fade timing*) and pauses.
- **Coming back.** When it goes quiet (after a short hold: 1.5 s for apps, 0.5 s for tabs), what was
  paused plays again and fades back in (1 s unless you change it) to the volume it had.
- **Pause when possible, mute when not.** Apps are paused through Windows' media controls, the same
  ones your keyboard's media keys use (Spotify, browsers, most music and video players). An app without
  them (a call in Discord, a game) is turned down to silence instead and back up afterwards. If an app
  ignores the pause, it is turned down too. Browser tabs are paused by the connector below; sound a page
  makes some other way (some games) is muted.
- **You stay in charge.** Something that was already paused when the sound above started is left alone,
  and if you press play on a paused deck yourself, Sound Board lets it play.
- **New decks** are marked *New*: music apps and music sites go to the bottom, anything else to the top.
- **Two tabs of one site** (two YouTube videos, say) get a deck each. A new tab goes right above its
  site's other tabs, wherever you put that site, so while it plays they pause, and they play again
  after. Drag a tab's deck and the site's next tabs go there too.
- **Play on a lower deck** (its ▶) while a deck above it plays: it goes to the top of the rack, the
  rest move down one, and it plays. With nothing playing above, it just plays where it is. Pausing from
  the widget is the same as pausing in the app: it stays paused until you play it again.
- **Bypass** (right-click a deck): that deck is never paused and never pauses anything else.
- **The spotlight.** Tap a deck (its icon, its name, anywhere but its buttons and its bar; Enter does
  the same) and only that deck is heard: every other deck fades out and pauses, bypassed ones too, and
  stays held while the spotlight is on, even if it is started by hand. The deck takes the colour of its
  own logo (YouTube's red, Spotify's green), the others step back into the shade, and the title and the
  bar show its logo. Tap a second deck and both play together, in a colour mixed from both, as two
  lights mix (red and green make amber). Tap a deck again to take it out; with the last one out, the
  rack decides as usual again. Turning Sound Board off, quitting, or closing the spotlit tab or app ends
  it too. Pressing ▶ on another deck while a spotlight is on adds that deck to it.

## Fade timing

Pick how fast things go quiet before they pause, and how gently they come back: click the little curve
at the bottom right of the widget (it shows the current times, like `0.3s · 1s`), or **⋮** then
*Fade timing…*.

- **Fade out** (before it pauses): instant to 3 s, 0.3 s to start with.
- **Fade in** (as it plays again): instant to 5 s, 1 s to start with.
- **Presets**: *Snappy* (0.1 s out, 0.4 s in), *Smooth* (0.3 s, 1 s) and *Gentle* (0.8 s, 3 s).

Changes apply right away and are kept in `dist\data\settings.json` (`fadeOutMs`, `fadeInMs`, in
milliseconds). Both fades follow a curve that sounds even to the ear rather than a straight line.

## Split browser tabs (recommended)

Without the connector, a browser is one deck, paused through Windows' media controls like an app.
With it, each tab that plays sound gets a deck of its own, named after the site and what is playing
(Instagram · Reel, YouTube · Short, and so on), and only that tab is paused. Two tabs of the same site
are two decks, each with its own volume.

**Set it up once per browser.** The widget's *Split tabs* sheet has buttons for each step.

- **Opera GX, Chrome, Edge, Brave, Vivaldi:** open the extensions page (`opera://extensions`,
  `chrome://extensions`, `edge://extensions`, `brave://extensions`), turn on **Developer mode**, click
  **Load unpacked** and pick `dist\browser-extension`.
- **Firefox (128 or newer):** open `about:debugging#/runtime/this-firefox`, click **Load Temporary
  Add-on** and pick `manifest.json` in `dist\browser-extension-firefox`. Firefox forgets add-ons loaded
  this way when it closes, so for now load it again after a restart (see *Making it public*).

Then a small Sound Board page asks to let the connector into pages. Press **Allow**, and the browser
asks once more in its own words (*Read and change all your data on all websites*): press **Allow**
there too. That is the only question.

![The connector's page](screenshots/5-allow-tabs.png) ![The browser's own question](screenshots/6-browser-prompt.png)

**Updates need nothing from you.** When Sound Board is updated, it tells the connector, which reloads
itself from the new files in a fraction of a second and keeps its permission. The widget shows
*Updating the connector…* for that moment. The browser only asks again if a later version needs a
permission the connector doesn't have yet. This works because the connector is loaded from Sound
Board's own folder, so leave Developer mode on and don't move the folder.

**Coming from 0.3 or older:** the old connector can't reload itself, so one last time press the reload
arrow on its card on the extensions page, or restart the browser. The widget says *Action needed:
reload …'s connector* until then.

**If you press Deny,** tabs still get their own decks, but they are muted instead of paused and a
tab's volume bar does nothing. The widget shows *Needed once: allow tabs in …*: press it to be asked
again.

The connector only talks to the widget on this PC (127.0.0.1, ports 47731 to 47734). It uses its
access only to fade, pause and play a page's own video and audio, and to set a tab's volume. A tab's
volume bar works on its video and audio; sound a page makes another way isn't covered.

**How it's split.** The connector is a thin remote control: it reports tabs and carries out single
steps (fade, pause, play, mute, set a volume). Every decision is made by the app, so most app updates
don't change the connector at all, and a connector that is a version behind keeps working as long as
the protocol between them stays the same.

## Design system

The widget's look lives in one place: the tokens at the top of `ui/src/index.css` (colours, type
sizes, corner radii, edges and shadows), which `ui/tailwind.config.js` hands to the components. Change
a token there and every screen follows. The rules it keeps:

- **One hue for every grey.** All neutrals share hue 225; amber (signal) and green (live) keep their
  own hue in every shade. Shadows on a coloured surface are tinted with its colour.
- **The spotlight's colour** is the one colour that isn't a token: a deck's own logo colour
  (`ui/src/lib/naming.ts`, or read from its icon), toned in OKLCH to the brightness of the rest so
  every brand sits right on the glass (`ui/src/lib/color.ts`). Two decks mix their hues as light does.
- **Few edges.** Text sits 16 px in, text that follows a light or a number 36 px in, and backgrounds
  and hover highlights reach 8 px past the text they belong to.
- **Words, not just colour, for urgency:** *Action needed:* when something stopped working, *Needed
  once:* for a one-time step. While one shows, the footer's fade timing button keeps only its mark (the
  ⋮ menu opens fade timing too).
- **Every line fits.** Windows' *Text size* setting (Settings > Accessibility) zooms the whole page:
  at 120% the 352 px window holds a 293 px page. So a line picks the longest wording that fits
  (*Paused for Instagram reel*, else *Paused for Instagram*; `ui/src/components/Fit.tsx`), and badges
  after a name step aside whole when the name needs the room. Only titles from a page, such as a
  video's name, may end in "…". The preview shows that size with `?textscale=120`.
- **Small text is never thin** (nothing under 12 px lighter than medium), **button text never wraps**,
  **nothing scrolls sideways**, and **every control shows its focus ring** from the keyboard.
- **Eased gradients**, never straight ramps; **slashed zeros** in paths and keys; opening quote marks
  and bullets **hang outside** the text edge; things that fade together **fade as one group**.
- **Every animation at the screen's own rate** (144 frames a second on a 144 Hz screen), never less.
  The page animates only what the graphics card can move without redrawing (opacity, position, size)
  wherever it can. The window steps once per refresh of its screen while it folds and opens: it waits
  for the screen's vertical blank on a thread of its own (`host/src/FrameClock.cs`), where a Windows
  timer ticked only 64 times a second. The first time a sheet, a menu or the spotlight shows, the
  graphics card has to prepare its blur, frosted glass and glow, which stalled for up to 0.3 s. Sound
  Board does that work unseen while it starts, behind a still *Starting…* line
  (`ui/src/components/Warmup.tsx`). Started with Windows, as the bar, the page is held at the widget's
  full size under the bar while it does, so all of it is drawn.

## Making it public: browser stores

Not done yet; notes for the release.

- Most people won't turn on Developer mode, so the public connector should come from the stores:
  the Chrome Web Store (Chrome, and Brave, Vivaldi and Opera can install from it too), Microsoft Edge
  Add-ons, and Firefox Add-ons (AMO). AMO also signs it, which makes Firefox keep it after a restart.
- A store copy updates itself through its store, usually within a day. The app never asks a store copy
  to reload itself; because the decisions live in the app, a store copy that lags behind still works.
- The Firefox manifest already has its add-on id and the data-collection declaration AMO asks for
  (`none`). Both copies are made by `build.ps1`.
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
| `host\` | The Windows app in C#: window, tray, audio engine (Windows audio sessions and media controls), connector server |
| `ui\` | The widget's screens: React, Tailwind and shadcn/ui, bundled into one `dist\ui\index.html` |
| `browser-extension\` | The per-tab connector (Manifest V3). The build also writes a Firefox copy, `dist\browser-extension-firefox` |
| `tools\` | Icon generator and a listen-only probe that prints what the engine hears |
| `dist\` | The built app. Settings and a log are kept in `dist\data\` (or `%LOCALAPPDATA%\SoundBoard`) |

## Options

- `SOUNDBOARD_BACKDROP=acrylic|mica|blur|none` (environment variable), or `"backdrop"` in
  `dist\data\settings.json`. The default is Windows 11 acrylic, which stays see-through while other
  windows have focus.
- `SOUNDBOARD_DEVTOOLS=1` turns on the web inspector for the widget.
- `SoundBoard.exe --hidden` starts as the bar, without taking the focus (that's what *Start with Windows* uses).
- For development: `SOUNDBOARD_SANDBOX=1` runs a watch-only copy next to the real one (it never pauses,
  turns down or changes a volume, and doesn't talk to the connector); `SOUNDBOARD_TRACE=1` logs what the
  shrink-and-open logic sees. With `SOUNDBOARD_TEST_PORT=<port>` as well, the sandbox copy talks to a
  test connector on that port only (never 47731 to 47734) and pauses and mutes test tabs for real, while
  still leaving apps alone.

## Checked on this laptop (Windows 11, build 26300)

- 138 automated checks of the ranking, pause, fade and tab rules, of the spotlight and of a deck played
  from the widget going to the top, of where a new tab's deck goes, and of where the widget opens from
  its bar, pass (`build.ps1` runs them).
- The 0.6 connector in a throwaway Firefox 162 against a sandbox copy on a test port, with test pages
  playing the 20 Hz hum (27 checks, all passed): a player page's deck offered play, next and previous,
  and the page's own next, previous, pause and play ran when pressed in the widget; paused from the
  widget it stayed paused; a plain page offered play and previous but no next; tapping the lower of two
  tabs put it in the spotlight, it played and the one above was held (also when started by hand), and
  tapping it again let the rack decide again; ▶ on the lower tab while the upper one played took it to
  the top; two tabs in the spotlight played together; a spotlit tab closing ended the spotlight; and
  when the app quit, nothing was left paused. The page drew every frame at the screen's 144 Hz while the
  spotlight went on and off (worst 7.4 ms).
- 0.6 in the real window (a watch-only copy, text size 120%, a 144 Hz screen): folding up and opening
  stepped once per refresh, 28 to 30 steps in about 0.19 s with no step longer than 7.1 ms (0.5 took 12
  steps up to 16 ms apart); it was left out of Alt+Tab and stayed in front, glass and all; the page drew
  every frame at 144 Hz while the spotlight went on and off, the player buttons came in on hover, and
  the deck's menu opened and closed (worst frame 7.1 to 7.5 ms). Started as the bar (as with Windows),
  the warm-up ran at the widget's full size under the bar, which looked as it always does, and was done
  in 2.1 to 2.4 s. On a brand-new install the very first spotlight dropped one frame (14 ms) while the
  graphics card prepared its programs for good; with those kept, as on every later start, the first
  spotlight held 144 Hz too (worst 7.2 ms).
- 0.6 look in the widget preview at text size 100% and 120% (the 0.5 screens, and the spotlight on one
  and two decks, a hovered deck's player buttons, the deck's menu, and the bar with the spotlight's
  logos): nothing scrolls sideways, no button text wraps, no small text is thin.
- 0.5 in the real window (a watch-only copy, text size 120%), in front of test windows of its own: the
  title stayed on the same pixel while the widget folded up into its bar and opened again (12 steps in
  about 0.18 s, the page's worst frame 14 ms); resting the pointer on the bar opened it without taking
  the focus, also when started with `--hidden`; with the bar in the bottom right corner it opened up and
  to the left only as far as it had to (from 1761,1032 to 1568,520) and folded back to the corner; the
  bar stayed visible and in front of a maximized window and of a full-screen one; kept open, it showed
  only the bar over the full-screen window and opened again, without the focus, when that closed; it
  came back over another always-on-top window within a second; Alt+F4 and *Minimize* folded it up and
  nothing quit; pulling the bottom edge stopped at its least height (420).
- The 0.5 connector in a throwaway Firefox 162 against a sandbox copy on a test port, with two and then
  three tabs of one site playing the 20 Hz hum (23 checks, all passed): each tab got a deck of its own;
  the newer tab went above the older one, which faded out and paused in 7 ms and played again when the
  newer one stopped; a tab set to 40 went to 0.4 while the site's other tab stayed at 1, kept 0.4
  through a reload, and a new tab of the site started at 0.4; a closed tab's deck went away; and when
  the app quit, nothing was left paused.
- The 0.4 connector in a throwaway Brave against a sandbox copy of the app on a test port, with pages
  playing a 20 Hz hum far below hearing (28 checks, all passed): on first install it opened its page,
  the browser's own prompt was answered with Allow, and the app heard that it may reach pages; then the
  app was updated and asked the 0.3.9 connector to reload itself, which came back as 0.4.0 within 0.3 s
  with its permission kept and no new question; a media tab faded out and paused under a higher tab
  while the page still saw its own volume; a Web Audio tab was muted instead; each came back as the tabs
  above stopped, the paused one fading back up; a tab someone pressed play on was left playing; and when
  the app quit, the connector played the paused tab again and left nothing muted.
- 0.4.1 look, in a throwaway browser against the widget preview, on 13 screens (welcome, guide,
  rack, menu, the connect and fade sheets, the chip, the footer's instructions), at text size 100% and
  120%: no button text wraps, no small text is thin, nothing scrolls sideways, every stop shows a focus
  ring, and nothing is cut off but a long video title at 120%; about a third fewer left edges on every
  screen (the rack from 28 to 18). The first time the connect sheet, the fade sheet and the menu open,
  the worst frame was 7 to 14 ms (no frame under 24 fps) in 4 of 4 fresh starts, where 0.4.0 stalled
  for up to 0.3 s.
- 0.4.1 in the real window (a watch-only copy, WebView2 158, text size 120%): it started behind
  *Starting…* in 1.8 s; the first openings of the connect sheet, the fade sheet and the menu ran at 141
  to 145 fps (worst frame 21 ms); shrinking to the chip took 158 ms in 10 steps and growing back on
  hover 189 ms in 12, never more than 33 ms between steps (over 30 fps); the page itself kept 144 fps.
- The 0.4.1 connector in a throwaway Firefox 162 against a sandbox copy of the app on a test port, with
  the same 20 Hz pages (29 checks, all passed): it connected and opened its page asking for site
  access, the app heard when access was given, the app asked it to reload itself and it came back as
  0.4.1 with its access kept, and the tab checks above all passed (pause under a higher tab, Web Audio
  muted instead, both back when the tabs above stop, a tab someone pressed play on left alone, all let
  go when the app quits). Firefox's own permission question can't be answered by a test, so it was
  granted through Firefox's add-on permissions instead. This test found that the Firefox copy of every
  earlier version never reached the app: Firefox's default rules for an add-on's own pages turn its
  local `ws://` link into `wss://`. The Firefox manifest now sets its own rules without that.
- Windows' media controls, against a throwaway Brave playing silence: pause and play both went through,
  the page's own play and pause handlers ran, and a play sent while quitting still arrived.
- The 0.3 connector in a throwaway Brave with silent pages, driven by a stand-in widget on a spare port:
  a web player faded out, paused through its own handlers, then played again fading in; a page with
  only Web Audio was muted and unmuted; a page with both was paused, then muted 2.6 s later because it
  still made sound, then unmuted and played again; a site at 50% halved its real volumes while the page
  still saw its own, and a new tab of that site started at 50%; when the widget went away, the connector
  played the paused tab again by itself.
- The real window (a watch-only copy): it shrank to its chip when another window took focus, opened on
  hover without taking focus, shrank again 0.45 s after the pointer left, and stayed open after a click
  inside it until another window was clicked.
- The browser preview: the master and source bars, the power button and its faded look, the vertical
  menu, the chip, and the welcome and guide wording.

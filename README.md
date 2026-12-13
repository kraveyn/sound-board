# Sound Board

One sound at a time, on Windows.

Fast, Lightweight and smooth audio source organizer.

Everything that makes sound lines up in a rack. When something starts playing, whatever is below it fades out and
pauses, then picks up where it left off once the sound above it stops.

<a href="https://github.com/kraveyn/sound-board/releases/latest/download/SoundBoard.exe"><picture><source media="(prefers-color-scheme: dark)" srcset=".github/download-dark.svg"><img alt="Download for Windows" src=".github/download-light.svg" width="244" height="48"></picture></a>

Run it once and it installs itself. If Windows warns you first, choose **More info**, then **Run anyway**.

To give each browser tab its own deck, click **Split browser tabs** in Sound Board.

## Build

```powershell
pwsh -File build.ps1
```

Needs Node.js. The app is written to `dist`.

## License

MIT

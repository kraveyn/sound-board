# Sound Board

One sound at a time, on Windows.

Everything that makes sound lines up in a rack. When something starts playing, whatever is below it
fades out and pauses, then picks up where it left off once the sound above it stops.

## Install

1. Download the latest zip from [Releases](https://github.com/kraveyn/sound-board/releases/latest) and unzip it.
2. Run `SoundBoard.exe`.

## Browser tabs

To give each tab its own deck, load the connector once:

- **Chrome, Edge, Opera, Brave, Vivaldi:** open the extensions page, turn on Developer mode, choose
  **Load unpacked** and pick the `browser-extension` folder.
- **Firefox:** open `about:debugging`, choose **Load Temporary Add-on** and pick
  `browser-extension-firefox/manifest.json`.

## Build

```powershell
pwsh -File build.ps1
```

Needs Node.js. The app is written to `dist`.

## License

MIT

## Downloads

- **Windows (64-bit), installer:** `RadioStationConsole-…-windows-x64-setup.exe` — run it and follow the steps. It installs for your
  Windows user only (no administrator rights needed) into `%LOCALAPPDATA%\Programs\Radio Station Console`, adds a Start menu shortcut
  (and a desktop shortcut if you tick it), and puts **Radio Station Console** in **Settings › Apps**, where Uninstall removes it.
  To update, run the new Setup over the old one. Close the player first: Setup will not replace a player that is running.
- **Windows (64-bit), no install:** `RadioStationConsole-…-windows-x64.zip` — unzip it anywhere and run `RadioPlayer.exe`.
- **Mac (Apple Silicon: M1 and newer):** `RadioStationConsole-…-mac-arm64.dmg` — open it and drag **Radio Station Console** onto **Applications**.

### Running Setup the first time on Windows

Setup is not signed with a code-signing certificate, so Windows may show **“Windows protected your PC”**. Press **More info**, then
**Run anyway**. (If the browser marks the download as unusual, choose **Keep**.)

### Opening the Mac app the first time

The Mac app is not signed with an Apple Developer ID, so macOS stops it the first time with a warning that it cannot check the developer.

1. Open **Radio Station Console** from Applications once (macOS shows the warning; press **Done** / **Cancel**).
2. Open **System Settings › Privacy & Security**, scroll down to the message about Radio Station Console and press **Open Anyway**, then confirm.

From then on it opens normally. (Alternatively, in Terminal: `xattr -dr com.apple.quarantine "/Applications/Radio Station Console.app"`.)

The first time you record, macOS asks to allow the microphone; allow it for the Recorder to work.

### Your data

- Windows: `%APPDATA%\RadioPlayer`
- Mac: `~/Library/Application Support/RadioPlayer`

Settings, the library, clocks and logs stay there when you update; a new version just replaces the program.

## Downloads

- **Windows (64-bit):** `RadioStationConsole-…-windows-x64.zip` — unzip it anywhere (for example `%LOCALAPPDATA%\Programs\Radio Station Console`) and run `RadioPlayer.exe`. Nothing else needs installing.
- **Mac (Apple Silicon: M1 and newer):** `RadioStationConsole-…-mac-arm64.dmg` — open it and drag **Radio Station Console** onto **Applications**.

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

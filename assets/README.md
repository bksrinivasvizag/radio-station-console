# The logo

A blue tile with a white microphone, sound waves and the star of light. It is drawn from shapes by `tools/LogoMaker`
at every size (fewer details at the smallest: 16-20 px the microphone alone, 24-30 px one wave on each side, from 32 px
the star and the second wave), so it stays sharp in the title bar, the taskbar and on the desktop.

- `app.ico`: the program icon, every size Windows asks for (16 to 256 px). A copy is `src/RadioPlayer/Assets/app.ico`
  (the project's `ApplicationIcon`).
- `logo-256.png`, `logo-512.png`, `logo-1024.png`: the logo as pictures. `logo-256.png` is also in `src/RadioPlayer/Assets`
  (Settings › About).
- The phone remote page uses `src/RadioPlayer.Core/Remote/Web/icon-64.png` (browser tab), `icon-180.png` (iPhone home
  screen) and `icon-192.png` (Android, and beside the title).
- `earlier/`: the picture logo used before (too detailed to be sharp at small sizes).

To change the logo: edit `tools/LogoMaker/Program.cs`, run `dotnet run --project tools/LogoMaker -- out`, and copy
`out/app.ico` and the PNGs over the files above (`logo-64/180/192.png` become the phone page's `icon-*.png`).

# Update-Install.ps1
# Builds Radio Station Console from this source folder and copies it over the copy installed on this PC
# (%LOCALAPPDATA%\Programs\Radio Station Console). If there is no installed copy yet, it makes one, with
# Start menu and desktop shortcuts and an Uninstall.ps1. Your data in %APPDATA%\RadioPlayer is never touched.
#
# Run:  powershell -NoProfile -ExecutionPolicy Bypass -File "D:\Projects\Radio Player\tools\Update-Install.ps1"

$ErrorActionPreference = 'Stop'
$root  = Split-Path -Parent $PSScriptRoot
$proj  = Join-Path $root 'src\RadioPlayer\RadioPlayer.csproj'
$dest  = Join-Path $env:LOCALAPPDATA 'Programs\Radio Station Console'
$stage = Join-Path $env:TEMP 'RadioStationConsole-publish'
$exe   = Join-Path $dest 'RadioPlayer.exe'

if (Get-Process -Name RadioPlayer -ErrorAction SilentlyContinue) {
    Write-Output 'Radio Station Console is running. Close it first (it may ask for the exit code), then run this again. Nothing was changed.'
    exit 1
}

$existing = Test-Path $exe
if ($existing) { Write-Output "Installed copy found: $dest" }
else { Write-Output "No installed copy found. A new one will be made at: $dest" }

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
Write-Output 'Building (Release, win-x64, self-contained). This takes a minute...'
& dotnet publish $proj -c Release -r win-x64 --self-contained true -o $stage -nologo -v q
if ($LASTEXITCODE -ne 0) { Write-Output 'The build failed. Nothing was changed.'; exit 2 }
if (-not (Test-Path (Join-Path $stage 'RadioPlayer.exe'))) { Write-Output 'The build made no RadioPlayer.exe. Nothing was changed.'; exit 2 }

New-Item -ItemType Directory -Path $dest -Force | Out-Null
Copy-Item -Path (Join-Path $stage '*') -Destination $dest -Recurse -Force
Remove-Item $stage -Recurse -Force

$un = Join-Path $dest 'Uninstall.ps1'
if (-not (Test-Path $un)) {
    $text = @'
# Removes Radio Station Console from this PC. Your settings, library and logs in %APPDATA%\RadioPlayer are kept.
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
if (Get-Process -Name RadioPlayer -ErrorAction SilentlyContinue) { Write-Output "Close Radio Station Console first."; exit 1 }
Remove-Item (Join-Path ([Environment]::GetFolderPath('Programs')) 'Radio Station Console.lnk') -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Radio Station Console.lnk') -ErrorAction SilentlyContinue
Set-Location $env:TEMP
Remove-Item $dir -Recurse -Force
Write-Output "Removed. Your data in $env:APPDATA\RadioPlayer was kept."
'@
    Set-Content -Path $un -Value $text -Encoding UTF8
    Write-Output "Made $un"
}

$shell = New-Object -ComObject WScript.Shell
foreach ($folder in @([Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('Desktop'))) {
    $path = Join-Path $folder 'Radio Station Console.lnk'
    if (Test-Path $path) {
        $old = $shell.CreateShortcut($path)
        if ($old.TargetPath -eq $exe) {
            # point the icon at the program again, so Windows shows the logo of this version
            $old.IconLocation = "$exe,0"
            $old.Save()
            Write-Output "Shortcut OK: $path"
            continue
        }
    }
    $link = $shell.CreateShortcut($path)
    $link.TargetPath = $exe
    $link.WorkingDirectory = $dest
    $link.Description = 'Radio Station Console'
    $link.IconLocation = "$exe,0"
    $link.Save()
    Write-Output "Shortcut made: $path"
}

# Explorer keeps the icons it has drawn: ask it to draw them again, so a new logo shows at once on the desktop and in Start
try { & "$env:SystemRoot\System32\ie4uinit.exe" -show } catch { }
$item = Get-Item $exe
$files = (Get-ChildItem $dest -Recurse -File | Measure-Object -Property Length -Sum)
Write-Output ('Done. RadioPlayer.exe built {0:yyyy-MM-dd HH:mm}; {1} files, {2:N0} MB in {3}' -f $item.LastWriteTime, $files.Count, ($files.Sum / 1MB), $dest)

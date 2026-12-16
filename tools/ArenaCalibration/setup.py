"""Assemble a stand-alone calibration server from a published build.

The live folder is only read, and only the files listed below are taken from it. Its saves
(db.json, epinelps.db*) are never copied or opened.
"""
import argparse, json, shutil, subprocess, sys
from pathlib import Path

FILES = ['appsettings.json', 'gamecommon.json', 'gameconfig.json', 'gameversion.json', 'log4net.config',
         'myCA.pem', 'myCA.pfx', 'site.pfx', 'sodium.dll', 'web.config']
FOLDERS = ['cache', 'wwwroot']

# cmd.exe reads batch files in the OEM code page, so messages stay ASCII.
START = r'''@echo off
setlocal
title NIKKE arena calibration server
cd /d "%~dp0"
set "LOCK=%~dp0..\..\..\.tools\collaboration\state\deployment.lock"
for %%P in (nikke.exe nikke_launcher.exe) do (
  tasklist /FI "IMAGENAME eq %%P" | "%SystemRoot%\System32\find.exe" /I "%%P" >nul && (
    echo Please exit the game and its launcher completely, then run this again.
    pause
    exit /b 1
  )
)
tasklist /FI "IMAGENAME eq EpinelPS.exe" | "%SystemRoot%\System32\find.exe" /I "EpinelPS.exe" >nul
if not errorlevel 1 (
  if exist "%LOCK%" (
    2>nul (>>"%LOCK%" call ) || (
      echo A server update is being installed. Run this again when it has finished.
      pause
      exit /b 1
    )
  )
  echo Closing the server that is running now...
  taskkill /F /IM EpinelPS.exe >nul
  if errorlevel 1 (
    echo It could not be closed. End EpinelPS.exe in Task Manager, then run this again.
    pause
    exit /b 1
  )
  ping -n 3 127.0.0.1 >nul
)
set "NIKKE_ARENA_CALIBRATION=%~dp0reports"
echo Calibration server. Separate save, the normal save is not used.
echo Login: calibration@nikke.local   Password: calib400
echo Keep this window open while playing. Wait 10 seconds, then start the game with OneClick.
echo When finished, close this window; OneClick then starts the normal server again.
EpinelPS.exe --headless
pause
'''

def main():
    p = argparse.ArgumentParser()
    p.add_argument('--live', type=Path, required=True)
    p.add_argument('--publish', type=Path, required=True)
    p.add_argument('--tool', type=Path, required=True, help='ArenaCalibration.exe')
    p.add_argument('--out', type=Path, required=True)
    p.add_argument('--round', type=int, choices=(1, 2, 3, 4), default=1, help='2 = full bursts and all weapon types, 3 = new squads with a written forecast, 4 = 33 rivals, needs --accounts')
    p.add_argument('--accounts', type=Path, help='earlier calibration server whose accounts are kept (rounds 3 and 4)')
    a = p.parse_args()
    live, out = a.live.resolve(), a.out.resolve()
    if out.exists():
        sys.exit(f'{out} already exists')
    if out == live or live in out.parents:
        sys.exit('Output must be outside the live server folder')
    shutil.copytree(a.publish, out, ignore=shutil.ignore_patterns('db.json*', 'epinelps.db*'))
    for name in FILES:
        if (live / name).is_file():
            shutil.copy2(live / name, out / name)
    for name in FOLDERS:
        shutil.copytree(live / name, out / name, dirs_exist_ok=True)
    # Several client versions may stay cached; use the pack this gameconfig points at.
    url = json.loads((out / 'gameconfig.json').read_text(encoding='utf-8-sig'))['StaticDataMpk']['Url']
    pack = out / 'cache' / url.split('://', 1)[-1].split('/', 1)[-1]
    if not pack.is_file():
        sys.exit(f'Missing static data pack {pack}')
    with (out / 'setup.log').open('w', encoding='utf-8') as log:
        subprocess.run([str(a.tool.resolve()), 'prepare' if a.round == 1 else f'prepare{a.round}', str(pack), str(out)] + ([str(a.accounts.resolve())] if a.accounts else []), check=True, stdout=log, stderr=subprocess.STDOUT)
    (out / 'start-calibration.cmd').write_text(START, encoding='ascii', newline='\r\n')
    for name in ('db.json', 'epinelps.db', 'EpinelPS.exe', 'site.pfx'):
        if not (out / name).is_file():
            sys.exit('Missing ' + name)
    print(out)

main()

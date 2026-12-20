@echo off
rem ====================================================================
rem BetterWorlds Studio launcher for Windows (double-click or run from CMD / PowerShell)
rem Usage: betterworlds.bat [--no-browser] [--port N] [--config PATH] [--list-targets] [--install SRC --target T [--world W]] [--migrate DIR [--output DIR]]
rem ====================================================================
setlocal
set "SCRIPT_DIR=%~dp0"
rem -u: the banner shows at once; -B: no __pycache__ beside the Studio
set "PYTHONUNBUFFERED=1"
set "PYTHONDONTWRITEBYTECODE=1"
set "PYCHECK=import sys; sys.exit(0 if sys.version_info >= (3, 8) else 1)"

rem The "py" launcher is preferred; a bare "python" may be the Microsoft Store stub, so it is only tried second. Each must really be Python 3.8+.
where py >nul 2>nul
if not errorlevel 1 (
  py -3 -c "%PYCHECK%" >nul 2>nul
  if not errorlevel 1 goto usepy
)
where python >nul 2>nul
if not errorlevel 1 (
  python -c "%PYCHECK%" >nul 2>nul
  if not errorlevel 1 goto usepython
)
where python3 >nul 2>nul
if not errorlevel 1 (
  python3 -c "%PYCHECK%" >nul 2>nul
  if not errorlevel 1 goto usepython3
)

echo [ERROR] Python 3 (3.8 or newer) is required to run the BetterWorlds Studio launcher, and none was found.
echo Install it from https://www.python.org/downloads/ (tick "Add python.exe to PATH") and run this again.
echo Without the launcher you can still open index.html in a browser: everything works except Send to Game / Load from Game.
pause
exit /b 1

:usepy
py -3 -B -u "%SCRIPT_DIR%betterworlds.py" %*
exit /b %ERRORLEVEL%

:usepython
python -B -u "%SCRIPT_DIR%betterworlds.py" %*
exit /b %ERRORLEVEL%

:usepython3
python3 -B -u "%SCRIPT_DIR%betterworlds.py" %*
exit /b %ERRORLEVEL%

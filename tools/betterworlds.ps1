# BetterWorlds Studio launcher for PowerShell. Usage: .\betterworlds.ps1 [--no-browser] [--port N] [--config PATH] [--list-targets] [--install SRC --target T [--world W]]
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ScriptPath = Join-Path $ScriptDir "betterworlds.py"
$Check = "import sys; sys.exit(0 if sys.version_info >= (3, 8) else 1)"

# The "py" launcher is preferred; a bare "python" may be the Microsoft Store stub, so it is only tried second. Each one must really be Python 3.8+.
$PythonCmd = $null
$PyArgs = @()
foreach ($name in @("py", "python", "python3")) {
    $cmd = Get-Command $name -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $cmd) { continue }
    $pre = @()
    if ($cmd.Name -like "py.exe" -or $cmd.Name -eq "py") { $pre = @("-3") }
    & $cmd.Source @pre -c $Check 2>$null | Out-Null
    if ($LASTEXITCODE -eq 0) { $PythonCmd = $cmd; $PyArgs = $pre; break }
}

if ($PythonCmd) {
    # -u: the banner shows at once; -B: no __pycache__ beside the Studio
    $env:PYTHONUNBUFFERED = "1"
    $env:PYTHONDONTWRITEBYTECODE = "1"
    & $PythonCmd.Source @PyArgs -B -u $ScriptPath @args
    exit $LASTEXITCODE
} else {
    Write-Host "[ERROR] Python 3 (3.8 or newer) is required to run the BetterWorlds Studio launcher, and none was found." -ForegroundColor Red
    Write-Host "Install it from https://www.python.org/downloads/ (tick ""Add python.exe to PATH"") and run this again."
    Write-Host "Without the launcher you can still open index.html in a browser: everything works except Send to Game / Load from Game."
    exit 1
}

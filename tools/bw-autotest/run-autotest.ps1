# BetterWorlds Client Autotest Runner (Autotester Standard v2.3: 1920x1080 windowed, linked game copy, isolated saves, registry + userdata integrity checks).
# Run through heavy.ps1:
#   powershell -ExecutionPolicy Bypass -File %USERPROFILE%\valheim-testbed\heavy.ps1 6G bw-client-autotest powershell -NoProfile -ExecutionPolicy Bypass -File tools\bw-autotest\run-autotest.ps1 -Templates "..."
param(
    [Parameter(Mandatory = $true)][string]$Templates,
    [int]$Timeout = 900,
    [switch]$Keep,
    [switch]$Dry
)
$ErrorActionPreference = "Stop"

$Here = $PSScriptRoot
$Mod = (Resolve-Path "$Here\..\..").Path
$LT = (Resolve-Path "$Mod\..\libs-Tools").Path
$BepZip = "$LT\denikson-BepInExPack_Valheim-5.4.2360.zip"
$SteamClient = "C:\Program Files (x86)\Steam\steamapps\common\Valheim"
$Base = "$env:USERPROFILE\valheim-testbed\autotest-betterworlds"
$ClientGame = "$Base\client-game"
$Pack = "$Base\pack"
$DriverDll = "$Here\bin\BWAutoTest.dll"
$PatcherDll = "$Mod\patcher\bin\Release\net4.8\BetterWorlds.Compat.dll"
$DirectorDll = "$Mod\modules\BetterWorlds.Director\bin\Release\net4.8\BetterWorlds.Director.dll"
$EwdDll = "$LT\1.0\thirdparty\expand-world-2026-12-07\ExpandWorldData-1.86.0.dll"
$YamlDll = "$LT\1.0\thirdparty\expand-world-2026-12-07\YamlDotNet-16-from-BloodFury-Admin.dll"
$JsonDll = "$LT\Newtonsoft.Json.dll"
$Ts = Get-Date -Format yyyyMMdd-HHmmss
$Run = "$Base\runs\$Ts"
$Results = "$Run\results-rig.txt"

function Log($text) { $line = "[rig $(Get-Date -Format HH:mm:ss)] $text"; Write-Output $line; Add-Content "$Run\rig.log" $line -Encoding utf8 }
function Check($id, $what, [bool]$ok, $why = "") {
    $line = if ($ok) { "PASS`trig`t$id $what`t" } else { "FAIL`trig`t$id $what`t$why" }
    Write-Output ($line -replace "`t", "  "); Add-Content $Results $line -Encoding utf8
}

# ---- preflight ----
foreach ($f in @($BepZip, "$SteamClient\valheim.exe", $DriverDll, $PatcherDll, $DirectorDll, $EwdDll, $YamlDll, $JsonDll)) {
    if (-not (Test-Path $f)) { Write-Output "missing $f"; exit 2 }
}
if (-not (Test-Path $Templates -PathType Container)) { Write-Output "missing templates folder $Templates"; exit 2 }
if (-not (Get-Process steam -ErrorAction SilentlyContinue)) { Write-Output "REFUSING: Steam is not running"; exit 3 }
$foreign = @(Get-Process valheim, valheim_server -ErrorAction SilentlyContinue)
if ($foreign.Count -gt 0) { Write-Output "REFUSING: Valheim is already running (pid $($foreign.Id -join ', '))"; exit 3 }
$freeMb = [int]((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1024)
if ($freeMb -lt 6000) { Write-Output "REFUSING: only $freeMb MB free RAM"; exit 3 }

$dirHash = (Get-FileHash $DirectorDll).Hash.Substring(0, 12)
$patHash = (Get-FileHash $PatcherDll).Hash.Substring(0, 12)
Write-Output "BetterWorlds 0.12.0 (Director $dirHash, Compat $patHash), driver $((Get-FileHash $DriverDll).Hash.Substring(0, 12)), templates $Templates, 1920x1080, $freeMb MB free"
if ($Dry) { exit 0 }

New-Item -ItemType Directory -Force $Run, "$Run\saves", "$Run\img" | Out-Null
New-Item -ItemType File -Force $Results | Out-Null
Log "run $Ts"

# ---- linked client copy (Autotester Standard v2.3) ----
. (Join-Path $LT "rig\Sync-LinkedGame.ps1")
$sync = Sync-LinkedGame -Steam $SteamClient -Game $ClientGame
if (-not $sync.Ok) { Log "Sync-LinkedGame failed ($($sync.Error))"; exit 2 }
if (-not (Test-Path "$Pack\BepInExPack_Valheim")) { Expand-Archive $BepZip $Pack -Force }
$bp = "$Pack\BepInExPack_Valheim"
Copy-Item "$bp\winhttp.dll", "$bp\doorstop_config.ini" $ClientGame -Force
if (Test-Path "$ClientGame\BepInEx") { Remove-Item "$ClientGame\BepInEx" -Recurse -Force }
New-Item -ItemType Directory -Force "$ClientGame\BepInEx\config\BetterWorlds", "$ClientGame\BepInEx\plugins\RavenIronStudios-BetterWorlds", "$ClientGame\BepInEx\patchers\RavenIronStudios-BetterWorlds", "$ClientGame\BepInEx\plugins\JereKuusela-Expand_World_Data", "$ClientGame\BepInEx\plugins\ValheimModding-YamlDotNet", "$ClientGame\BepInEx\plugins\ValheimModding-JsonDotNET", "$ClientGame\BepInEx\plugins\BWAutoTest" | Out-Null
Copy-Item "$bp\BepInEx\core" "$ClientGame\BepInEx\" -Recurse -Force
Copy-Item "$bp\BepInEx\config\BepInEx.cfg" "$ClientGame\BepInEx\config\" -Force

Get-ChildItem "$Mod\modules\*\bin\Release\net4.8\BetterWorlds.*.dll" | Where-Object { $_.BaseName -eq $_.Directory.Parent.Parent.Parent.Name } | Copy-Item -Destination "$ClientGame\BepInEx\plugins\RavenIronStudios-BetterWorlds\" -Force
Copy-Item $PatcherDll "$ClientGame\BepInEx\patchers\RavenIronStudios-BetterWorlds\" -Force
Copy-Item $EwdDll "$ClientGame\BepInEx\plugins\JereKuusela-Expand_World_Data\ExpandWorldData.dll" -Force
Copy-Item $YamlDll "$ClientGame\BepInEx\plugins\ValheimModding-YamlDotNet\YamlDotNet.dll" -Force
Copy-Item $JsonDll "$ClientGame\BepInEx\plugins\ValheimModding-JsonDotNET\Newtonsoft.Json.dll" -Force
Copy-Item $DriverDll "$ClientGame\BepInEx\plugins\BWAutoTest\" -Force

robocopy $Templates "$ClientGame\BepInEx\config\BetterWorlds" /E /R:2 /W:2 /NFL /NDL /NJH /NJS /NP | Out-Null
@"
[Poles]
Fix Poles On Stretched Worlds = true
Pole Shader Swap (experimental) = true
Pole Shader Regions = true
"@ | Set-Content "$ClientGame\BepInEx\config\com.wubarrk.betterworlds.cfg" -Encoding UTF8
Get-ChildItem "$ClientGame\BepInEx\plugins", "$ClientGame\BepInEx\patchers" -Recurse -Filter *.dll | Get-FileHash | ForEach-Object { "$($_.Hash)  $($_.Path)" } | Set-Content "$Run\dll.sha256"

# ---- safety baseline: real game data + registry ----
$RealData = @("$env:USERPROFILE\AppData\LocalLow\IronGate") + @(Get-ChildItem "C:\Program Files (x86)\Steam\userdata" -Directory -ErrorAction SilentlyContinue | ForEach-Object { "$($_.FullName)\892970" } | Where-Object { Test-Path $_ })
function Hash-Real { $rows = foreach ($d in $RealData) { if (Test-Path $d) { Get-ChildItem $d -Recurse -File -Force -ErrorAction SilentlyContinue | ForEach-Object { "$((Get-FileHash $_.FullName -ErrorAction SilentlyContinue).Hash)  $($_.FullName)" } } }; @($rows | Sort-Object) }
$realBefore = Hash-Real
$realBefore | Set-Content "$Run\real-data-before.txt"
$RegKey = "HKCU\Software\IronGate"
$hadReg = $false
cmd /c "reg query `"$RegKey`" >nul 2>&1"
if ($LASTEXITCODE -eq 0) { cmd /c "reg export `"$RegKey`" `"$Run\registry-before.reg`" /y >nul 2>&1"; $hadReg = $true }
Log "safety baseline: $($realBefore.Count) real game-data file(s) hashed; registry $(if ($hadReg) { 'exported' } else { 'absent' })"

# ---- run 1920x1080 windowed client ----
$envNames = "SteamAppId", "BWA_OUT", "BWA_TIMEOUT", "BWA_SAVEDIR"
$client = $null; $finished = $false
try {
    $env:SteamAppId = "892970"
    $env:BWA_OUT = $Run
    $env:BWA_TIMEOUT = "$Timeout"
    $env:BWA_SAVEDIR = "$Run\saves"
    $cliArgs = @("--doorstop-enabled", "true", "--doorstop-target-assembly", "`"$ClientGame\BepInEx\core\BepInEx.Preloader.dll`"",
        "-screen-fullscreen", "0", "-screen-width", "1920", "-screen-height", "1080", "-logFile", "`"$Run\Player.log`"")
    $client = Start-Process "$ClientGame\valheim.exe" -ArgumentList $cliArgs -WorkingDirectory $ClientGame -PassThru
    Log "started client (pid $($client.Id)) at 1920x1080; waiting for done.txt"
    $t0 = Get-Date; $doneAt = $null
    while (-not $client.HasExited -and ((Get-Date) - $t0).TotalSeconds -lt ($Timeout + 120)) {
        if (-not $doneAt -and (Test-Path "$Run\done.txt")) { $doneAt = Get-Date; $finished = $true; Log "results written after $([int]((Get-Date) - $t0).TotalSeconds) s" }
        if ($doneAt -and ((Get-Date) - $doneAt).TotalSeconds -gt 90) { break }
        Start-Sleep -Seconds 2
    }
    if (-not $finished -and (Test-Path "$Run\done.txt")) { $finished = $true }
    if (-not $client.HasExited) {
        $client.CloseMainWindow() | Out-Null
        if (-not $client.WaitForExit(15000)) { $client.Kill(); $client.WaitForExit(10000) | Out-Null }
    }
}
finally {
    $ErrorActionPreference = "Continue"
    if ($client -and -not $client.HasExited) { $client.Kill() }
    foreach ($v in $envNames) { Remove-Item "Env:\$v" -ErrorAction SilentlyContinue }
    Copy-Item "$ClientGame\BepInEx\LogOutput.log" "$Run\LogOutput.log" -ErrorAction SilentlyContinue
    if ($hadReg) {
        cmd /c "reg export `"$RegKey`" `"$Run\registry-after-run.reg`" /y >nul 2>&1"
        cmd /c "reg delete `"$RegKey`" /f >nul 2>&1"
        cmd /c "reg import `"$Run\registry-before.reg`" >nul 2>&1"
        cmd /c "reg export `"$RegKey`" `"$Run\registry-restored.reg`" /y >nul 2>&1"
        $same = -not (Compare-Object (Get-Content "$Run\registry-before.reg") (Get-Content "$Run\registry-restored.reg"))
        Check "R92-registry" "registry ($RegKey) restored byte-identical" $same "differs"
    }
    $realAfter = Hash-Real
    $realAfter | Set-Content "$Run\real-data-after.txt"
    $diff = @(Compare-Object $realBefore $realAfter | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" })
    Check "R90-real-data" "real game data ($($realBefore.Count) files) byte-identical before and after" ($diff.Count -eq 0) (($diff | Select-Object -First 5) -join " | ")
}

if (-not $Keep) { Remove-Item "$Run\saves" -Recurse -Force -ErrorAction SilentlyContinue }
$rows = @()
if (Test-Path "$Run\results.tsv") { $rows += @(Get-Content "$Run\results.tsv" -Encoding utf8 | Select-Object -Skip 1) }
$rows += @(Get-Content $Results -Encoding utf8)
$p = @($rows | Where-Object { $_ -match "^PASS`t" }).Count
$f = @($rows | Where-Object { $_ -match "^FAIL`t" }).Count
$w = @($rows | Where-Object { $_ -match "^WARN`t" }).Count
$s = @($rows | Where-Object { $_ -match "^SKIP`t" }).Count
$verdict = if ($f -gt 0) { "FAIL" } elseif (-not $finished -or $p + $f -eq 0 -or $s -gt 0) { "NOT ASSESSED" } else { "PASS" }
Write-Output ""
if (Test-Path "$Run\results.txt") { Get-Content "$Run\results.txt" -Encoding utf8 }
Get-Content $Results -Encoding utf8 | ForEach-Object { $_ -replace "`t", "  " }
Write-Output ""
Write-Output "==== VERDICT: $verdict  ($p pass, $f fail, $w warn, $s skipped of $($p + $f + $s) checks)"
Write-Output "RUN_DIR: $Run"
Write-Output "DIRECTOR_HASH: $dirHash"
Write-Output "PATCHER_HASH: $patHash"
exit $(if ($f -gt 0) { 1 } elseif ($verdict -ne "PASS") { 4 } else { 0 })

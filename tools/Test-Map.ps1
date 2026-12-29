param(
    [Parameter(Mandatory=$true)][string]$CsRoot,
    [string]$LogName='server',
    [int]$Seconds=35,
    [string]$Source='dist'
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$game = Join-Path $CsRoot 'game\csgo'
$exe = Join-Path $CsRoot 'game\bin\win64\cs2.exe'
$map = Join-Path $game 'maps\blahhh.vpk'
$inputFile = Join-Path $root "$Source\blahhh.vpk"
$skyFile = Join-Path $root "$Source\blahhh_skybox.vpk"
$sky = Join-Path $game 'maps\blahhh_skybox.vpk'
$log = Join-Path $game 'console.log'
$backup = Join-Path $root '.build\console-before.log'
$report = Join-Path $root ".build\$LogName.log"
if (Get-Process -Name cs2 -ErrorAction SilentlyContinue) { throw 'CS2 already running' }
if (Test-Path -LiteralPath $backup) { throw "Unrestored log at $backup" }
$skyExpected = (Get-FileHash -LiteralPath $skyFile).Hash
$skyStaged = $false
$expected = (Get-FileHash -LiteralPath $inputFile).Hash
$staged = $false
$started = $false
$proc = $null
try {
    if (!(Test-Path -LiteralPath $map)) {
        [IO.File]::Copy($inputFile, $map, $false)
        $staged = $true
    } elseif ((Get-FileHash -LiteralPath $map).Hash -ne $expected) {
        throw "Different map already installed at $map"
    }
    if (!(Test-Path -LiteralPath $sky)) {
        [IO.File]::Copy($skyFile, $sky, $false)
        $skyStaged = $true
    } elseif ((Get-FileHash -LiteralPath $sky).Hash -ne $skyExpected) {
        throw "Different sky already installed at $sky"
    }
    if (Test-Path -LiteralPath $log) { Move-Item -LiteralPath $log -Destination $backup }
    $started = $true
    $params = @('-dedicated','-insecure','-console','-condebug','-noassert','-ip','127.0.0.1',
                '-port','27391','-strictportbind','-maxplayers','20','+sv_lan','1',
                '+sv_hibernate_when_empty','0','+game_type','0','+game_mode','0',
                '+bot_join_after_player','0','+bot_quota_mode','fill','+bot_quota','10','+map','blahhh')
    $proc = Start-Process -FilePath $exe -ArgumentList $params -WorkingDirectory $CsRoot -WindowStyle Hidden -PassThru
    if ($proc.WaitForExit($Seconds*1000)) {throw "CS2 exited early with code $($proc.ExitCode)"}
} finally {
    if ($proc -and !$proc.HasExited) { $proc.Kill(); $proc.WaitForExit() }
    if ($staged -and (Test-Path -LiteralPath $map) -and (Get-FileHash -LiteralPath $map).Hash -eq $expected) {
        Remove-Item -LiteralPath $map
    }
    if ($skyStaged -and (Test-Path -LiteralPath $sky) -and (Get-FileHash -LiteralPath $sky).Hash -eq $skyExpected) {
        Remove-Item -LiteralPath $sky
    }
    if ($started -and (Test-Path -LiteralPath $log)) {
        Move-Item -LiteralPath $log -Destination $report -Force
    }
    if (Test-Path -LiteralPath $backup) { Move-Item -LiteralPath $backup -Destination $log }
}
$lines = Get-Content -LiteralPath $report
$bots = @($lines | Select-String '"([^"]+)<\d+><BOT><[^>]+>" OnPreResetRound' |
    ForEach-Object {$_.Matches[0].Groups[1].Value} | Sort-Object -Unique)
if (!($lines -match 'player server started') -or $bots.Count -lt 10 -or
    ($lines -match 'Failed to mount world vpk|Failed loading resource|Unable to load map|Host_Error')) {
    throw "Map test failed. See $report"
}
Write-Output "Loaded both maps, $($bots.Count) bots joined, log at $report"


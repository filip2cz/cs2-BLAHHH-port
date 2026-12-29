# Windows PowerShell. All inputs are read from the user's Steam library.
param(
    [string]$SteamApps = 'C:\Program Files (x86)\Steam\steamapps',
    [string]$LegacyGame,
    [string]$Mesa,
    [switch]$TestServer
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$work = Join-Path $root '.build'
$cs = Join-Path $SteamApps 'common\Counter-Strike Global Offensive'
$game = Join-Path $cs 'game\csgo'
$rc = Join-Path $cs 'game\bin\win64\resourcecompiler.exe'
$library = Join-Path $SteamApps 'workshop\content\730'
if (!$LegacyGame) { $LegacyGame = Join-Path $SteamApps 'common\csgo legacy\csgo' }
$env:MAP_LEGACY = $LegacyGame
$env:MAP_ORIG = Join-Path $library '180088707\67872681839735432_legacy.bin'
$env:MAP_REMAKE = Join-Path $library '3575351647\3575351647_dir.vpk'
$env:VPROJECT = $game
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:PYTHONUTF8 = '1'
$env:UV_CACHE_DIR = Join-Path $work 'uv-cache'
$env:UV_PYTHON_INSTALL_DIR = Join-Path $work 'pyruntime'
$env:PYTHONPATH = Join-Path $work 'porter'
$py = Join-Path $work 'venv\Scripts\python.exe'
$uv = Join-Path $work 'uv\uv.exe'
$cli = Join-Path $PSScriptRoot 'Map\bin\Debug\net11.0\Map.dll'

function Assert-MapFileHash([string]$File, [string]$Expected) {
    if ((Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash -ne $Expected) {
        throw "Unexpected version of $File. Check the texture assignments before processing a new version."
    }
}

function Invoke-MapCommand([string]$File, [string[]]$Arguments, [string]$Log) {
    if ($Log) {
        & $File @Arguments *> $Log
    } else {
        & $File @Arguments
    }
    if ($LASTEXITCODE -ne 0) { throw "$File failed ($LASTEXITCODE) $Log" }
}

if (!(Test-Path -LiteralPath $rc) -or !(Test-Path -LiteralPath "$LegacyGame\pak01_dir.vpk")) {
    throw 'Install CS2 Workshop Tools and the CS:GO legacy game data first.'
}
Assert-MapFileHash $env:MAP_ORIG '762138A786D28293E7357BE1827D790E63BE6B71F4BF6E2C88CA92B7A54635D9'
Assert-MapFileHash $env:MAP_REMAKE '9424EB73FFDF1562A318A1B02CC0EE7153DDA6581D4F0872647EF858AD8A9BB6'
Assert-MapFileHash "$library\3575351647\3575351647_000.vpk" 'EA31619058EA371C458385651BB520A6F8419A74018401FE0C9B549BF0020AC0'
Assert-MapFileHash "$library\3575351647\3575351647_001.vpk" 'E528280E6ED6F58E6EB11FE67B88D69D6315B4E49B28CD7BEBE32376997983C2'

$created = @()
$addon = 'blahhh_go_build_' + [Guid]::NewGuid().ToString('N').Substring(0,10)
$env:TEXTURE_CONTENT = Join-Path $cs "content\csgo_addons\$addon"
$env:TEXTURE_OUTPUT = Join-Path $cs "game\csgo_addons\$addon"
$previousPath = $env:PATH
$oldIcd = $env:VK_ICD_FILENAMES
$oldDriver = $env:VK_DRIVER_FILES
Push-Location -LiteralPath $root
try {
    [IO.Directory]::CreateDirectory($work) | Out-Null
    if (!(Test-Path -LiteralPath $uv)) {
        $zip = Join-Path $work 'uv.zip'
        Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/astral-sh/uv/releases/download/0.14.0/uv-x86_64-pc-windows-msvc.zip' -OutFile $zip
        Assert-MapFileHash $zip '4599e5fcab7f4eb1c1524c2ead0a95f825971b5d32015cdc22477193b4b7e27f'
        Expand-Archive -LiteralPath $zip -DestinationPath "$work\uv"
    }
    if (!(Test-Path -LiteralPath $py)) {
        Invoke-MapCommand $uv @('venv','--python','3.14',"$work\venv")
    }
    Invoke-MapCommand $uv @('pip','install','--python',$py,'pillow==13.0.0','numpy==2.6.0','scipy==1.18.1','openexr==3.5.5')
    if (!(Test-Path -LiteralPath $env:PYTHONPATH)) {
        Invoke-MapCommand 'git' @('clone','--branch','v2.85.0','--depth','1','https://github.com/bcanusar/CS2-Porter.git',$env:PYTHONPATH)
    }
    if ((git -C $env:PYTHONPATH rev-parse HEAD) -ne 'bd6f534c149e24e06e4d4a39a4778738852b17fc') {
        throw 'Unexpected CS2-Porter version'
    }
    Invoke-MapCommand 'dotnet' @('build','tools/Map','-v:q')
    Invoke-MapCommand 'dotnet' @($cli,'extract')
    foreach ($path in @($env:TEXTURE_CONTENT,$env:TEXTURE_OUTPUT)) {
        $dir = New-Item -ItemType Directory -Path $path
        $created += $dir.FullName
    }
    [IO.File]::WriteAllText("$env:TEXTURE_OUTPUT\addoninfo.txt", '<!-- kv3 encoding:text:version{e21c7f3c-8a33-41c5-9977-a76d3a32aa0d} format:generic:version{7412167c-06e9-4698-aff2-e63eb59037e7} -->' + [Environment]::NewLine + '{}')
    Invoke-MapCommand $py @('tools/textures.py') "$work\convert.log"
    if ($Mesa) {
        $env:PATH = "$Mesa;$env:PATH"
        $env:VK_ICD_FILENAMES = (Resolve-Path -LiteralPath "$Mesa\lvp_icd.x86_64.json").ProviderPath
        $env:VK_DRIVER_FILES = $env:VK_ICD_FILENAMES
    }
    $options = @('-vulkan','-threads','3','-fshallow','-game',$game,'-nop4','-noassert')
    Invoke-MapCommand $rc ($options + @('-filelist',"$work\materials.txt")) "$work\compile.log"
    Invoke-MapCommand $rc ($options + @('-i',"$env:TEXTURE_CONTENT\models\blahhh_go\refs.vmdl")) "$work\refs.log"
    foreach ($name in @("compile","refs")) {
        $status = Select-String -Path "$work\$name.log" -Pattern 'OK: \d+ compiled, 0 failed'
        if (!$status) { throw "Resource Compiler failed, see .build\$name.log" }
        Write-Output $status.Line
    }
    Invoke-MapCommand $py @('tools/match.py')
    Invoke-MapCommand $py @('tools/assign.py')
    Invoke-MapCommand 'dotnet' @($cli,'pack')
    Invoke-MapCommand 'dotnet' @($cli,'check')
    Copy-Item -LiteralPath "$work\audit.tsv" -Destination 'dist\materials.tsv' -Force
    Invoke-MapCommand $py @('tools/package_map.py')
    if ($TestServer) { & "$PSScriptRoot\Test-Map.ps1" -CsRoot $cs -Seconds 45 }
} finally {
    $env:PATH = $previousPath
    $env:VK_ICD_FILENAMES = $oldIcd
    $env:VK_DRIVER_FILES = $oldDriver
    foreach ($path in $created) {
        $target = Get-Item -LiteralPath $path -Force
        if ($target.Name -ne $addon -or $target.FullName -notin @("$cs\game\csgo_addons\$addon","$cs\content\csgo_addons\$addon") -or
            ($target.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-ChildItem -LiteralPath $path -Recurse -Force -Attributes ReparsePoint)) {
            throw "Unexpected temporary directory: $path"
        }
        Remove-Item -LiteralPath $target.FullName -Recurse -Force
    }
    Pop-Location
}


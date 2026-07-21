$ErrorActionPreference = 'Stop'

$appName = '每日任务助手'
$installDir = Join-Path $env:LOCALAPPDATA 'DailyTaskStudio'
$targetExe = Join-Path $installDir 'DailyTaskStudio.exe'
$sourceExe = Join-Path $PSScriptRoot 'DailyTaskStudio.exe'

New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Copy-Item -LiteralPath $sourceExe -Destination $targetExe -Force

$shell = New-Object -ComObject WScript.Shell
$desktop = [Environment]::GetFolderPath('DesktopDirectory')
$programs = [Environment]::GetFolderPath('Programs')
$startMenuDir = Join-Path $programs $appName
New-Item -ItemType Directory -Force -Path $startMenuDir | Out-Null

function New-AppShortcut {
    param(
        [string]$ShortcutPath,
        [string]$TargetPath,
        [string]$Arguments = ''
    )

    $shortcut = $shell.CreateShortcut($ShortcutPath)
    $shortcut.TargetPath = $TargetPath
    $shortcut.Arguments = $Arguments
    $shortcut.WorkingDirectory = $installDir
    $shortcut.Description = '记录每日任务、历史备注与番茄钟'
    $shortcut.Save()
}

New-AppShortcut `
    -ShortcutPath (Join-Path $desktop "$appName.lnk") `
    -TargetPath $targetExe

New-AppShortcut `
    -ShortcutPath (Join-Path $startMenuDir "$appName.lnk") `
    -TargetPath $targetExe

$uninstallScript = Join-Path $installDir 'UninstallDailyTaskStudio.ps1'
@"
`$ErrorActionPreference = 'SilentlyContinue'
`$appName = '每日任务助手'
`$installDir = Join-Path `$env:LOCALAPPDATA 'DailyTaskStudio'
Remove-Item -LiteralPath (Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) "`$appName.lnk") -Force
Remove-Item -LiteralPath (Join-Path ([Environment]::GetFolderPath('Programs')) "`$appName") -Recurse -Force
Remove-Item -LiteralPath `$installDir -Recurse -Force
"@ | Set-Content -LiteralPath $uninstallScript -Encoding UTF8

New-AppShortcut `
    -ShortcutPath (Join-Path $startMenuDir "卸载 $appName.lnk") `
    -TargetPath 'powershell.exe' `
    -Arguments "-NoProfile -ExecutionPolicy Bypass -File `"$uninstallScript`""

Start-Process -FilePath $targetExe

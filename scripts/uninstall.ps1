# YGZip 卸载：删除所有由 install.ps1 写入的 HKCU 右键项（不碰 HKLM）
# 用法：pwsh -NoProfile -File Q:\YGZip\scripts\uninstall.ps1 [-PurgeSettings] [-RestartExplorer]
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$PurgeSettings,
    [switch]$RestartExplorer
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$shellExe = Join-Path $root 'dist\shell\ygzsh.exe'
if (-not (Test-Path $shellExe)) {
    $built = Get-ChildItem (Join-Path $root 'dist\shell') -Filter *.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($built) { $shellExe = $built.FullName }
}
if (-not (Test-Path $shellExe)) { throw '找不到 ygzsh.exe，无法卸载。' }

$args = @('uninstall')
if ($WhatIfPreference) { $args += '--dry-run' }

if ($PSCmdlet.ShouldProcess('HKCU 右键菜单', '删除全部 YGZip 动词')) {
    & $shellExe @args
    if ($LASTEXITCODE -ne 0) { throw "ygzsh uninstall 失败，退出码 $LASTEXITCODE" }
    & $shellExe status
}
else { Write-Host '（WhatIf：未做任何修改）' -ForegroundColor Yellow }

if ($PurgeSettings -and -not $WhatIfPreference) {
    $cfg = Join-Path $env:LOCALAPPDATA 'YGZip'
    if (Test-Path $cfg) {
        Write-Host "删除配置目录：$cfg" -ForegroundColor Yellow
        Remove-Item $cfg -Recurse -Force
    }
    $sendTo = Join-Path $env:APPDATA 'Microsoft\Windows\SendTo\YGZip 压缩.lnk'
    if (Test-Path $sendTo) { Remove-Item $sendTo -Force }
}

if ($RestartExplorer -and -not $WhatIfPreference) {
    Write-Host '==> 重启 explorer.exe…' -ForegroundColor Yellow
    Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue
}

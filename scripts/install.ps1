# YGZip 一键安装（只写 HKCU，不需要管理员权限）
# 用法：pwsh -NoProfile -File Q:\YGZip\scripts\install.ps1 [-CliPath ...] [-GuiPath ...] [-Gui std|lite|pro|none] [-RestartExplorer]
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$CliPath,
    [string]$GuiPath,
    [ValidateSet('std', 'lite', 'pro', 'none')][string]$Gui = 'lite',
    [switch]$RestartExplorer
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$dist = Join-Path $root 'dist'

function Find-Exe([string]$name, [string[]]$dirs, [string]$override) {
    if ($override) { if (Test-Path $override) { return (Resolve-Path $override).Path }; throw "指定路径不存在：$override" }
    foreach ($d in $dirs) {
        $p = Join-Path (Join-Path $dist $d) $name
        if (Test-Path $p) { return (Resolve-Path $p).Path }
    }
    return $null
}

$cli = Find-Exe 'ygz.exe' @('cli', 'portable') $CliPath
if (-not $cli) {
    Write-Host '==> 未找到 ygz.exe，先发布 CLI…' -ForegroundColor Cyan
    & dotnet publish (Join-Path $root 'src\YGZip.Cli\YGZip.Cli.csproj') -c Release -r win-x64 --no-self-contained -o (Join-Path $dist 'cli') | Out-Null
    $built = Get-ChildItem (Join-Path $dist 'cli') -Filter *.exe | Select-Object -First 1
    if ($built) { Rename-Item $built.FullName 'ygz.exe' -Force; $cli = (Join-Path $dist 'cli\ygz.exe') }
}
if (-not (Test-Path $cli)) { throw 'CLI 不可用的，安装终止。' }

$guiExe = switch ($Gui) { 'std' { 'ygz-std.exe' } 'pro' { 'ygz-pro.exe' } 'lite' { 'ygz-lite.exe' } default { $null } }
$guiPath = if ($guiExe) { Find-Exe $guiExe @($Gui, 'lite', 'std', 'pro', 'portable') $GuiPath } else { $null }

$shellExe = Find-Exe 'ygzsh.exe' @('shell')
if (-not $shellExe) {
    Write-Host '==> 未找到 ygzsh.exe，先发布 Shell 注册器…' -ForegroundColor Cyan
    & dotnet publish (Join-Path $root 'src\YGZip.Shell\YGZip.Shell.csproj') -c Release -r win-x64 --no-self-contained -o (Join-Path $dist 'shell') | Out-Null
    $built = Get-ChildItem (Join-Path $dist 'shell') -Filter *.exe | Select-Object -First 1
    if ($built) { Rename-Item $built.FullName 'ygzsh.exe' -Force; $shellExe = (Join-Path $dist 'shell\ygzsh.exe') }
}
if (-not (Test-Path $shellExe)) { throw 'Shell 注册器不可用，安装终止。' }

Write-Host "CLI : $cli" -ForegroundColor Green
if ($guiPath) { Write-Host "GUI : $guiPath" -ForegroundColor Green } else { Write-Host 'GUI : （不注册图形界面入口）' -ForegroundColor Yellow }

$args = @('install', '--ygz', $cli)
if ($guiPath) { $args += @('--gui', $guiPath) }
if ($WhatIfPreference) { $args += '--dry-run' }

if ($PSCmdlet.ShouldProcess("HKCU 右键菜单（CLI=$cli）", '写入 4 类右键动词')) {
    & $shellExe @args
    if ($LASTEXITCODE -ne 0) { throw "ygzsh install 失败，退出码 $LASTEXITCODE" }
    & $shellExe status
}

# 发送到快捷方式由 ygzsh install 负责（SendTo 天然支持多选）
if ($RestartExplorer -and -not $WhatIfPreference) {
    Write-Host '==> 正在重启 explorer.exe（会短暂闪一下任务栏）…' -ForegroundColor Yellow
    Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue
    Write-Host '==> explorer 已由系统自动拉起。' -ForegroundColor Green
}
elseif (-not $RestartExplorer) {
    Write-Host '提示：Win11 默认把经典右键折叠进「显示更多选项」。如需立即生效，可加 -RestartExplorer，或注销重登。' -ForegroundColor Cyan
}

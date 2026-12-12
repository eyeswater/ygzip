# 生成便携版目录：dist\portable
# 用法：pwsh -NoProfile -File Q:\YGZip\scripts\make-portable.ps1 [-Gui lite|std|pro] [-Out Q:\YGZip\dist\portable]
param(
    [ValidateSet('lite', 'std', 'pro')]
    [string]$Gui = 'std',
    [string]$Out = 'Q:\YGZip\dist\portable'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$dist = Join-Path $root 'dist'

function Step($m) { Write-Host "==> $m" -ForegroundColor Cyan }

if (Test-Path $Out) { Remove-Item $Out -Recurse -Force }
New-Item -ItemType Directory -Force $Out | Out-Null

Step "拷贝主界面（$Gui）"
$guiDir = Join-Path $dist $Gui
if (-not (Test-Path $guiDir)) { throw "dist\$Gui 不存在，请先运行 build-all.ps1" }
Copy-Item (Join-Path $guiDir '*') $Out -Recurse -Force

Step '拷贝命令行 ygz.exe'
$cliDir = Join-Path $dist 'cli'
if (Test-Path $cliDir) { Copy-Item (Join-Path $cliDir 'ygz.exe') $Out -Force }
else { Write-Warning 'dist\cli 不存在，便携版将缺少 ygz.exe' }

Step '拷贝右键安装器 ygzsh.exe'
$shellDir = Join-Path $dist 'shell'
if (Test-Path $shellDir) { Copy-Item (Join-Path $shellDir '*') $Out -Recurse -Force }
else { Write-Warning 'dist\shell 不存在，便携版将无法一键装右键' }

Step '放置便携标记与文档'
# 有了这个空文件，程序就会把配置写到 ./config 而不是 %LOCALAPPDATA%
Set-Content (Join-Path $Out 'ygzip.portable') '' -Encoding ascii
foreach ($doc in @('使用手册.md', '许可与致谢.md')) {
    $src = Join-Path $root "docs\$doc"
    if (Test-Path $src) { Copy-Item $src (Join-Path $Out $doc) -Force }
}

Step '自检'
$files = Get-ChildItem $Out -File | Where-Object { $_.Extension -eq '.exe' } | Select-Object -ExpandProperty Name
Write-Host ("    exe: " + ($files -join ', ')) -ForegroundColor Green
$has7z = Test-Path (Join-Path $Out '7z.exe')
Write-Host ("    7z.exe: " + ($(if ($has7z) { '已附带' } else { '缺失（需系统安装 7-Zip）' }))) -ForegroundColor $(if ($has7z) { 'Green' } else { 'Yellow' })
$size = (Get-ChildItem $Out -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("    总体积: {0:N2} MB" -f ($size / 1MB)) -ForegroundColor Green
Write-Host "便携版目录：$Out" -ForegroundColor Cyan

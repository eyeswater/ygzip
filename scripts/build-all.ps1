# YGZip 一键构建：编译全部项目 → 发布到 dist\ 各档目录
# 用法：pwsh -NoProfile -File Q:\YGZip\scripts\build-all.ps1 [-SkipPro] [-Clean]
param(
    [switch]$SkipPro,
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$dist = Join-Path $root 'dist'
# 必须在项目根目录执行，否则 global.json 不生效，会误用缺运行时的 SDK 10
Set-Location $root

if ($Clean) { if (Test-Path $dist) { Remove-Item $dist -Recurse -Force } }
New-Item -ItemType Directory -Force $dist | Out-Null

function Step($m) { Write-Host "==> $m" -ForegroundColor Cyan }
function Ok($m)   { Write-Host "    $m" -ForegroundColor Green }

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

# 目标：名称 / 项目 / 输出目录 / exe 名 / 是否单文件
$targets = @(
    [pscustomobject]@{ Name = 'cli';  Proj = 'src\YGZip.Cli\YGZip.Cli.csproj';   Out = 'cli';  Exe = 'ygz.exe';      Single = $true  }
    [pscustomobject]@{ Name = 'lite'; Proj = 'src\YGZip.Lite\YGZip.Lite.csproj'; Out = 'lite'; Exe = 'ygz-lite.exe'; Single = $true  }
    [pscustomobject]@{ Name = 'std';  Proj = 'src\YGZip.Std\YGZip.Std.csproj';   Out = 'std';  Exe = 'ygz-std.exe';  Single = $false }
    [pscustomobject]@{ Name = 'shell';Proj = 'src\YGZip.Shell\YGZip.Shell.csproj';Out = 'shell';Exe = 'ygzsh.exe';   Single = $true  }
)
if (-not $SkipPro) {
    $targets += [pscustomobject]@{ Name = 'pro'; Proj = 'src\YGZip.Pro\YGZip.Pro.csproj'; Out = 'pro'; Exe = 'ygz-pro.exe'; Single = $false }
}

foreach ($t in $targets) {
    $proj = Join-Path $root $t.Proj
    if (-not (Test-Path $proj)) { Write-Warning "跳过 $($t.Name)：项目不存在"; continue }

    $outDir = Join-Path $dist $t.Out
    Step "发布 $($t.Name) → dist\$($t.Out)"
    $pubArgs = @('publish', $proj, '-c', 'Release', '-r', 'win-x64', '--no-self-contained', '-o', $outDir)
    if ($t.Single) { $pubArgs += @('-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true') }
    & dotnet @pubArgs | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "$($t.Name) 发布失败" }

    # 名字对齐：把 YGZip.X.exe 改成约定的 exe 名
    $exe = Join-Path $outDir $t.Exe
    if (-not (Test-Path $exe)) {
        $built = Get-ChildItem $outDir -Filter '*.exe' | Select-Object -First 1
        if ($built) {
            Rename-Item $built.FullName $t.Exe -Force
            $runtime = Join-Path $outDir ([IO.Path]::GetFileNameWithoutExtension($built.Name) + '.runtimeconfig.json')
            if (Test-Path $runtime) { Rename-Item $runtime (([IO.Path]::GetFileNameWithoutExtension($t.Exe)) + '.runtimeconfig.json') -Force }
        }
    }
    if (Test-Path $exe) { Ok "$($t.Name) → $exe" } else { Write-Warning "$($t.Name)：没找到生成的 exe" }
}

Step '整理 Core SDK（供外部程序调用）'
$coreOut = Join-Path $dist 'core'
New-Item -ItemType Directory -Force $coreOut | Out-Null
& dotnet build (Join-Path $root 'src\YGZip.Core\YGZip.Core.csproj') -c Release | Out-Null
$coreDll = Join-Path $root 'src\YGZip.Core\bin\Release\net7.0\YGZip.Core.dll'
if (-not (Test-Path $coreDll)) { $coreDll = Get-ChildItem (Join-Path $root 'src\YGZip.Core\bin') -Recurse -Filter 'YGZip.Core.dll' | Select-Object -First 1 -ExpandProperty FullName }
if ($coreDll -and (Test-Path $coreDll)) {
    Copy-Item $coreDll $coreOut -Force
    Ok ("Core → dist\core\YGZip.Core.dll ({0:N1} KB)" -f ((Get-Item $coreDll).Length / 1KB))
} else { Write-Warning '没找到 YGZip.Core.dll' }

Step '附带 7z.exe 与许可'
$sevenZip = 'C:\Program Files\7-Zip\7z.exe'
$license = Join-Path $root 'assets\7-Zip-License.txt'
if (Test-Path $sevenZip) {
    Get-ChildItem $dist -Directory | ForEach-Object {
        Copy-Item $sevenZip (Join-Path $_.FullName '7z.exe') -Force
        if (Test-Path $license) { Copy-Item $license (Join-Path $_.FullName '7-Zip-License.txt') -Force }
    }
    Ok '7z.exe 已随包附带（LGPL，附许可全文）'
} else { Write-Warning '未找到 7z.exe' }

Step '体积报告'
Get-ChildItem $dist -Directory | ForEach-Object {
    $size = (Get-ChildItem $_.FullName -Recurse -File | Measure-Object Length -Sum).Sum
    "  {0,-8} {1,8:N2} MB" -f $_.Name, ($size / 1MB)
}


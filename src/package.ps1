$ErrorActionPreference = "Stop"

$rootDir    = Split-Path -Parent $PSScriptRoot
$srcDir     = $PSScriptRoot
$releaseDir = Join-Path $rootDir "release"
$stageRoot  = Join-Path $env:TEMP ("EdgeStudio_PkgStage_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
$pkgFolder  = Join-Path $stageRoot "EdgeStudio"
$pkgAppDir  = Join-Path $pkgFolder "app"
$zipPath    = Join-Path $releaseDir "EdgeStudio_v3.0.0_win-x64_portable.zip"

try {
    Write-Host "[1/5] Preparing clean staging directory..."
    New-Item -ItemType Directory -Path $pkgAppDir -Force | Out-Null
    New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null

    Write-Host "[2/5] Publishing self-contained WinUI 3 + .NET 10 runtime to staging app\..."
    dotnet publish (Join-Path $srcDir "SteamEdgeHide.csproj") `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:WindowsAppSDKSelfContained=true `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $pkgAppDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

    $priSrc = Join-Path $pkgAppDir "SteamEdgeHide.pri"
    if (Test-Path $priSrc) {
        Copy-Item $priSrc (Join-Path $pkgAppDir "resources.pri") -Force
    }
    Copy-Item (Join-Path $srcDir "app.ico") (Join-Path $pkgAppDir "app.ico") -Force

    # Strip any third-party .pdb or .xml doc files to keep package lean and clean
    Get-ChildItem $pkgAppDir -Recurse -Include *.pdb -File -ErrorAction SilentlyContinue | Remove-Item -Force

    Write-Host "[3/5] Compiling root launcher SteamEdgeHide.exe & writing end-user README..."
    $csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    $outLauncher = Join-Path $pkgFolder "SteamEdgeHide.exe"
    & $csc /nologo /target:winexe /optimize+ /win32icon:"$(Join-Path $srcDir 'app.ico')" /out:"$outLauncher" (Join-Path $srcDir "Launcher\Launcher.cs")
    if ($LASTEXITCODE -ne 0) { throw "Launcher compilation failed" }

    $userReadme = @"
====================================================================
  EdgeStudio · 窗口贴边隐藏、置顶与托盘图标深度隐藏工作台 (v3.0)
====================================================================

【作者与官方免费声明】
• 软件作者：1inkup
• B 站官方主页：https://space.bilibili.com/482191845
• 重要声明：本软件永久完全免费公开分享，严禁任何形式盗卖！
  若你通过闲鱼、淘宝、拼多多等任何渠道付费购买获得本软件，请打开软
  件截取首次启动声明界面作为凭证，直接向平台申请全额退款并举报卖家！

--------------------------------------------------------------------
【运行方法（绿色免安装 · 开箱即用）】
1. 请务必先将压缩包【完整解压】到任意非临时文件夹中（切勿直接在压缩
   软件预览窗口内双击运行）。
2. 双击文件夹内的「SteamEdgeHide.exe」即可打开主工作台（已内置完整运
   行环境，支持 64 位 Windows 10 1809+ 及 Windows 11，无需额外安装
   任何运行库）。
3. 注意保持「SteamEdgeHide.exe」与旁边的「app」文件夹在同一目录下。

--------------------------------------------------------------------
【核心功能与默认快捷键】
• 窗口贴边自动隐藏：在主界面选择软件或点击窗口右侧「+ 贴边」，窗口移
  至屏幕左/右/上边缘自动收纳，鼠标移入屏幕边缘或按 Alt+S 瞬时唤出。
• 单窗口钉在最前端：点击「钉在最前端」或按 Ctrl+Alt+T 置顶任意窗口，
  支持自定义穿透彩色高亮描边。
• 托盘图标深度隐藏：在左侧「托盘图标深度隐藏 -> 管理」勾选后台软件，
  可将其图标从任务栏与折叠框中彻底抹除（默认按 Ctrl+Alt+H 切换，支持
  设置密码或九宫格手势验证保护；退出本程序时自动还原图标）。
• 全屏游戏沉浸全隐：全屏游戏/视频时自动彻底隐藏贴边露边与系统任务栏。
• 默认全局快捷键（均可在界面左下角「快捷键设置...」中修改或清除）：
  - Alt+S       ：手动呼出 / 收起贴边窗口
  - Ctrl+Alt+B  ：绑定 / 解绑鼠标指向窗口
  - Ctrl+Alt+T  ：钉在最前端 / 取消置顶鼠标指向窗口
  - Ctrl+Alt+H  ：隐藏 / 恢复选中的第三方托盘图标
  - Ctrl+Alt+S  ：显示 / 隐藏本软件托盘图标（隐藏后重开程序亦可唤起）
====================================================================
"@
    # UTF-8 with BOM ensures legacy Windows 10 Notepad displays Chinese cleanly
    [System.IO.File]::WriteAllText((Join-Path $pkgFolder "使用说明（必读）.txt"), $userReadme, (New-Object System.Text.UTF8Encoding($true)))

    Write-Host "[4/5] Running privacy & self-containment verification..."
    if (-not (Test-Path (Join-Path $pkgAppDir "coreclr.dll"))) {
        throw "Verification failed: coreclr.dll missing (package is not self-contained)!"
    }
    if (-not (Test-Path (Join-Path $pkgAppDir "resources.pri"))) {
        throw "Verification failed: resources.pri missing!"
    }
    $strayConfigs = @(Get-ChildItem $pkgFolder -Recurse -Filter "config.json" -Force -ErrorAction SilentlyContinue)
    if ($strayConfigs.Count -gt 0) {
        throw "Verification failed: stray config.json found in staging folder!"
    }

    Write-Host "[5/5] Creating high-compression ZIP archive..."
    if (Test-Path $zipPath) {
        Remove-Item $zipPath -Force
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $stageRoot,
        $zipPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false)

    $zipInfo = Get-Item $zipPath
    $sizeMb = [math]::Round($zipInfo.Length / 1MB, 2)
    Write-Host "Package complete: $zipPath ($sizeMb MB)"
}
finally {
    Remove-Item (Join-Path $srcDir "bin"), (Join-Path $srcDir "obj") -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path $stageRoot) {
        Remove-Item $stageRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

param(
    [switch]$IncludeLiteFrameworkDependent
)

$ErrorActionPreference = "Stop"

$rootDir    = Split-Path -Parent $PSScriptRoot
$srcDir     = $PSScriptRoot
$releaseDir = Join-Path $rootDir "release"

[xml]$csproj = Get-Content -LiteralPath (Join-Path $srcDir "EdgeStudio.csproj") -Encoding UTF8
$appVersion = $csproj.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($appVersion)) {
    throw "Could not read <Version> from EdgeStudio.csproj"
}
$appVersion = $appVersion.Trim()

$stageRoot  = Join-Path $env:TEMP ("EdgeStudio_PkgStage_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
$pkgFolder  = Join-Path $stageRoot "EdgeStudio"
$pkgAppDir  = Join-Path $pkgFolder "app"
$zipPath    = Join-Path $releaseDir "EdgeStudio_v${appVersion}_win-x64_portable.zip"
$syncScript = Join-Path $srcDir "sync-version.ps1"
$tmpAsmInfo = Join-Path $env:TEMP ("EdgeStudio_PkgAsm_" + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".cs")

try {
    Write-Host "[0/5] Syncing version metadata & verifying CHANGELOG..."
    & $syncScript -SyncAll -VerifyChangelog -EmitLauncherAssemblyInfoPath $tmpAsmInfo

    Write-Host "[1/5] Preparing clean staging directory for v${appVersion}..."
    Remove-Item (Join-Path $srcDir "bin"), (Join-Path $srcDir "obj") -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Path $pkgAppDir -Force | Out-Null
    New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null

    Write-Host "[2/5] Publishing self-contained WinUI 3 + .NET 10 runtime to staging app\..."
    dotnet publish (Join-Path $srcDir "EdgeStudio.csproj") `
        -c Release `
        -r win-x64 `
        -p:SelfContained=true `
        -p:WindowsAppSDKSelfContained=true `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $pkgAppDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

    $priSrc = Join-Path $pkgAppDir "EdgeStudio.pri"
    if (Test-Path -LiteralPath $priSrc) {
        Copy-Item -LiteralPath $priSrc -Destination (Join-Path $pkgAppDir "resources.pri") -Force
    }
    Copy-Item -LiteralPath (Join-Path $srcDir "app.ico") -Destination (Join-Path $pkgAppDir "app.ico") -Force

    # Strip third-party .pdb/.xml docs, unused locale satellite folders, and unused Windows AI / NPU native payloads (~40 MB savings)
    Get-ChildItem -LiteralPath $pkgAppDir -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -eq '.pdb' -or ($_.Extension -eq '.xml' -and $_.Name -notlike '*.VisualElementsManifest.xml') } | Remove-Item -Force
    $keepLocales = @("zh-CN", "zh-Hans", "en-US")
    Get-ChildItem -LiteralPath $pkgAppDir -Directory -ErrorAction SilentlyContinue | Where-Object {
        ($_.Name -match '^[a-z]{2,3}(-[A-Za-z0-9]{2,8}){1,2}$' -and $keepLocales -notcontains $_.Name) -or ($_.Name -eq "NpuDetect")
    } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    foreach ($unusedBin in @("onnxruntime.dll", "DirectML.dll")) {
        $binPath = Join-Path $pkgAppDir $unusedBin
        if (Test-Path -LiteralPath $binPath) { Remove-Item -LiteralPath $binPath -Force -ErrorAction SilentlyContinue }
    }

    Write-Host "[3/5] Compiling root launcher EdgeStudio.exe & writing end-user README..."
    $csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    $outLauncher = Join-Path $pkgFolder "EdgeStudio.exe"
    & $csc /nologo /target:winexe /optimize+ /r:System.Runtime.Serialization.dll /win32icon:"$(Join-Path $srcDir 'app.ico')" /out:"$outLauncher" (Join-Path $srcDir "Launcher\Launcher.cs") (Join-Path $srcDir "RuntimeStateStore.cs") (Join-Path $srcDir "WindowRestoreHelper.cs") $tmpAsmInfo
    if ($LASTEXITCODE -ne 0) { throw "Launcher compilation failed" }

    Copy-Item -LiteralPath (Join-Path $srcDir "EdgeStudio.VisualElementsManifest.root.xml") -Destination (Join-Path $pkgFolder "EdgeStudio.VisualElementsManifest.xml") -Force
    Copy-Item -LiteralPath (Join-Path $srcDir "EdgeStudio.VisualElementsManifest.app.xml") -Destination (Join-Path $pkgAppDir "EdgeStudio.VisualElementsManifest.xml") -Force

    $userReadme = @"
====================================================================
  EdgeStudio · 窗口贴边隐藏、边缘书签与个性化桌面工作台 (v${appVersion})
====================================================================

【作者与官方免费声明】
• 软件作者：1inkup
• B 站官方主页：https://space.bilibili.com/482191845
• GitHub 开源仓库：https://github.com/z0z1inkup-afk/EdgeStudio
• 重要声明：本软件永久完全免费公开分享，严禁任何形式盗卖！
  若你通过闲鱼、淘宝、拼多多等任何渠道付费购买获得本软件，请打开软
  件截取首次启动声明界面作为凭证，直接向平台申请全额退款并举报卖家！

--------------------------------------------------------------------
【运行方法（绿色免安装 · 开箱即用）】
1. 请务必先将压缩包【完整解压】到任意非临时文件夹中（切勿直接在压缩
   软件预览窗口内双击运行）。
2. 双击文件夹内的「EdgeStudio.exe」即可打开主工作台（已内置完整运
   行环境，支持 64 位 Windows 10 1809+ 及 Windows 11，无需额外安装
   任何运行库）。
3. 注意保持「EdgeStudio.exe」与旁边的「app」文件夹在同一目录下。

--------------------------------------------------------------------
【核心功能与默认快捷键】
• 窗口四边丝滑贴边 & 边缘书签：在右侧主列表打开软件贴边开关即可收纳
  至屏幕左/右/上/下边缘；启用「边缘书签标签」后，隐藏态自动生成抗锯
  齿书签（默认顶端对齐并自动提取软件主色调），支持悬停防误触延迟或左
  键点击唤出，多窗同边自动错开防重叠；支持配置「允许被其他窗口遮挡」。
• 单窗口钉在最前端：点击行内「置顶」按钮或按 Ctrl+Alt+T 置顶任意窗
  口，支持自定义穿透彩色高亮描边。
• 隐藏系统托盘与二级托盘区（全面支持 Win10 / Win11）：行内点击眼睛图标
  可一键同步隐藏或恢复该软件的任务栏与托盘图标；也可在左侧「隐藏系统托盘」
  点击管理要隐藏的软件或点击「一键恢复」，支持密码/九宫格手势保护与高频
  刷新软件自动反闪烁保护（退出程序或右键菜单「一键还原」时无损恢复全部
  贴边窗口与托盘图标）。
• 微信 / QQ 桌面消息通知区与悬停迷你音乐控件：支持零注入后台监听并在桌面
  角落弹出 2x 超采样抗锯齿卡片（可选紧凑/标准/宽大尺寸与亚克力/磨砂/纯色
  样式）；悬停音乐软件书签可弹出迷你播放器并支持独立桌面歌词。
• 个性化与外观中心：内置 HarmonyOS Sans SC 字体，支持跟随系统/浅色/深色
  主题、自定义强调色、亚克力/云母材质及书签大小圆角透明度实时预览定制。
• 软件内检测与一键在线更新：点击主界面顶部栏版本徽章即可检查更新、
  查看更新日志并一键下载安装新版（支持国内加速镜像与 SHA-256 校验）。
• 全屏游戏沉浸全隐：全屏游戏/视频时自动彻底隐藏贴边窗口、书签与系统
  任务栏。
• 默认全局快捷键（均可在界面左下角「快捷键设置」中修改或清除）：
  - Alt+S       ：手动呼出 / 收起贴边窗口
  - Ctrl+Alt+B  ：绑定 / 解绑鼠标指向窗口
  - Ctrl+Alt+T  ：钉在最前端 / 取消置顶鼠标指向窗口
  - Ctrl+Alt+H  ：隐藏 / 恢复选中的第三方托盘图标
  - Ctrl+Alt+S  ：显示 / 隐藏本软件托盘图标（隐藏后重开程序亦可唤起）
  - Ctrl+Alt+E  ：快捷唤出 / 隐藏 EdgeStudio 主界面（唤醒与隐藏双向）
• 界面字体授权：内置免费商用的 HarmonyOS Sans SC 字体，完整官方授权说明
  详见 app\Assets\Fonts\LICENSE_HarmonyOS_Sans.txt。
====================================================================
"@
    # UTF-8 with BOM ensures legacy Windows 10 Notepad displays Chinese cleanly
    [System.IO.File]::WriteAllText((Join-Path $pkgFolder "使用说明（必读）.txt"), $userReadme, (New-Object System.Text.UTF8Encoding($true)))

    Write-Host "[4/5] Running privacy & self-containment verification..."
    if (-not (Test-Path -LiteralPath (Join-Path $pkgFolder "EdgeStudio.exe"))) {
        throw "Verification failed: root EdgeStudio.exe missing!"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $pkgAppDir "coreclr.dll"))) {
        throw "Verification failed: coreclr.dll missing (package is not self-contained)!"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $pkgAppDir "resources.pri"))) {
        throw "Verification failed: resources.pri missing!"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $pkgAppDir "Assets\brand_hero_3d.png"))) {
        throw "Verification failed: Assets\brand_hero_3d.png missing!"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $pkgFolder "EdgeStudio.VisualElementsManifest.xml"))) {
        throw "Verification failed: root EdgeStudio.VisualElementsManifest.xml missing!"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $pkgAppDir "EdgeStudio.VisualElementsManifest.xml"))) {
        throw "Verification failed: app\EdgeStudio.VisualElementsManifest.xml missing!"
    }
    foreach ($tileName in @("Tile150x150.png", "Tile70x70.png")) {
        $tilePath = Join-Path $pkgAppDir "Assets\$tileName"
        if (-not (Test-Path -LiteralPath $tilePath)) {
            throw "Verification failed: Assets\$tileName missing!"
        }
    }
    $srcFontsDir = Join-Path $srcDir "Assets\Fonts"
    $srcRegFont  = Join-Path $srcFontsDir "HarmonyOS_Sans_SC_Regular.ttf"
    $srcMedFont  = Join-Path $srcFontsDir "HarmonyOS_Sans_SC_Medium.ttf"
    $srcHasAnyFont = (Test-Path -LiteralPath $srcRegFont) -or (Test-Path -LiteralPath $srcMedFont)
    if ($srcHasAnyFont) {
        $pkgFontsDir = Join-Path $pkgAppDir "Assets\Fonts"
        $pkgRegFont  = Join-Path $pkgFontsDir "HarmonyOS_Sans_SC_Regular.ttf"
        $pkgMedFont  = Join-Path $pkgFontsDir "HarmonyOS_Sans_SC_Medium.ttf"
        $pkgFontLic  = Join-Path $pkgFontsDir "LICENSE_HarmonyOS_Sans.txt"
        if (-not (Test-Path -LiteralPath $pkgRegFont) -or (Get-Item -LiteralPath $pkgRegFont).Length -le 1MB) {
            throw "Verification failed: Assets\Fonts\HarmonyOS_Sans_SC_Regular.ttf missing or invalid (<= 1MB)!"
        }
        if (-not (Test-Path -LiteralPath $pkgMedFont) -or (Get-Item -LiteralPath $pkgMedFont).Length -le 1MB) {
            throw "Verification failed: Assets\Fonts\HarmonyOS_Sans_SC_Medium.ttf missing or invalid (<= 1MB)!"
        }
        if (-not (Test-Path -LiteralPath $pkgFontLic)) {
            throw "Verification failed: Assets\Fonts\LICENSE_HarmonyOS_Sans.txt missing!"
        }
    }
    else {
        Write-Warning "src\Assets\Fonts\ 尚未放入 HarmonyOS_Sans_SC_Regular.ttf / HarmonyOS_Sans_SC_Medium.ttf，正式发版前请放齐字体资产并重新打包。"
    }
    $expectedFileVer = "${appVersion}.0"
    $launcherVer = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($outLauncher).FileVersion
    if ($launcherVer -ne $expectedFileVer) {
        throw "Verification failed: EdgeStudio.exe FileVersion=$launcherVer != $expectedFileVer"
    }
    $appDllVer = [System.Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $pkgAppDir "EdgeStudio.dll")).FileVersion
    if ($appDllVer -ne $expectedFileVer) {
        throw "Verification failed: app\EdgeStudio.dll FileVersion=$appDllVer != $expectedFileVer"
    }
    $strayConfigs = @(Get-ChildItem $pkgFolder -Recurse -Filter "config.json" -Force -ErrorAction SilentlyContinue)
    if ($strayConfigs.Count -gt 0) {
        throw "Verification failed: stray config.json found in staging folder!"
    }

    Write-Host "[5/5] Creating high-compression ZIP archive..."
    if (Test-Path -LiteralPath $zipPath) {
        Remove-Item -LiteralPath $zipPath -Force
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $stageRoot,
        $zipPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false)

    $zipInfo = Get-Item -LiteralPath $zipPath
    $sizeMb = [math]::Round($zipInfo.Length / 1MB, 2)
    $sha256 = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
    Write-Host "Package complete: $zipPath ($sizeMb MB)"
    Write-Host "SHA-256: $sha256"

    if ($IncludeLiteFrameworkDependent) {
        Write-Host "[Bonus] Building lightweight framework-dependent package..."
        $liteStage = Join-Path $env:TEMP ("EdgeStudio_LiteStage_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
        $liteFolder = Join-Path $liteStage "EdgeStudio"
        $liteAppDir = Join-Path $liteFolder "app"
        $liteZipPath = Join-Path $releaseDir "EdgeStudio_v${appVersion}_win-x64_lite_fd.zip"
        try {
            New-Item -ItemType Directory -Path $liteAppDir -Force | Out-Null
            dotnet publish (Join-Path $srcDir "EdgeStudio.csproj") `
                -c Release -r win-x64 --self-contained false `
                -p:WindowsAppSDKSelfContained=false -p:DebugType=none -p:DebugSymbols=false `
                -o $liteAppDir
            if ($LASTEXITCODE -ne 0) { throw "Lite dotnet publish failed" }
            $lPri = Join-Path $liteAppDir "EdgeStudio.pri"
            if (Test-Path $lPri) { Copy-Item $lPri (Join-Path $liteAppDir "resources.pri") -Force }
            Copy-Item (Join-Path $srcDir "app.ico") (Join-Path $liteAppDir "app.ico") -Force
            Copy-Item $outLauncher (Join-Path $liteFolder "EdgeStudio.exe") -Force
            Copy-Item (Join-Path $srcDir "EdgeStudio.VisualElementsManifest.root.xml") (Join-Path $liteFolder "EdgeStudio.VisualElementsManifest.xml") -Force
            Copy-Item (Join-Path $srcDir "EdgeStudio.VisualElementsManifest.app.xml") (Join-Path $liteAppDir "EdgeStudio.VisualElementsManifest.xml") -Force
            Copy-Item (Join-Path $pkgFolder "使用说明（必读）.txt") (Join-Path $liteFolder "使用说明（必读）.txt") -Force
            Get-ChildItem -LiteralPath $liteAppDir -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -eq '.pdb' -or ($_.Extension -eq '.xml' -and $_.Name -notlike '*.VisualElementsManifest.xml') } | Remove-Item -Force
            Get-ChildItem $liteAppDir -Directory -ErrorAction SilentlyContinue | Where-Object {
                ($_.Name -match '^[a-z]{2,3}(-[A-Za-z0-9]{2,8}){1,2}$' -and $keepLocales -notcontains $_.Name)
            } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
            if (Test-Path $liteZipPath) { Remove-Item $liteZipPath -Force }
            [System.IO.Compression.ZipFile]::CreateFromDirectory($liteStage, $liteZipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
            $liteMb = [math]::Round((Get-Item $liteZipPath).Length / 1MB, 2)
            Write-Host "Lite Package complete: $liteZipPath ($liteMb MB)"
        }
        finally {
            if (Test-Path $liteStage) { Remove-Item $liteStage -Recurse -Force -ErrorAction SilentlyContinue }
        }
    }
}
finally {
    Remove-Item (Join-Path $srcDir "bin"), (Join-Path $srcDir "obj") -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path $tmpAsmInfo) {
        Remove-Item $tmpAsmInfo -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path $stageRoot) {
        Remove-Item $stageRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

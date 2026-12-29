param(
    [string]$OutputRoot = "",
    [switch]$SkipStopRunning
)

$ErrorActionPreference = "Stop"
$rootDir    = Split-Path -Parent $PSScriptRoot
$srcDir     = $PSScriptRoot
$isIsolated = -not [string]::IsNullOrWhiteSpace($OutputRoot)
$targetRoot = if ($isIsolated) { [System.IO.Path]::GetFullPath($OutputRoot) } else { $rootDir }
$appDir     = Join-Path $targetRoot "app"
$shouldStop = (-not $isIsolated) -and (-not $SkipStopRunning)

$syncScript = Join-Path $srcDir "sync-version.ps1"
$tmpAsmInfo = Join-Path $env:TEMP ("EdgeStudio_LauncherAsm_" + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".cs")

try {
    if ($shouldStop) {
        Write-Host "[1/4] Stopping running EdgeStudio / legacy instances (if any)..."
        foreach ($procName in @("EdgeStudio", "SteamEdgeHide")) {
            if (Get-Process -Name $procName -ErrorAction SilentlyContinue) {
                foreach ($exeName in @("EdgeStudio.exe", "SteamEdgeHide.exe")) {
                    $launcherPath = Join-Path $rootDir $exeName
                    if (Test-Path -LiteralPath $launcherPath) {
                        Start-Process -FilePath $launcherPath -ArgumentList "--quit" -Wait -ErrorAction SilentlyContinue
                        Start-Sleep -Milliseconds 350
                    }
                }
                for ($w = 0; $w -lt 10; $w++) {
                    if (-not (Get-Process -Name $procName -ErrorAction SilentlyContinue)) { break }
                    Start-Sleep -Milliseconds 150
                }
                Get-Process -Name $procName -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
                Start-Sleep -Milliseconds 250
            }
        }
    }
    else {
        Write-Host "[1/4] Skipping process shutdown (isolated/skip mode -> $targetRoot)..."
    }

    if ($isIsolated) {
        New-Item -ItemType Directory -Path $appDir -Force | Out-Null
    }
    else {
        $legacyRootExe = Join-Path $rootDir "SteamEdgeHide.exe"
        if (Test-Path -LiteralPath $legacyRootExe) {
            Remove-Item -LiteralPath $legacyRootExe -Force -ErrorAction SilentlyContinue
        }
        if (Test-Path -LiteralPath $appDir) {
            Get-ChildItem -LiteralPath $appDir -Filter "SteamEdgeHide.*" -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
        }
    }

    & $syncScript -SyncManifestOnly -EmitLauncherAssemblyInfoPath $tmpAsmInfo

    Write-Host "[2/4] Publishing WinUI 3 application to $appDir..."
    dotnet publish (Join-Path $srcDir "EdgeStudio.csproj") -c Release -r win-x64 --self-contained false -p:WindowsAppSDKSelfContained=true -o $appDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

    $priSrc = Join-Path $appDir "EdgeStudio.pri"
    if (Test-Path -LiteralPath $priSrc) {
        Copy-Item -LiteralPath $priSrc -Destination (Join-Path $appDir "resources.pri") -Force
    }
    Copy-Item -LiteralPath (Join-Path $srcDir "app.ico") -Destination (Join-Path $appDir "app.ico") -Force

    # Prune unused locale satellite folders and unused Windows AI / NPU native binaries (~40 MB savings)
    $keepLocales = @("zh-CN", "zh-Hans", "en-US")
    Get-ChildItem -LiteralPath $appDir -Directory -ErrorAction SilentlyContinue | Where-Object {
        ($_.Name -match '^[a-z]{2,3}(-[A-Za-z0-9]{2,8}){1,2}$' -and $keepLocales -notcontains $_.Name) -or ($_.Name -eq "NpuDetect")
    } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    foreach ($unusedBin in @("onnxruntime.dll", "DirectML.dll")) {
        $binPath = Join-Path $appDir $unusedBin
        if (Test-Path -LiteralPath $binPath) { Remove-Item -LiteralPath $binPath -Force -ErrorAction SilentlyContinue }
    }
    Get-ChildItem -LiteralPath $appDir -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -eq '.pdb' -or ($_.Extension -eq '.xml' -and $_.Name -notlike '*.VisualElementsManifest.xml') } | Remove-Item -Force -ErrorAction SilentlyContinue

    $outLauncher = Join-Path $targetRoot "EdgeStudio.exe"
    Write-Host "[3/4] Compiling root launcher $outLauncher..."
    $csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    & $csc /nologo /target:winexe /optimize+ /r:System.Runtime.Serialization.dll /win32icon:"$(Join-Path $srcDir 'app.ico')" /out:"$outLauncher" (Join-Path $srcDir "Launcher\Launcher.cs") (Join-Path $srcDir "RuntimeStateStore.cs") (Join-Path $srcDir "WindowRestoreHelper.cs") $tmpAsmInfo
    if ($LASTEXITCODE -ne 0) { throw "Launcher compilation failed" }

    Copy-Item -LiteralPath (Join-Path $srcDir "EdgeStudio.VisualElementsManifest.root.xml") -Destination (Join-Path $targetRoot "EdgeStudio.VisualElementsManifest.xml") -Force
    Copy-Item -LiteralPath (Join-Path $srcDir "EdgeStudio.VisualElementsManifest.app.xml") -Destination (Join-Path $appDir "EdgeStudio.VisualElementsManifest.xml") -Force

    Write-Host "[4/4] Cleaning intermediate bin/ and obj/ caches..."
    Remove-Item (Join-Path $srcDir "bin"), (Join-Path $srcDir "obj") -Recurse -Force -ErrorAction SilentlyContinue

    Write-Host "Build complete: $outLauncher"
}
finally {
    if (Test-Path -LiteralPath $tmpAsmInfo) {
        Remove-Item -LiteralPath $tmpAsmInfo -Force -ErrorAction SilentlyContinue
    }
}

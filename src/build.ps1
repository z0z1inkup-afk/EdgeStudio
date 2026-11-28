$ErrorActionPreference = "Stop"
$rootDir = Split-Path -Parent $PSScriptRoot
$srcDir  = $PSScriptRoot
$appDir  = Join-Path $rootDir "app"

Write-Host "[1/4] Stopping running SteamEdgeHide instance (if any)..."
if (Get-Process -Name "SteamEdgeHide" -ErrorAction SilentlyContinue) {
    $launcherPath = Join-Path $rootDir "SteamEdgeHide.exe"
    if (Test-Path $launcherPath) {
        Start-Process $launcherPath -ArgumentList "--quit" -Wait
        Start-Sleep -Milliseconds 350
    }
    Get-Process -Name "SteamEdgeHide" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 250
}

Write-Host "[2/4] Publishing WinUI 3 application to app\..."
dotnet publish (Join-Path $srcDir "SteamEdgeHide.csproj") -c Release -r win-x64 --self-contained false -p:WindowsAppSDKSelfContained=true -o $appDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$priSrc = Join-Path $appDir "SteamEdgeHide.pri"
if (Test-Path $priSrc) {
    Copy-Item $priSrc (Join-Path $appDir "resources.pri") -Force
}
Copy-Item (Join-Path $srcDir "app.ico") (Join-Path $appDir "app.ico") -Force

Write-Host "[3/4] Compiling root launcher SteamEdgeHide.exe..."
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /target:winexe /optimize+ /win32icon:"$(Join-Path $srcDir 'app.ico')" /out:"$(Join-Path $rootDir 'SteamEdgeHide.exe')" (Join-Path $srcDir "Launcher\Launcher.cs")
if ($LASTEXITCODE -ne 0) { throw "Launcher compilation failed" }

Write-Host "[4/4] Cleaning intermediate bin/ and obj/ caches..."
Remove-Item (Join-Path $srcDir "bin"), (Join-Path $srcDir "obj") -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "Build complete: $(Join-Path $rootDir 'SteamEdgeHide.exe')"

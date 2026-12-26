param(
    [switch]$SyncManifestOnly,
    [switch]$SyncAll,
    [switch]$VerifyChangelog,
    [switch]$CheckOnly,
    [string]$EmitLauncherAssemblyInfoPath = ""
)

$ErrorActionPreference = "Stop"

$srcDir  = $PSScriptRoot
$rootDir = Split-Path -Parent $srcDir

$csprojPath    = Join-Path $srcDir "EdgeStudio.csproj"
$manifestPath  = Join-Path $srcDir "app.manifest"
$readmePath    = Join-Path $rootDir "README.md"
$readmeEnPath  = Join-Path $rootDir "README_EN.md"
$changelogPath = Join-Path $rootDir "CHANGELOG.md"
$handoffPath   = Join-Path $rootDir "HANDOFF.md"
$mainXamlPath  = Join-Path $srcDir "MainWindow.xaml"
$launcherExe   = Join-Path $rootDir "EdgeStudio.exe"
$appDllPath    = Join-Path (Join-Path $rootDir "app") "EdgeStudio.dll"

if (-not (Test-Path -LiteralPath $csprojPath)) {
    throw "Missing csproj: $csprojPath"
}

[xml]$csproj = Get-Content -LiteralPath $csprojPath -Encoding UTF8
$rawVer = $csproj.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($rawVer)) {
    throw "Could not read <Version> from EdgeStudio.csproj"
}
$semVer = $rawVer.Trim()
if ($semVer -notmatch '^\d+\.\d+\.\d+$') {
    throw "Invalid <Version> '$semVer' in EdgeStudio.csproj (expected X.Y.Z)"
}

$tagVer  = "v$semVer"
$fileVer = "$semVer.0"

function Write-Utf8NoBomIfChanged([string]$path, [string]$newText, [string]$oldText) {
    if ([string]::Equals($newText, $oldText, [System.StringComparison]::Ordinal)) {
        return $false
    }
    [System.IO.File]::WriteAllText($path, $newText, (New-Object System.Text.UTF8Encoding($false)))
    return $true
}

# ── 1. 同步写入阶段 ──
if (-not $CheckOnly -and ($SyncManifestOnly -or $SyncAll)) {
    if (Test-Path -LiteralPath $manifestPath) {
        $mRaw = [System.IO.File]::ReadAllText($manifestPath, [System.Text.Encoding]::UTF8)
        $mNew = [regex]::Replace(
            $mRaw,
            '(<assemblyIdentity\s+version=")[^"]+("\s+name="EdgeStudio\.app"\s*/>)',
            ('${1}' + $fileVer + '${2}'))
        if (Write-Utf8NoBomIfChanged $manifestPath $mNew $mRaw) {
            Write-Host "[sync-version] Updated app.manifest -> $fileVer"
        }
    }
}

if (-not $CheckOnly -and $SyncAll) {
    if (Test-Path -LiteralPath $readmePath) {
        $rRaw = [System.IO.File]::ReadAllText($readmePath, [System.Text.Encoding]::UTF8)
        $rNew = [regex]::Replace($rRaw, '下载最新版 v\d+\.\d+\.\d+', "下载最新版 $tagVer")
        $rNew = [regex]::Replace($rNew, 'EdgeStudio_v\d+\.\d+\.\d+_win-x64_portable\.zip', "EdgeStudio_${tagVer}_win-x64_portable.zip")
        $rNew = [regex]::Replace($rNew, 'Version-v\d+\.\d+\.\d+', "Version-$tagVer")
        if (Write-Utf8NoBomIfChanged $readmePath $rNew $rRaw) {
            Write-Host "[sync-version] Updated README.md -> $tagVer"
        }
    }
    if (Test-Path -LiteralPath $readmeEnPath) {
        $reRaw = [System.IO.File]::ReadAllText($readmeEnPath, [System.Text.Encoding]::UTF8)
        $reNew = [regex]::Replace($reRaw, 'Download Latest v\d+\.\d+\.\d+', "Download Latest $tagVer")
        $reNew = [regex]::Replace($reNew, 'EdgeStudio_v\d+\.\d+\.\d+_win-x64_portable\.zip', "EdgeStudio_${tagVer}_win-x64_portable.zip")
        $reNew = [regex]::Replace($reNew, 'Version-v\d+\.\d+\.\d+', "Version-$tagVer")
        if (Write-Utf8NoBomIfChanged $readmeEnPath $reNew $reRaw) {
            Write-Host "[sync-version] Updated README_EN.md -> $tagVer"
        }
    }
}

# ── 2. 为根目录 Launcher 生成临时 AssemblyInfo ──
if (-not [string]::IsNullOrWhiteSpace($EmitLauncherAssemblyInfoPath)) {
    $asmDir = Split-Path -Parent $EmitLauncherAssemblyInfoPath
    if (-not [string]::IsNullOrEmpty($asmDir) -and -not (Test-Path -LiteralPath $asmDir)) {
        New-Item -ItemType Directory -Path $asmDir -Force | Out-Null
    }
    $asmCode = @"
using System.Reflection;

[assembly: AssemblyTitle("EdgeStudio")]
[assembly: AssemblyProduct("EdgeStudio")]
[assembly: AssemblyCompany("1inkup")]
[assembly: AssemblyVersion("$fileVer")]
[assembly: AssemblyFileVersion("$fileVer")]
[assembly: AssemblyInformationalVersion("$semVer")]
"@
    [System.IO.File]::WriteAllText($EmitLauncherAssemblyInfoPath, $asmCode, (New-Object System.Text.UTF8Encoding($false)))
}

# ── 3. 一致性自检阶段 ──
if ($CheckOnly -or $VerifyChangelog) {
    $errors   = New-Object System.Collections.Generic.List[string]
    $warnings = New-Object System.Collections.Generic.List[string]

    Write-Host "=== EdgeStudio Version & Docs Check (SSOT: $tagVer / $fileVer) ==="

    # 3.1 app.manifest
    if (Test-Path -LiteralPath $manifestPath) {
        $mTxt = [System.IO.File]::ReadAllText($manifestPath, [System.Text.Encoding]::UTF8)
        $mm = [regex]::Match($mTxt, '<assemblyIdentity\s+version="([^"]+)"\s+name="EdgeStudio\.app"')
        if (-not $mm.Success) {
            $errors.Add("app.manifest: assemblyIdentity version attribute not found")
        }
        elseif ($mm.Groups[1].Value -ne $fileVer) {
            $errors.Add("app.manifest: version=$($mm.Groups[1].Value) != expected $fileVer")
        }
        else {
            Write-Host "[OK] app.manifest version == $fileVer"
        }
    }

    # 3.2 README.md
    if (Test-Path -LiteralPath $readmePath) {
        $rTxt = [System.IO.File]::ReadAllText($readmePath, [System.Text.Encoding]::UTF8)
        $dlMatches = [regex]::Matches($rTxt, '下载最新版 v(\d+\.\d+\.\d+)')
        $zipMatches = [regex]::Matches($rTxt, 'EdgeStudio_v(\d+\.\d+\.\d+)_win-x64_portable\.zip')
        $badgeMatches = [regex]::Matches($rTxt, 'Version-v(\d+\.\d+\.\d+)')
        $readmeBad = $false
        foreach ($m in $dlMatches) {
            if ($m.Groups[1].Value -ne $semVer) {
                $errors.Add("README.md: link version v$($m.Groups[1].Value) != $tagVer")
                $readmeBad = $true
            }
        }
        foreach ($m in $zipMatches) {
            if ($m.Groups[1].Value -ne $semVer) {
                $errors.Add("README.md: zip filename v$($m.Groups[1].Value) != $tagVer")
                $readmeBad = $true
            }
        }
        foreach ($m in $badgeMatches) {
            if ($m.Groups[1].Value -ne $semVer) {
                $errors.Add("README.md: badge version v$($m.Groups[1].Value) != $tagVer")
                $readmeBad = $true
            }
        }
        if (-not $readmeBad) {
            Write-Host "[OK] README.md version references == $tagVer"
        }
    }

    # 3.2b README_EN.md
    if (Test-Path -LiteralPath $readmeEnPath) {
        $reTxt = [System.IO.File]::ReadAllText($readmeEnPath, [System.Text.Encoding]::UTF8)
        $reZipMatches = [regex]::Matches($reTxt, 'EdgeStudio_v(\d+\.\d+\.\d+)_win-x64_portable\.zip')
        $reBadgeMatches = [regex]::Matches($reTxt, 'Version-v(\d+\.\d+\.\d+)')
        $readmeEnBad = $false
        foreach ($m in $reZipMatches) {
            if ($m.Groups[1].Value -ne $semVer) {
                $errors.Add("README_EN.md: zip filename v$($m.Groups[1].Value) != $tagVer")
                $readmeEnBad = $true
            }
        }
        foreach ($m in $reBadgeMatches) {
            if ($m.Groups[1].Value -ne $semVer) {
                $errors.Add("README_EN.md: badge version v$($m.Groups[1].Value) != $tagVer")
                $readmeEnBad = $true
            }
        }
        if (-not $readmeEnBad) {
            Write-Host "[OK] README_EN.md version references == $tagVer"
        }
    }

    # 3.3 MainWindow.xaml
    if (Test-Path -LiteralPath $mainXamlPath) {
        $xTxt = [System.IO.File]::ReadAllText($mainXamlPath, [System.Text.Encoding]::UTF8)
        if ($xTxt -match 'x:Name="TxtUpdateBtnLabel"[^>]*Text="v\d+\.\d+\.\d+"') {
            $errors.Add("MainWindow.xaml: TxtUpdateBtnLabel still hardcodes a version string")
        }
        else {
            Write-Host "[OK] MainWindow.xaml has no hardcoded version label"
        }
    }

    # 3.4 PE binaries
    if (Test-Path -LiteralPath $launcherExe) {
        $lv = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($launcherExe).FileVersion
        if ($lv -ne $fileVer) {
            $errors.Add("EdgeStudio.exe FileVersion=$lv != expected $fileVer")
        }
        else {
            Write-Host "[OK] EdgeStudio.exe FileVersion == $fileVer"
        }
    }
    if (Test-Path -LiteralPath $appDllPath) {
        $av = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($appDllPath).FileVersion
        if ($av -ne $fileVer) {
            $errors.Add("app\EdgeStudio.dll FileVersion=$av != expected $fileVer")
        }
        else {
            Write-Host "[OK] app\EdgeStudio.dll FileVersion == $fileVer"
        }
    }

    # 3.5 CHANGELOG.md
    if (Test-Path -LiteralPath $changelogPath) {
        $cTxt = [System.IO.File]::ReadAllText($changelogPath, [System.Text.Encoding]::UTF8)
        $hasVerSection = $cTxt -match ("(?m)^##\s+\[" + [regex]::Escape($tagVer) + "\]")
        $hasUnreleased = $cTxt -match '(?m)^##\s+\[Unreleased\]'
        if ($VerifyChangelog -and -not $hasVerSection) {
            $errors.Add("CHANGELOG.md: missing release section '## [$tagVer]' required for packaging")
        }
        elseif (-not $hasVerSection) {
            $warnings.Add("CHANGELOG.md: missing '## [$tagVer]'")
        }
        else {
            Write-Host "[OK] CHANGELOG.md contains '## [$tagVer]'"
        }

        $gitDirty = git -C $rootDir status --porcelain 2>$null
        if ($gitDirty -and -not $hasUnreleased -and -not $VerifyChangelog) {
            $warnings.Add("CHANGELOG.md: workspace has uncommitted changes but no '## [Unreleased]' section")
        }
        elseif ($hasUnreleased) {
            Write-Host "[OK] CHANGELOG.md tracks uncommitted work under '## [Unreleased]'"
        }
    }

    # 3.6 HANDOFF.md consistency
    if (Test-Path -LiteralPath $handoffPath) {
        $hTxt = [System.IO.File]::ReadAllText($handoffPath, [System.Text.Encoding]::UTF8)
        $headSha = (git -C $rootDir rev-parse --short HEAD 2>$null)
        if ($headSha) {
            $headSha = $headSha.Trim()
            if ($hTxt -notmatch [regex]::Escape($headSha)) {
                $warnings.Add("HANDOFF.md: does not reference current git HEAD ($headSha)")
            }
            else {
                Write-Host "[OK] HANDOFF.md references current git HEAD ($headSha)"
            }
        }

        $gitDirtyNow = git -C $rootDir status --porcelain 2>$null
        if ($gitDirtyNow -and ($hTxt -match '`git status`\s*干净|工作区干净')) {
            $errors.Add("HANDOFF.md: claims clean git status while workspace has uncommitted changes")
        }
        else {
            Write-Host "[OK] HANDOFF.md git status description matches workspace"
        }

        if ($hTxt -match ('GitHub Release\s*`?' + [regex]::Escape($tagVer) + '`?\s*已正式发布') -and
            $hTxt -match ('(?m)^[\s\-\*\d\.]+发布\s*`?' + [regex]::Escape($tagVer))) {
            $errors.Add("HANDOFF.md: contradictory todo still lists publishing $tagVer")
        }
        else {
            Write-Host "[OK] HANDOFF.md has no release/todo contradiction"
        }
    }

    # 3.7 Embedded font assets readiness (non-blocking warning when missing)
    $srcFontsDir = Join-Path $srcDir "Assets\Fonts"
    $regFontPath = Join-Path $srcFontsDir "HarmonyOS_Sans_SC_Regular.ttf"
    $medFontPath = Join-Path $srcFontsDir "HarmonyOS_Sans_SC_Medium.ttf"
    $licFontPath = Join-Path $srcFontsDir "LICENSE_HarmonyOS_Sans.txt"
    $fontMissing = New-Object System.Collections.Generic.List[string]
    if (-not (Test-Path -LiteralPath $regFontPath) -or (Get-Item -LiteralPath $regFontPath).Length -le 1MB) {
        $fontMissing.Add("HarmonyOS_Sans_SC_Regular.ttf (>1MB)")
    }
    if (-not (Test-Path -LiteralPath $medFontPath) -or (Get-Item -LiteralPath $medFontPath).Length -le 1MB) {
        $fontMissing.Add("HarmonyOS_Sans_SC_Medium.ttf (>1MB)")
    }
    if (-not (Test-Path -LiteralPath $licFontPath)) {
        $fontMissing.Add("LICENSE_HarmonyOS_Sans.txt")
    }
    if ($fontMissing.Count -eq 0) {
        Write-Host "[OK] Embedded font assets ready under src\Assets\Fonts\"
    }
    else {
        $warnings.Add("Embedded font assets not yet complete under src\Assets\Fonts\: " + ($fontMissing -join ", "))
    }

    foreach ($w in $warnings) {
        Write-Warning $w
    }
    if ($errors.Count -gt 0) {
        foreach ($e in $errors) {
            Write-Host "[FAIL] $e" -ForegroundColor Red
        }
        throw "Version/Docs consistency check failed with $($errors.Count) error(s)."
    }

    Write-Host "=== All version & docs checks passed ==="
}

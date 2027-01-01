# 生成与 GitHub Release 一致的便携版 zip（使用原创图标，不含游戏素材与本机状态）
param(
    [string]$Version = "1.0.0",
    [string]$OutDir = ""
)
$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $env:TEMP ("YuzuSoftRelease_" + $Version + "_" + [Guid]::NewGuid().ToString("N").Substring(0, 6))
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$pubDir = Join-Path $OutDir "publish"
$pkgName = "YuzuSoftSoundsForWindows-v$Version-win-x64"
$pkgDir = Join-Path $OutDir $pkgName

Write-Host "==> dotnet publish (win-x64, self-contained)"
dotnet publish src/YuzuSoftSoundsForWindows/YuzuSoftSoundsForWindows.csproj `
    -c Release -r win-x64 --self-contained true `
    -p:Version=$Version -p:UseOriginalIcon=true -o $pubDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

New-Item -ItemType Directory -Force -Path $pkgDir | Out-Null
Copy-Item (Join-Path $pubDir "*") -Destination $pkgDir -Recurse -Force

# 排除本机运行状态、缓存、游戏音频与单独的 ico 文件
foreach ($d in @("data", "extracted_audio", "wav_cache", "backup", "reports", "custom_sounds")) {
    $p = Join-Path $pkgDir $d
    if (Test-Path $p) { Remove-Item -Recurse -Force $p }
}
Get-ChildItem -Path $pkgDir -Recurse -File |
    Where-Object { $_.Extension -in @(".log", ".pid", ".pdb", ".ico") -or $_.Name -in @("manager_state.json", "scheme_map.json", "ui_settings.json", "daemon.logon_marker", "daemon_task.xml") } |
    Remove-Item -Force -ErrorAction SilentlyContinue

$garbroLic = Join-Path $repo "tools/GARbro/LICENSE.txt"
if (Test-Path $garbroLic) { Copy-Item $garbroLic (Join-Path $pkgDir "extractor/LICENSE.GARbro.txt") -Force }

@'
YuzuSoftSoundsForWindows 便携版
=====================================================
运行环境：Windows 10 / 11（x64）。已内置自包含 .NET 10 运行时，无需安装 .NET。
需要 Microsoft Edge WebView2 Runtime（Windows 11 默认已安装）。

首次使用：
1. 双击 YuzuSoftSoundsForWindows.exe，选择《千恋＊万花》游戏目录自动解包。
   （目录内需包含 voice.xp3、bgm.xp3、data.xp3 与 SenrenBanka.exe）
2. 进入管理界面后选择角色并点击“应用当前选择”。
3. 如需首次应用时转码，请把 ffmpeg.exe 与 ffprobe.exe 放在程序同目录，或加入系统 PATH。

本压缩包不含任何游戏音频素材，音频由你的正版游戏本地解包生成。
解包底层使用 GARbro 程序集（MIT 许可），许可见 extractor/LICENSE.GARbro.txt。
'@ | Out-File -FilePath (Join-Path $pkgDir "README-便携版.txt") -Encoding utf8

$zipPath = Join-Path $OutDir "$pkgName.zip"
Compress-Archive -Path $pkgDir -DestinationPath $zipPath -CompressionLevel Optimal
Write-Host "==> Created: $zipPath"
Get-Item $zipPath | Select-Object FullName, Length

<#
.SYNOPSIS
    NVIDIA Nsight Graphics を用いて RealTimeOcclusion ビルドの代表フレームおよびパス別 GPU 処理時間を計測するスクリプトです。

.DESCRIPTION
    Unity スタンドアロンビルド（通常リリースビルドまたは SpecProfile Development Build）を
    NVIDIA Nsight Graphics CLI（ngfx-capture.exe / ngfx.exe）経由で起動し、
    フレームキャプチャまたは GPU Trace を取得します。

    モード一覧:
      A : Graphics Capture（自動カウントダウンタイマー撮影・HUD 非表示・撮影後自動終了）[既定]
          D3D11 環境で最も安定しており、Range Profiler によるパス別 GPU 時間（PCD_Occlusion / HCD / ステレオ描画 / Homography 等）の内訳確認に最適です。
      B : Graphics Capture（手動ホットキー F11 撮影・HUD 表示）
          定常状態や特定の操作タイミングを目視確認しながら手動でフレームをキャプチャします。
      C : GPU Trace Profiler（自動トレース＆自動エクスポート）
          ngfx.exe の GPU Trace Profiler を使用します（※ D3D12 / Vulkan 向け。Unity の既定 D3D11 では非対応または制限がある点に注意してください）。

.PARAMETER Mode
    実行モードを指定します（A, B, C）。省略した場合は対話形式で選択します（既定は A）。

.PARAMETER DelaySec
    自動キャプチャ（Mode A）およびトレース開始（Mode C）までの待機秒数です（既定: 10 秒）。
    RealSense / SRDisplay / Simulation 初期化が安定するまでの時間を指定してください。

.PARAMETER FrameCount
    キャプチャまたはトレースする連続フレーム数です（1〜600、既定: 1）。

.PARAMETER ExePath
    計測対象の実行ファイルパスを明示指定します。省略時は Builds\RealTimeOcclusionDemo.exe を使用します。

.PARAMETER UseSpecDevBuild
    Builds\SpecProfile\RealTimeOcclusionSpec.exe（Development Build）を対象にする場合に指定します。

.PARAMETER AppArgs
    実行ファイルへ渡す起動引数配列です（既定: @("-spec-mode")）。

.PARAMETER OpenInUi
    計測完了後、生成されたキャプチャファイルを Nsight Graphics UI（ngfx-ui.exe）で自動的に開きます。

.EXAMPLE
    .\Tools\ProfileWithNsightGraphics.ps1 -Mode A -DelaySec 10
    自動タイマーで 10 秒待機後に 1 フレームをキャプチャし、終了後に結果を保存します。

.EXAMPLE
    .\Tools\ProfileWithNsightGraphics.ps1 -Mode A -UseSpecDevBuild -OpenInUi
    SpecProfile の Development Build を自動キャプチャし、完了後に Nsight Graphics UI を開きます。

.EXAMPLE
    .\Tools\ProfileWithNsightGraphics.ps1 -Mode B
    HUD を表示した状態で起動し、F11 キーで任意のタイミングのフレームをキャプチャします。

.EXAMPLE
    .\Tools\ProfileWithNsightGraphics.ps1 -Mode C -DelaySec 10 -FrameCount 5
    GPU Trace Profiler で 10 秒待機後に 5 フレームのトレースおよび自動エクスポートを実行します。
#>
[CmdletBinding()]
param(
    [ValidateSet("A", "B", "C", "a", "b", "c")]
    [string]$Mode,

    [int]$DelaySec = 10,
    [int]$FrameCount = 1,
    [string]$ExePath,
    [switch]$UseSpecDevBuild,
    [string[]]$AppArgs = @("-spec-mode"),
    [switch]$OpenInUi
)

$ErrorActionPreference = "Stop"

$ProjectDir = Split-Path -Parent $PSScriptRoot
$CaptureRootDir = Join-Path $ProjectDir "Builds\NsightGraphicsCaptures"

function Find-NsightGraphicsBinDir {
    $baseDir = "C:\Program Files\NVIDIA Corporation"
    if (-not (Test-Path $baseDir)) {
        return $null
    }

    $candidates = Get-ChildItem -Path $baseDir -Directory -Filter "Nsight Graphics *" -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending

    foreach ($dir in $candidates) {
        $binDir = Join-Path $dir.FullName "host\windows-desktop-nomad-x64"
        $capExe = Join-Path $binDir "ngfx-capture.exe"
        $cliExe = Join-Path $binDir "ngfx.exe"
        if ((Test-Path $capExe) -and (Test-Path $cliExe)) {
            return $binDir
        }
    }

    return $null
}

# 1. Nsight Graphics バイナリ検出
$NsightBinDir = Find-NsightGraphicsBinDir
if (-not $NsightBinDir) {
    Write-Error "NVIDIA Nsight Graphics (ngfx-capture.exe / ngfx.exe) が見つかりませんでした。'C:\Program Files\NVIDIA Corporation\Nsight Graphics *' のインストール状態を確認してください。"
    exit 1
}

$NgfxCaptureExe = Join-Path $NsightBinDir "ngfx-capture.exe"
$NgfxCliExe = Join-Path $NsightBinDir "ngfx.exe"
$NgfxUiExe = Join-Path $NsightBinDir "ngfx-ui.exe"

Write-Host "=== RealTimeOcclusion Nsight Graphics プロファイリング ===" -ForegroundColor Cyan
Write-Host "Nsight Graphics: $NsightBinDir"

# 2. パラメータ妥当性チェック
if ($DelaySec -lt 1) {
    Write-Error "DelaySec は 1 以上の整数を指定してください（現在: $DelaySec）。"
    exit 1
}

if ($FrameCount -lt 1 -or $FrameCount -gt 600) {
    Write-Error "FrameCount は 1〜600 の範囲で指定してください（現在: $FrameCount）。"
    exit 1
}

# 3. 実行ファイルの解決
if ([string]::IsNullOrWhiteSpace($ExePath)) {
    if ($UseSpecDevBuild) {
        $ExePath = Join-Path $ProjectDir "Builds\SpecProfile\RealTimeOcclusionSpec.exe"
    }
    else {
        $ExePath = Join-Path $ProjectDir "Builds\RealTimeOcclusionDemo.exe"
    }
}

if (-not (Test-Path $ExePath)) {
    Write-Error "対象実行ファイルが見つかりません: $ExePath`nBuilds\RealTimeOcclusionDemo.exe をビルドするか、-UseSpecDevBuild または -ExePath でパスを指定してください。"
    exit 1
}

$ExePath = (Resolve-Path $ExePath).Path
$WorkingDir = Split-Path -Parent $ExePath
Write-Host "対象 EXE: $ExePath"
Write-Host "起動引数: $($AppArgs -join ' ')"

# 4. モード選択（未指定時は対話入力、Enter で既定 A）
if ([string]::IsNullOrWhiteSpace($Mode)) {
    Write-Host ""
    Write-Host "実行モードを選択してください:" -ForegroundColor Yellow
    Write-Host "  [A] Graphics Capture - 自動タイマー撮影 (${DelaySec}秒後 / HUD 非表示 / 撮影後自動終了) [既定・推奨]"
    Write-Host "  [B] Graphics Capture - 手動ホットキー撮影 (HUD 表示 / F11 キーで任意撮影)"
    Write-Host "  [C] GPU Trace Profiler - 自動トレース＆自動エクスポート (※主に D3D12/Vulkan 向け)"
    $inputMode = Read-Host "モードを入力してください [A/B/C] (Enter = A)"
    if ([string]::IsNullOrWhiteSpace($inputMode)) {
        $Mode = "A"
    }
    else {
        $Mode = $inputMode.Trim().ToUpperInvariant()
    }
}
else {
    $Mode = $Mode.ToUpperInvariant()
}

if ($Mode -notin @("A", "B", "C")) {
    Write-Error "無効なモードです: $Mode（A, B, C のいずれかを指定してください）。"
    exit 1
}

# 5. 管理者権限チェック
$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
$isAdmin = $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    if ($Mode -eq "C") {
        Write-Warning "管理者権限で実行されていません。GPU Trace Profiler のハードウェアカウンタ取得は管理者権限が必要になる場合があります。"
    }
    else {
        Write-Host "[Info] 非管理者権限で実行中です（Graphics Capture は通常権限で動作します）。" -ForegroundColor DarkGray
    }
}

# 6. 競合プロセス確認（RealTimeOcclusion* / chrome）
$runningApp = Get-Process -Name "RealTimeOcclusion*" -ErrorAction SilentlyContinue
if ($runningApp) {
    $procNames = ($runningApp | ForEach-Object { "$($_.ProcessName) (PID: $($_.Id))" }) -join ", "
    Write-Error "既に実行中の RealTimeOcclusion プロセスがあります: $procNames`nRealSense / SRDisplay 競合や二重起動を防ぐため、終了してから再実行してください。"
    exit 1
}

$runningChrome = Get-Process -Name "chrome" -ErrorAction SilentlyContinue
if ($runningChrome) {
    Write-Warning "Chrome (chrome.exe) が起動中です。GPU 負荷の混入や外部ディスプレイ競合を避けるため、計測前に閉じることを推奨します。"
}

# 7. 出力ディレクトリ準備
if (-not (Test-Path $CaptureRootDir)) {
    New-Item -ItemType Directory -Path $CaptureRootDir -Force | Out-Null
}

$timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$runSubDirName = "capture_${Mode}_${timestamp}"
$RunOutputDir = Join-Path $CaptureRootDir $runSubDirName
New-Item -ItemType Directory -Path $RunOutputDir -Force | Out-Null

Write-Host "出力先ディレクトリ: $RunOutputDir"
Write-Host ""

# 8. モード別実行
$exitCode = 0
switch ($Mode) {
    "A" {
        $delayMs = $DelaySec * 1000
        $captureFileBase = "frame_${timestamp}"
        Write-Host "[Mode A] Graphics Capture（自動タイマー）を開始します..." -ForegroundColor Green
        Write-Host "  - ${DelaySec} 秒後 (${delayMs} ms) に $FrameCount フレームをキャプチャして自動終了します。"

        $cmdArgs = @(
            "--exe", $ExePath,
            "--working-dir", $WorkingDir,
            "--output-dir", $RunOutputDir,
            "--output-file", $captureFileBase,
            "--frame-count", "$FrameCount",
            "--capture-countdown-timer", "$delayMs",
            "--no-hud",
            "--terminate-after-capture",
            "--delimiter-present"
        )
        if ($AppArgs -and $AppArgs.Count -gt 0) {
            $cmdArgs += "--args"
            $cmdArgs += $AppArgs
        }

        & $NgfxCaptureExe @cmdArgs
        $exitCode = $LASTEXITCODE
    }
    "B" {
        $captureFileBase = "frame_${timestamp}"
        Write-Host "[Mode B] Graphics Capture（手動ホットキー F11）を開始します..." -ForegroundColor Green
        Write-Host "  - ウィンドウ右/左上 HUD を確認し、撮影したいタイミングで [F11] キーを押してください（$FrameCount フレーム取得）。"
        Write-Host "  - 撮影完了後、アプリウィンドウを閉じて（Alt+F4 等）スクリプトを完了させてください。"

        $cmdArgs = @(
            "--exe", $ExePath,
            "--working-dir", $WorkingDir,
            "--output-dir", $RunOutputDir,
            "--output-file", $captureFileBase,
            "--frame-count", "$FrameCount",
            "--capture-hotkey",
            "--delimiter-present"
        )
        if ($AppArgs -and $AppArgs.Count -gt 0) {
            $cmdArgs += "--args"
            $cmdArgs += $AppArgs
        }

        & $NgfxCaptureExe @cmdArgs
        $exitCode = $LASTEXITCODE
    }
    "C" {
        $delayMs = $DelaySec * 1000
        Write-Host "[Mode C] GPU Trace Profiler（自動トレース＆エクスポート）を開始します..." -ForegroundColor Green
        Write-Warning "Unity Windows ビルド既定の Direct3D 11 バックエンドでは、GPU Trace Profiler が非対応または制限される場合があります。D3D11 でパス別 GPU 時間を確認する場合は Mode A または Mode B を推奨します。"
        Write-Host "  - ${DelaySec} 秒後 (${delayMs} ms) に $FrameCount フレームをトレースします。"

        $cmdArgs = @(
            "--activity", "GPU Trace Profiler",
            "--platform", "Windows (x86_64)",
            "--output-dir", $RunOutputDir,
            "--exe", $ExePath,
            "--dir", $WorkingDir,
            "--start-after-ms", "$delayMs",
            "--limit-to-frames", "$FrameCount",
            "--time-every-action",
            "--auto-export"
        )
        if ($AppArgs -and $AppArgs.Count -gt 0) {
            $cmdArgs += "--args"
            $cmdArgs += ($AppArgs -join " ")
        }

        & $NgfxCliExe @cmdArgs
        $exitCode = $LASTEXITCODE
    }
}

Write-Host ""
if ($exitCode -ne 0) {
    Write-Warning "Nsight Graphics CLI が終了コード $exitCode で終了しました。"
}
else {
    Write-Host "キャプチャ処理が完了しました。" -ForegroundColor Cyan
}

# 9. 生成ファイルの一覧表示と解析案内
$generatedFiles = Get-ChildItem -Path $RunOutputDir -Recurse -File -ErrorAction SilentlyContinue
if ($generatedFiles -and $generatedFiles.Count -gt 0) {
    Write-Host "生成されたファイル:" -ForegroundColor Green
    foreach ($f in $generatedFiles) {
        $sizeMB = [Math]::Round($f.Length / 1MB, 2)
        Write-Host "  - $($f.FullName) (${sizeMB} MB)"
    }
}
else {
    Write-Warning "出力先ディレクトリにファイルが見つかりませんでした: $RunOutputDir"
}

Write-Host ""
Write-Host "=== 次の手順（パス別 GPU 時間・Range Profiler 解析） ===" -ForegroundColor Yellow
Write-Host "1. Nsight Graphics UI（ngfx-ui.exe）で生成されたキャプチャを開きます。"
Write-Host "2. [Frame Debugger] または [Range Profiler] を開き、GPU パスごとの処理時間を確認します。"
Write-Host "   - 確認対象例: PCD_Occlusion (Compute), HCD 関連パス, ステレオ左右目描画, Homography"
Write-Host "3. 論文用の数値集計には、Range Profiler 画面の [Export] ボタン等から CSV 出力が可能です。"
if ($Mode -eq "A" -or $Mode -eq "B") {
    Write-Host "   ※ D3D11 で個々のパス内訳を見る場合は Frame Debugger / Range Profiler を使用してください。"
}

# 10. -OpenInUi 指定時の UI 起動
if ($OpenInUi) {
    if (-not (Test-Path $NgfxUiExe)) {
        Write-Warning "ngfx-ui.exe が見つからないため、UI を起動できませんでした: $NgfxUiExe"
    }
    else {
        $targetFile = $generatedFiles |
            Where-Object { $_.Extension -in @(".ngfx-capture", ".nvdbg", ".nvt", ".ngfx-proj") } |
            Select-Object -First 1
        if (-not $targetFile) {
            $targetFile = $generatedFiles | Select-Object -First 1
        }

        if ($targetFile) {
            Write-Host "Nsight Graphics UI を起動します: $($targetFile.FullName)" -ForegroundColor Cyan
            Start-Process -FilePath $NgfxUiExe -ArgumentList @("`"$($targetFile.FullName)`"")
        }
        else {
            Write-Host "Nsight Graphics UI を起動します..." -ForegroundColor Cyan
            Start-Process -FilePath $NgfxUiExe
        }
    }
}

exit $exitCode


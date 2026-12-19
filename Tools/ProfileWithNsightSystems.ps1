<#
.SYNOPSIS
    NVIDIA Nsight Systems を用いて RealTimeOcclusionDemo.exe の長時間フレーム・GPU/CPU 計測を行うスクリプトです。

.DESCRIPTION
    パターン A（GPU + フレーム時間特化・最軽量）とパターン B（GPU + CPU 同時計測・軽量）を切り替えて実行できます。
    引数を省略して実行した場合は、対話形式でモードを選択できます。

.EXAMPLE
    .\Tools\ProfileWithNsightSystems.ps1
    .\Tools\ProfileWithNsightSystems.ps1 -Mode A -DurationSec 10
    .\Tools\ProfileWithNsightSystems.ps1 -Mode B -DelaySec 10 -DurationSec 10 -ExportSqlite
#>
[CmdletBinding()]
param(
    [ValidateSet("A", "B", "a", "b")]
    [string]$Mode,

    [int]$DelaySec = 10,
    [int]$DurationSec = 10,
    [int]$MetricsHz = 2000,
    [string]$GpuMetricsSet = "ad10x-gfxt",
    [string]$ExePath,
    [string[]]$AppArgs = @("-spec-mode"),
    [switch]$ExportSqlite
)

$ErrorActionPreference = "Stop"

# プロジェクトルート解決
$ProjectDir = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ExePath)) {
    $ExePath = Join-Path $ProjectDir "Builds\RealTimeOcclusionDemo.exe"
}

if (-not (Test-Path -LiteralPath $ExePath)) {
    Write-Host "[ERROR] 実行ファイルが見つかりません: $ExePath" -ForegroundColor Red
    Write-Host "先に Unity から Win64 ビルドを実行してください。" -ForegroundColor Yellow
    exit 1
}

# nsys.exe の自動検出（最新版を優先）
$NsysExe = $null
$nsysCandidates = Get-ChildItem -Path "C:\Program Files\NVIDIA Corporation" -Filter "nsys.exe" -Recurse -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -like "*\target-windows-x64\nsys.exe" } |
    Sort-Object FullName -Descending

if ($nsysCandidates) {
    $NsysExe = $nsysCandidates[0].FullName
} else {
    $cmd = Get-Command "nsys.exe" -ErrorAction SilentlyContinue
    if ($cmd) {
        $NsysExe = $cmd.Source
    }
}

if ([string]::IsNullOrWhiteSpace($NsysExe) -or -not (Test-Path -LiteralPath $NsysExe)) {
    Write-Host "[ERROR] nsys.exe が見つかりません。NVIDIA Nsight Systems をインストールしてください。" -ForegroundColor Red
    exit 1
}

# 管理者権限チェック（GPU Metrics / WDDM 取得には管理者権限を推奨）
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
$isAdmin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host "[WARN] 管理者権限で実行されていません。GPU Metrics / WDDM の一部イベントが取得できない場合があります。" -ForegroundColor Yellow
}

# モード未指定時は対話選択
if ([string]::IsNullOrWhiteSpace($Mode)) {
    Write-Host ""
    Write-Host "=== Nsight Systems 計測モード選択 ===" -ForegroundColor Cyan
    Write-Host "  [A] GPU + フレーム時間特化（最軽量・長時間計測向け）"
    Write-Host "      --trace=dx11,dx11-annotations,wddm / GPU Metrics ($GpuMetricsSet @ ${MetricsHz}Hz) / CPUサンプリングOFF"
    Write-Host "  [B] GPU + CPU 同時計測（軽量）"
    Write-Host "      パターンA + --sample=process-tree --cpuctxsw=process-tree --backtrace=none"
    Write-Host ""
    $inputMode = Read-Host "モードを入力してください (A / B, 既定: A)"
    if ([string]::IsNullOrWhiteSpace($inputMode)) {
        $Mode = "A"
    } else {
        $Mode = $inputMode.Trim().ToUpperInvariant()
    }
} else {
    $Mode = $Mode.ToUpperInvariant()
}

if ($Mode -ne "A" -and $Mode -ne "B") {
    Write-Host "[ERROR] 無効なモードです: $Mode （A または B を指定してください）" -ForegroundColor Red
    exit 1
}

# 競合プロセス・GPU負荷プロセスの事前確認
$existingDemo = Get-Process -Name "RealTimeOcclusion*" -ErrorAction SilentlyContinue
if ($existingDemo) {
    Write-Host "[WARN] 既に RealTimeOcclusion* プロセスが起動中です。SRDisplay 競合を防ぐため終了してから実行してください。" -ForegroundColor Yellow
    $existingDemo | Select-Object Name, Id | Format-Table -AutoSize
    exit 1
}

$chromeProcs = Get-Process -Name "chrome" -ErrorAction SilentlyContinue
if ($chromeProcs) {
    Write-Host "[INFO] chrome.exe が起動中です（GPU 負荷ノイズを減らす場合は事前に閉じてください）。" -ForegroundColor DarkYellow
}

# 出力先ディレクトリとファイル名
$OutDir = Join-Path $ProjectDir "Builds\NsightCaptures"
if (-not (Test-Path -LiteralPath $OutDir)) {
    New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
}
$timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$OutBase = Join-Path $OutDir ("nsys_{0}_{1}" -f $Mode, $timestamp)

# nsys 引数組み立て
$nsysArgs = @(
    "profile",
    "--trace=dx11,dx11-annotations,wddm",
    "--wddm-memory-trace=false",
    "--gpu-metrics-devices=all",
    "--gpu-metrics-set=$GpuMetricsSet",
    "--gpu-metrics-frequency=$MetricsHz",
    "--gpuctxsw=false",
    "--delay=$DelaySec",
    "--duration=$DurationSec",
    "--force-overwrite=true",
    "--output=$OutBase"
)

if ($Mode -eq "A") {
    $nsysArgs += @(
        "--sample=none",
        "--cpuctxsw=none"
    )
} else {
    $nsysArgs += @(
        "--sample=process-tree",
        "--cpuctxsw=process-tree",
        "--backtrace=none"
    )
}

$nsysArgs += $ExePath
if ($AppArgs -and $AppArgs.Count -gt 0) {
    $nsysArgs += $AppArgs
}

Write-Host ""
Write-Host "=== 計測開始 (Pattern $Mode) ===" -ForegroundColor Green
Write-Host "  nsys       : $NsysExe"
Write-Host "  Target     : $ExePath $($AppArgs -join ' ')"
Write-Host "  Delay/Dur  : ${DelaySec}s delay -> ${DurationSec}s capture"
Write-Host "  GPU Metrics: $GpuMetricsSet @ ${MetricsHz}Hz"
Write-Host "  Output     : $OutBase.nsys-rep"
Write-Host ""

& $NsysExe @nsysArgs
$exitCode = $LASTEXITCODE
if ($exitCode -ne 0) {
    Write-Host "[ERROR] nsys profile が終了コード $exitCode で失敗しました。" -ForegroundColor Red
    exit $exitCode
}

$repPath = "$OutBase.nsys-rep"
Write-Host ""
Write-Host "[OK] 計測完了: $repPath" -ForegroundColor Green

if ($ExportSqlite -and (Test-Path -LiteralPath $repPath)) {
    $sqlitePath = "$OutBase.sqlite"
    Write-Host "[INFO] SQLite へエクスポート中: $sqlitePath" -ForegroundColor Cyan
    & $NsysExe export --type=sqlite --force-overwrite=true --output="$sqlitePath" "$repPath"
    if ($LASTEXITCODE -eq 0) {
        Write-Host "[OK] SQLite エクスポート完了: $sqlitePath" -ForegroundColor Green
    } else {
        Write-Host "[WARN] SQLite エクスポートに失敗しました (ExitCode: $LASTEXITCODE)" -ForegroundColor Yellow
    }
}


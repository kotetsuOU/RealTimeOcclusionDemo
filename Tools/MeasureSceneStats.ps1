<#
.SYNOPSIS
    RealTimeOcclusion ビルドを実行し、手の 3D 点数および仮想オブジェクト画素数の平均・中央値等を自動集計するスクリプトです。

.DESCRIPTION
    Unity スタンドアロンビルドを Nsight Systems（10秒待機・10秒間連続計測）と同等の待機・計測時間条件で起動し、
    オクルージョンパイプライン内の GPU カウンターから以下を全フレーム・全眼パス計測して集計します:
      - 手の 3D 点群数 (HandPointCount)
      - 投影前の仮想オブジェクト全画素数 (VirtualPixelsPreProj)
      - 投影後の判定対象仮想オブジェクト画素数 P_virt (EvalVirtualPixels)
      - 実測点群画素数 P_meas (ProjectedHandPixels / 演算スキップ対象)
      - 点群による直接置換画素数 (DirectHandOverlapPixels)
      - 背景画素数 P_bg (BackgroundPixels)

    計測完了後、サマリーテキストおよび CSV を Builds\PCDStats\stats_<Timestamp>\ に保存し、
    ターミナルへ結果を直接表示します。

.PARAMETER DelaySec
    アプリ起動後から統計計測を開始するまでのウォームアップ待機秒数です（既定: 10 秒）。

.PARAMETER DurationSec
    定常状態での連続計測秒数です（既定: 10 秒）。

.PARAMETER ExePath
    計測対象の実行ファイルパスを明示指定します。省略時は Builds\RealTimeOcclusionDemo.exe を使用します。

.PARAMETER UseSpecDevBuild
    Builds\SpecProfile\RealTimeOcclusionSpec.exe（Development Build）を対象にする場合に指定します。

.PARAMETER AppArgs
    実行ファイルへ渡す基本起動引数配列です（既定: @("-spec-mode")）。

.PARAMETER NoQuit
    指定した場合、計測完了後にアプリケーションを自動終了せず開いたままにします。

.EXAMPLE
    .\Tools\MeasureSceneStats.ps1
    10秒待機後に10秒間シーン統計を計測し、平均・中央値レポートを表示して終了します。

.EXAMPLE
    .\Tools\MeasureSceneStats.ps1 -DelaySec 10 -DurationSec 10 -UseSpecDevBuild
    SpecProfile の Development Build を対象に計測します。

.EXAMPLE
    .\Tools\MeasureSceneStats.ps1 -NoQuit
    計測終了後もアプリを閉じずに継続表示します。
#>
[CmdletBinding()]
param(
    [int]$DelaySec = 10,
    [int]$DurationSec = 10,
    [string]$ExePath,
    [switch]$UseSpecDevBuild,
    [string[]]$AppArgs = @("-spec-mode"),
    [switch]$NoQuit
)

$ErrorActionPreference = "Stop"

$ProjectDir = Split-Path -Parent $PSScriptRoot
$StatsRootDir = Join-Path $ProjectDir "Builds\PCDStats"

if ($DelaySec -lt 0) {
    Write-Error "DelaySec は 0 以上の整数を指定してください（現在: $DelaySec）。"
    exit 1
}

if ($DurationSec -lt 1) {
    Write-Error "DurationSec は 1 以上の整数を指定してください（現在: $DurationSec）。"
    exit 1
}

# 1. 実行ファイルの解決
if ([string]::IsNullOrWhiteSpace($ExePath)) {
    if ($UseSpecDevBuild) {
        $ExePath = Join-Path $ProjectDir "Builds\SpecProfile\RealTimeOcclusionSpec.exe"
    }
    else {
        $ExePath = Join-Path $ProjectDir "Builds\RealTimeOcclusionDemo.exe"
    }
}

if (-not (Test-Path -LiteralPath $ExePath)) {
    Write-Error "対象実行ファイルが見つかりません: $ExePath`nBuilds\RealTimeOcclusionDemo.exe をビルドするか、-UseSpecDevBuild または -ExePath でパスを指定してください。"
    exit 1
}

$ExePath = (Resolve-Path -LiteralPath $ExePath).Path
$WorkingDir = Split-Path -Parent $ExePath

# 2. 競合プロセス確認（RealTimeOcclusion* / chrome）
$runningApp = Get-Process -Name "RealTimeOcclusion*" -ErrorAction SilentlyContinue
if ($runningApp) {
    $procNames = ($runningApp | ForEach-Object { "$($_.ProcessName) (PID: $($_.Id))" }) -join ", "
    Write-Error "既に実行中の RealTimeOcclusion プロセスがあります: $procNames`nSRDisplay / RealSense 競合を防ぐため、終了してから再実行してください。"
    exit 1
}

$runningChrome = Get-Process -Name "chrome" -ErrorAction SilentlyContinue
if ($runningChrome) {
    Write-Warning "chrome.exe が起動中です。GPU 負荷ノイズや表示競合を避けるため、計測前に閉じることを推奨します。"
}

# 3. 出力先ディレクトリ準備
if (-not (Test-Path -LiteralPath $StatsRootDir)) {
    New-Item -ItemType Directory -Path $StatsRootDir -Force | Out-Null
}

$timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$RunOutputDir = Join-Path $StatsRootDir "stats_${timestamp}"
New-Item -ItemType Directory -Path $RunOutputDir -Force | Out-Null

# 4. 起動引数の組み立て
$invCulture = [System.Globalization.CultureInfo]::InvariantCulture
$launchTokens = New-Object System.Collections.Generic.List[string]
if ($AppArgs) {
    foreach ($a in $AppArgs) {
        if (-not [string]::IsNullOrWhiteSpace($a)) {
            $launchTokens.Add($a)
        }
    }
}
$launchTokens.Add("-pcd-stats")
$launchTokens.Add("-pcd-stats-delay")
$launchTokens.Add($DelaySec.ToString($invCulture))
$launchTokens.Add("-pcd-stats-duration")
$launchTokens.Add($DurationSec.ToString($invCulture))
$launchTokens.Add("-pcd-stats-out")
$launchTokens.Add($RunOutputDir)
if (-not $NoQuit) {
    $launchTokens.Add("-pcd-stats-quit")
}

$formattedArgs = ($launchTokens | ForEach-Object {
    if ($_ -match '\s') { '"' + $_ + '"' } else { $_ }
}) -join ' '

Write-Host "=== RealTimeOcclusion シーン統計計測 ===" -ForegroundColor Cyan
Write-Host "対象 EXE     : $ExePath"
Write-Host "待機 / 計測  : ${DelaySec} 秒 / ${DurationSec} 秒"
Write-Host "出力先       : $RunOutputDir"
Write-Host "起動引数     : $formattedArgs"
Write-Host ""
if ($NoQuit) {
    Write-Host "[Info] -NoQuit が指定されているため、計測後はアプリを手動で閉じてから結果表示へ進みます。" -ForegroundColor Yellow
}
Write-Host "アプリを起動して統計を収集しています..." -ForegroundColor Green

$proc = Start-Process -FilePath $ExePath -ArgumentList $formattedArgs -WorkingDirectory $WorkingDir -Wait -PassThru
Write-Host ""
Write-Host "プロセス終了コード: $($proc.ExitCode)"

# 5. 結果ファイル確認とレポート出力
$summaryTxt = Get-ChildItem -Path $RunOutputDir -Filter "pcd_stats_summary_*.txt" -File -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1

if ($summaryTxt) {
    Write-Host ""
    [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
    Get-Content -LiteralPath $summaryTxt.FullName -Encoding UTF8 | Write-Output
    Write-Host ""
    Write-Host "生成されたファイル一覧:" -ForegroundColor Green
    Get-ChildItem -Path $RunOutputDir -File | Sort-Object Name | ForEach-Object {
        Write-Host "  - $($_.FullName)"
    }
}
else {
    Write-Warning "サマリーテキスト (pcd_stats_summary_*.txt) が生成されませんでした。`n本機能を含めてビルド（Build / SpecBuild）が再実行されているか、対象シーンでオクルージョンパスが動作しているか確認してください。"
    exit 1
}

exit $proc.ExitCode


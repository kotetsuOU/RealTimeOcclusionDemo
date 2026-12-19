<#
.SYNOPSIS
    RenderDoc を用いて D3D11 ビルドの自動フレームキャプチャおよびパス/カーネル別 GPU 時間の CSV/TXT 自動抽出を行うスクリプトです。

.DESCRIPTION
    Direct3D 11 で動作する RealTimeOcclusion ビルドを renderdoccmd capture 経由で起動し、
    指定時間待機後に自動で F12 キー送信（SendInput）を行って複数枚の .rdc キャプチャを取得、
    アプリを自動終了して EventGPUDuration（GPU パス/カーネル別実行時間）を CSV / TXT へ出力します。
    リモートデスクトップ等で F12 キーが届かない環境でも全自動で計測できます。

    Action 一覧:
      Capture          : ビルドを起動し、DelaySec 待機後に自動で F12 を CaptureCount 回送信して .rdc を取得します。[既定]
                         -ManualCapture を付けると従来の手動 F12 撮影になります。
                         -AutoExport を併用すると、撮影終了後に自動で CSV/TXT 抽出まで実行します。
      Analyze          : 取得済みの .rdc（フォルダまたはファイル）からパス別 GPU 時間 CSV/TXT を抽出します。
      InstallExtension : QRenderDoc 用の自動抽出拡張機能 (RTO GPU Timing Exporter) を %APPDATA%\qrenderdoc\extensions に配置します。

.PARAMETER Action
    実行する処理を指定します（Capture, Analyze, InstallExtension。既定: Capture）。

.PARAMETER ExePath
    計測対象の実行ファイルパスを指定します。省略時は Builds\RealTimeOcclusionDemo.exe を使用します。

.PARAMETER UseSpecDevBuild
    Builds\SpecProfile\RealTimeOcclusionSpec.exe（Development Build）を対象にする場合に指定します。

.PARAMETER AppArgs
    実行ファイルへ渡す起動引数配列です（既定: @("-spec-mode")）。

.PARAMETER CapturePath
    Action=Analyze 時に解析対象の .rdc ファイルまたはディレクトリを指定します。省略時は最新の Builds\RenderDocCaptures\rdoc_* を自動選択します。

.PARAMETER DelaySec
    アプリ起動後から自動キャプチャ開始までの定常状態待機秒数です（既定: 10 秒）。

.PARAMETER CaptureCount
    自動キャプチャで取得するフレーム（.rdc）の枚数です（既定: 10 枚）。

.PARAMETER CaptureIntervalMs
    自動キャプチャ間の待機時間（ミリ秒）です（既定: 1000 ms）。

.PARAMETER ManualCapture
    指定した場合、自動 F12 送信と自動終了を行わず、手動で F12 撮影＋終了するモードになります。

.PARAMETER OpenInUi
    Capture 完了後に取得した先頭 .rdc を qrenderdoc.exe で開きます（-AutoExport 未指定時）。

.PARAMETER AutoExport
    Capture 完了後に自動でパス別 GPU 時間（CSV/TXT）の抽出を実行します。

.EXAMPLE
    .\Tools\ProfileWithRenderDoc.ps1 -AutoExport
    10秒待機後に自動で F12 を 10 回送信して 10 フレーム取得し、自動終了後に CSV とレポート TXT を生成します。

.EXAMPLE
    .\Tools\ProfileWithRenderDoc.ps1 -CaptureCount 15 -AutoExport
    10秒待機後に自動で 15 フレーム取得し、CSV とレポート TXT を生成します。

.EXAMPLE
    .\Tools\ProfileWithRenderDoc.ps1 -ManualCapture -AutoExport
    手動で F12 撮影・手動終了した後に CSV / TXT を抽出します。

.EXAMPLE
    .\Tools\ProfileWithRenderDoc.ps1 -Action Analyze -CapturePath .\Builds\RenderDocCaptures\rdoc_20261218_160000
    保存済み .rdc フォルダを再解析してパス別 GPU 時間 CSV/TXT を生成します。
#>
[CmdletBinding()]
param(
    [ValidateSet("Capture", "Analyze", "InstallExtension")]
    [string]$Action = "Capture",

    [string]$ExePath,
    [switch]$UseSpecDevBuild,
    [string[]]$AppArgs = @("-spec-mode"),
    [string]$CapturePath,
    [int]$DelaySec = 10,
    [int]$CaptureCount = 10,
    [int]$CaptureIntervalMs = 1000,
    [switch]$ManualCapture,
    [switch]$OpenInUi,
    [switch]$AutoExport
)

$ErrorActionPreference = "Stop"

$ProjectDir = Split-Path -Parent $PSScriptRoot
$CaptureRootDir = Join-Path $ProjectDir "Builds\RenderDocCaptures"
$ExporterScriptPath = Join-Path $ProjectDir "Tools\ExportRenderDocTimings.py"
$RepoExtensionDir = Join-Path $ProjectDir "Tools\RenderDocExtension\rto_timing_exporter"
$InstalledExtensionDir = Join-Path $env:APPDATA "qrenderdoc\extensions\rto_timing_exporter"

function Ensure-AutoKeyHelper {
    if (-not ("RtoRenderDocAutoKey" -as [type])) {
        $csharp = @"
using System;
using System.Runtime.InteropServices;
using System.Threading;

public static class RtoRenderDocAutoKey
{
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const int SW_RESTORE = 9;
    private const uint ASFW_ANY = 0xFFFFFFFF;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    public static IntPtr FindProcessTopWindow(uint targetPid)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hWnd, lParam) =>
        {
            uint pid;
            GetWindowThreadProcessId(hWnd, out pid);
            if (pid == targetPid && IsWindowVisible(hWnd))
            {
                found = hWnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static uint GetForegroundPid()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return 0;
        uint pid;
        GetWindowThreadProcessId(fg, out pid);
        return pid;
    }

    public static bool FocusWindow(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return false;
        AllowSetForegroundWindow(ASFW_ANY);

        IntPtr fg = GetForegroundWindow();
        uint dummy;
        uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out dummy) : 0;
        uint curThread = GetCurrentThreadId();
        bool attached = false;

        try
        {
            if (fgThread != 0 && fgThread != curThread)
            {
                attached = AttachThreadInput(curThread, fgThread, true);
            }
            if (IsIconic(hWnd))
            {
                ShowWindow(hWnd, SW_RESTORE);
            }
            BringWindowToTop(hWnd);
            return SetForegroundWindow(hWnd);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(curThread, fgThread, false);
            }
        }
    }

    public static void PressKey(byte vk, int holdMs, bool extendedKey)
    {
        ushort scan = (ushort)MapVirtualKey(vk, 0);
        uint baseFlags = extendedKey ? KEYEVENTF_EXTENDEDKEY : 0u;

        INPUT[] down = new INPUT[1];
        down[0].type = INPUT_KEYBOARD;
        down[0].U.ki.wVk = vk;
        down[0].U.ki.wScan = scan;
        down[0].U.ki.dwFlags = baseFlags;

        SendInput(1, down, Marshal.SizeOf(typeof(INPUT)));
        if (holdMs > 0)
        {
            Thread.Sleep(holdMs);
        }

        INPUT[] up = new INPUT[1];
        up[0].type = INPUT_KEYBOARD;
        up[0].U.ki.wVk = vk;
        up[0].U.ki.wScan = scan;
        up[0].U.ki.dwFlags = baseFlags | KEYEVENTF_KEYUP;

        SendInput(1, up, Marshal.SizeOf(typeof(INPUT)));
    }
}
"@
        Add-Type -TypeDefinition $csharp -Language CSharp
    }
}

function Find-RenderDocDir {
    $candidates = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($env:RENDERDOC_DIR)) {
        $candidates.Add($env:RENDERDOC_DIR)
    }
    $candidates.Add("C:\Program Files\RenderDoc")
    $candidates.Add("C:\Program Files (x86)\RenderDoc")

    foreach ($dir in $candidates) {
        if ((Test-Path -LiteralPath (Join-Path $dir "renderdoccmd.exe")) -and
            (Test-Path -LiteralPath (Join-Path $dir "qrenderdoc.exe"))) {
            return $dir
        }
    }

    $cmd = Get-Command "renderdoccmd.exe" -ErrorAction SilentlyContinue
    if ($cmd) {
        return (Split-Path -Parent $cmd.Source)
    }
    return $null
}

function Wait-FileReady {
    param([Parameter(Mandatory = $true)][string]$FilePath)
    $prevLen = -1L
    $stableCount = 0
    for ($k = 0; $k -lt 40; $k++) {
        Start-Sleep -Milliseconds 250
        if (Test-Path -LiteralPath $FilePath) {
            $len = (Get-Item -LiteralPath $FilePath).Length
            if ($len -gt 0 -and $len -eq $prevLen) {
                $stableCount++
                if ($stableCount -ge 2) {
                    return
                }
            }
            else {
                $stableCount = 0
            }
            $prevLen = $len
        }
    }
}

function Invoke-AnalyzeCaptures {
    param(
        [Parameter(Mandatory = $true)][string]$TargetPath,
        [Parameter(Mandatory = $true)][string]$QRenderDocExe
    )

    if (-not (Test-Path -LiteralPath $ExporterScriptPath)) {
        Write-Error "解析スクリプトが見つかりません: $ExporterScriptPath"
        exit 1
    }

    $resolvedTarget = (Resolve-Path -LiteralPath $TargetPath).Path
    $rdcFiles = @()
    $inputDir = $null
    $outputDir = $null

    if (Test-Path -LiteralPath $resolvedTarget -PathType Container) {
        $inputDir = $resolvedTarget
        $outputDir = $resolvedTarget
        $rdcFiles = Get-ChildItem -LiteralPath $resolvedTarget -Filter "*.rdc" -File | Sort-Object Name
    }
    else {
        $inputDir = Split-Path -Parent $resolvedTarget
        $outputDir = $inputDir
        $rdcFiles = @(Get-Item -LiteralPath $resolvedTarget)
    }

    if (-not $rdcFiles -or $rdcFiles.Count -eq 0) {
        Write-Error "解析対象の .rdc ファイルが見つかりませんでした: $resolvedTarget"
        exit 1
    }

    $firstRdc = $rdcFiles[0].FullName
    $extInstalled = Test-Path -LiteralPath (Join-Path $InstalledExtensionDir "__init__.py")
    if (-not $extInstalled) {
        Write-Warning "QRenderDoc 拡張機能 (rto_timing_exporter) が未インストールです。"
        Write-Host ""
        Write-Host "次のいずれかの方法で CSV / TXT を出力できます:" -ForegroundColor Yellow
        Write-Host "  [方法A・自動] 先に拡張をインストール＆有効化してから再実行:"
        Write-Host "    1) .\Tools\ProfileWithRenderDoc.ps1 -Action InstallExtension"
        Write-Host "    2) qrenderdoc.exe を開き Tools > Manage Extensions で 'RTO GPU Timing Exporter' にチェック"
        Write-Host "    3) .\Tools\ProfileWithRenderDoc.ps1 -Action Analyze -CapturePath `"$resolvedTarget`""
        Write-Host "  [方法B・手動] QRenderDoc で Window > Python Shell を開き、以下のスクリプトを実行:"
        Write-Host "    $ExporterScriptPath"
        return 2
    }

    $doneFlag = Join-Path $outputDir "export_done.flag"
    $errFile = Join-Path $outputDir "export_error.txt"
    Remove-Item -LiteralPath $doneFlag, $errFile -Force -ErrorAction SilentlyContinue

    Write-Host "=== RenderDoc GPU 時間自動抽出 ===" -ForegroundColor Cyan
    Write-Host "  対象 .rdc 数 : $($rdcFiles.Count)"
    Write-Host "  先頭 .rdc    : $firstRdc"
    Write-Host "  出力先       : $outputDir"
    Write-Host "QRenderDoc を起動してリプレイ計測（warmup 1回 + 3回中央値）を実行中..." -ForegroundColor Green

    $prevExportDir = $env:RTO_RDOC_AUTO_EXPORT_DIR
    $prevInputDir = $env:RTO_RDOC_INPUT_DIR
    $prevScriptPath = $env:RTO_RDOC_SCRIPT_PATH
    $prevAutoQuit = $env:RTO_RDOC_AUTO_QUIT

    try {
        $env:RTO_RDOC_AUTO_EXPORT_DIR = $outputDir
        $env:RTO_RDOC_INPUT_DIR = $inputDir
        $env:RTO_RDOC_SCRIPT_PATH = $ExporterScriptPath
        $env:RTO_RDOC_AUTO_QUIT = "1"

        $proc = Start-Process -FilePath $QRenderDocExe -ArgumentList @("`"$firstRdc`"") -Wait -PassThru
    }
    finally {
        $env:RTO_RDOC_AUTO_EXPORT_DIR = $prevExportDir
        $env:RTO_RDOC_INPUT_DIR = $prevInputDir
        $env:RTO_RDOC_SCRIPT_PATH = $prevScriptPath
        $env:RTO_RDOC_AUTO_QUIT = $prevAutoQuit
    }

    if (Test-Path -LiteralPath $errFile) {
        Write-Error "QRenderDoc 拡張機能の実行中にエラーが発生しました:`n$(Get-Content -LiteralPath $errFile -Encoding UTF8 | Out-String)"
        return 1
    }

    $summaryTxt = Join-Path $outputDir "rdoc_summary_report.txt"
    if ((Test-Path -LiteralPath $doneFlag) -and (Test-Path -LiteralPath $summaryTxt)) {
        Remove-Item -LiteralPath $doneFlag -Force -ErrorAction SilentlyContinue
        Write-Host ""
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        Get-Content -LiteralPath $summaryTxt -Encoding UTF8 | Write-Output
        Write-Host "生成されたファイル:" -ForegroundColor Green
        Get-ChildItem -LiteralPath $outputDir -File | Where-Object { $_.Extension -in @(".csv", ".txt") } | Sort-Object Name | ForEach-Object {
            Write-Host "  - $($_.FullName)"
        }
        return 0
    }
    else {
        Write-Warning "自動抽出が完了しませんでした。QRenderDoc の Tools > Manage Extensions で 'RTO GPU Timing Exporter' が有効（チェック ON）になっているか確認してください。"
        Write-Host "手動で抽出する場合は、QRenderDoc の Window > Python Shell から以下を実行してください:" -ForegroundColor Yellow
        Write-Host "  $ExporterScriptPath"
        return 2
    }
}

$RenderDocDir = Find-RenderDocDir
if (-not $RenderDocDir) {
    Write-Error "RenderDoc (renderdoccmd.exe / qrenderdoc.exe) が見つかりませんでした。C:\Program Files\RenderDoc または RENDERDOC_DIR を確認してください。"
    exit 1
}

$RenderDocCmdExe = Join-Path $RenderDocDir "renderdoccmd.exe"
$QRenderDocExe = Join-Path $RenderDocDir "qrenderdoc.exe"

# -----------------------------------------------------------------------------
# Action = InstallExtension
# -----------------------------------------------------------------------------
if ($Action -eq "InstallExtension") {
    if (-not (Test-Path -LiteralPath $RepoExtensionDir)) {
        Write-Error "拡張機能ソースが見つかりません: $RepoExtensionDir"
        exit 1
    }

    New-Item -ItemType Directory -Path $InstalledExtensionDir -Force | Out-Null
    Copy-Item -Path (Join-Path $RepoExtensionDir "*") -Destination $InstalledExtensionDir -Force -Recurse
    [System.IO.File]::WriteAllText((Join-Path $InstalledExtensionDir "tools_path.txt"), $ExporterScriptPath, [System.Text.UTF8Encoding]::new($false))

    Write-Host "[OK] QRenderDoc 拡張機能を配置しました: $InstalledExtensionDir" -ForegroundColor Green
    Write-Host "※ 初回のみ、qrenderdoc.exe を開いて次の手順で有効化してください:" -ForegroundColor Yellow
    Write-Host "   Tools > Manage Extensions > 'RTO GPU Timing Exporter' にチェックを入れる"
    exit 0
}

# -----------------------------------------------------------------------------
# Action = Analyze
# -----------------------------------------------------------------------------
if ($Action -eq "Analyze") {
    if ([string]::IsNullOrWhiteSpace($CapturePath)) {
        if (-not (Test-Path -LiteralPath $CaptureRootDir)) {
            Write-Error "CapturePath が未指定で、既定のキャプチャフォルダも存在しません: $CaptureRootDir"
            exit 1
        }
        $latestDir = Get-ChildItem -LiteralPath $CaptureRootDir -Directory -Filter "rdoc_*" |
            Sort-Object LastWriteTime -Descending |
            Select-Object -First 1
        if (-not $latestDir) {
            Write-Error "Builds\RenderDocCaptures 配下に rdoc_* フォルダが見つかりません。-CapturePath を指定してください。"
            exit 1
        }
        $CapturePath = $latestDir.FullName
    }

    $rc = Invoke-AnalyzeCaptures -TargetPath $CapturePath -QRenderDocExe $QRenderDocExe
    exit $rc
}

# -----------------------------------------------------------------------------
# Action = Capture
# -----------------------------------------------------------------------------
if ($DelaySec -lt 0) {
    Write-Error "DelaySec は 0 以上の整数を指定してください（現在: $DelaySec）。"
    exit 1
}
if ($CaptureCount -lt 1) {
    Write-Error "CaptureCount は 1 以上の整数を指定してください（現在: $CaptureCount）。"
    exit 1
}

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
$ExeProcName = [System.IO.Path]::GetFileNameWithoutExtension($ExePath)

# 競合プロセス確認
$runningApp = Get-Process -Name "RealTimeOcclusion*" -ErrorAction SilentlyContinue
if ($runningApp) {
    $procNames = ($runningApp | ForEach-Object { "$($_.ProcessName) (PID: $($_.Id))" }) -join ", "
    Write-Error "既に実行中の RealTimeOcclusion プロセスがあります: $procNames`n終了してから再実行してください。"
    exit 1
}

$runningChrome = Get-Process -Name "chrome" -ErrorAction SilentlyContinue
if ($runningChrome) {
    Write-Warning "chrome.exe が起動中です。GPU 負荷ノイズや表示競合を避けるため、計測前に閉じることを推奨します。"
}

if (-not (Test-Path -LiteralPath $CaptureRootDir)) {
    New-Item -ItemType Directory -Path $CaptureRootDir -Force | Out-Null
}

$timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$RunOutputDir = Join-Path $CaptureRootDir "rdoc_${timestamp}"
New-Item -ItemType Directory -Path $RunOutputDir -Force | Out-Null
$CaptureTemplate = Join-Path $RunOutputDir "frame"

Write-Host "=== RealTimeOcclusion RenderDoc キャプチャ ===" -ForegroundColor Cyan
Write-Host "RenderDoc  : $RenderDocDir"
Write-Host "対象 EXE   : $ExePath"
Write-Host "起動引数   : $($AppArgs -join ' ')"
Write-Host "出力先     : $RunOutputDir"

$cmdTokens = New-Object System.Collections.Generic.List[string]
$cmdTokens.Add("capture")
$cmdTokens.Add("-d")
$cmdTokens.Add($WorkingDir)
$cmdTokens.Add("-c")
$cmdTokens.Add($CaptureTemplate)
$cmdTokens.Add("--opt-disallow-vsync")
$cmdTokens.Add("-w")
$cmdTokens.Add($ExePath)
if ($AppArgs) {
    foreach ($a in $AppArgs) {
        if (-not [string]::IsNullOrWhiteSpace($a)) {
            $cmdTokens.Add($a)
        }
    }
}

$capExit = 0
if ($ManualCapture) {
    Write-Host "モード     : 手動キャプチャ (-ManualCapture)"
    Write-Host ""
    Write-Host "操作手順:" -ForegroundColor Yellow
    Write-Host "  1. アプリ起動後、定常状態になるまで約 $DelaySec 秒待ってください。"
    Write-Host "  2. [F12] キーを 5〜10 回（約1秒間隔）押して複数フレームをキャプチャしてください。"
    Write-Host "  3. 撮影後、アプリを終了（Alt+F4 等）するとスクリプトの次工程へ進みます。"
    Write-Host ""

    $cmdArgsArr = $cmdTokens.ToArray()
    & $RenderDocCmdExe @cmdArgsArr
    $capExit = $LASTEXITCODE
}
else {
    Ensure-AutoKeyHelper
    Write-Host "モード     : 自動キャプチャ (${DelaySec}秒待機 → F12 自動送信 × ${CaptureCount}回 / 間隔 ${CaptureIntervalMs}ms → 自動終了)"
    Write-Host ""

    $formattedRdArgs = ($cmdTokens | ForEach-Object {
        if ($_ -match '\s') { '"' + $_ + '"' } else { $_ }
    }) -join ' '

    $launchStart = Get-Date
    $rdCmdProc = Start-Process -FilePath $RenderDocCmdExe -ArgumentList $formattedRdArgs -WorkingDirectory $WorkingDir -PassThru -NoNewWindow
    $targetProc = $null

    try {
        Write-Host "アプリ起動とウィンドウ生成を待機しています..." -ForegroundColor Green
        for ($w = 0; $w -lt 150; $w++) {
            Start-Sleep -Milliseconds 200
            $targetProc = Get-Process -Name $ExeProcName -ErrorAction SilentlyContinue |
                Where-Object { $_.StartTime -ge $launchStart.AddSeconds(-2) } |
                Sort-Object StartTime -Descending |
                Select-Object -First 1
            if ($targetProc) {
                $hwndCheck = [RtoRenderDocAutoKey]::FindProcessTopWindow([uint32]$targetProc.Id)
                if ($hwndCheck -ne [IntPtr]::Zero -or $targetProc.MainWindowHandle -ne [IntPtr]::Zero) {
                    break
                }
            }
            if ($rdCmdProc.HasExited) {
                break
            }
        }

        if (-not $targetProc) {
            throw "対象プロセス ($ExeProcName) の起動を確認できませんでした。"
        }

        Write-Host "プロセス検出: $ExeProcName (PID: $($targetProc.Id))"
        Write-Host "定常状態待機中 (${DelaySec} 秒)..." -ForegroundColor Green
        $waitSw = [System.Diagnostics.Stopwatch]::StartNew()
        while ($waitSw.Elapsed.TotalSeconds -lt $DelaySec) {
            if ($targetProc.HasExited) {
                throw "待機中にアプリが予期せず終了しました (ExitCode: $($targetProc.ExitCode))。"
            }
            Start-Sleep -Milliseconds 250
        }

        $vkF12 = [byte]0x7B
        $vkPrintScreen = [byte]0x2C

        for ($i = 1; $i -le $CaptureCount; $i++) {
            if ($targetProc.HasExited) {
                Write-Warning "キャプチャ途中でアプリが終了しました ($($i - 1)/$CaptureCount 完了)。"
                break
            }

            $hwnd = [RtoRenderDocAutoKey]::FindProcessTopWindow([uint32]$targetProc.Id)
            if ($hwnd -eq [IntPtr]::Zero) {
                $targetProc.Refresh()
                $hwnd = $targetProc.MainWindowHandle
            }
            if ($hwnd -ne [IntPtr]::Zero) {
                [void][RtoRenderDocAutoKey]::FocusWindow($hwnd)
                Start-Sleep -Milliseconds 120
            }

            $beforeFiles = @(Get-ChildItem -LiteralPath $RunOutputDir -Filter "*.rdc" -File -ErrorAction SilentlyContinue)
            $beforeNames = @{}
            foreach ($bf in $beforeFiles) { $beforeNames[$bf.FullName] = $true }

            Write-Host "[$i/$CaptureCount] F12 キーを自動送信しています..." -ForegroundColor Cyan
            [RtoRenderDocAutoKey]::PressKey($vkF12, 80, $false)

            $newFile = $null
            for ($poll = 0; $poll -lt 40; $poll++) {
                Start-Sleep -Milliseconds 150
                $afterFiles = @(Get-ChildItem -LiteralPath $RunOutputDir -Filter "*.rdc" -File -ErrorAction SilentlyContinue)
                foreach ($af in $afterFiles) {
                    if (-not $beforeNames.ContainsKey($af.FullName)) {
                        $newFile = $af
                        break
                    }
                }
                if ($newFile) { break }
            }

            if (-not $newFile) {
                Write-Warning "[$i/$CaptureCount] F12 で .rdc が検出できなかったため PrintScreen で再試行します..."
                if ($hwnd -ne [IntPtr]::Zero) {
                    [void][RtoRenderDocAutoKey]::FocusWindow($hwnd)
                    Start-Sleep -Milliseconds 120
                }
                [RtoRenderDocAutoKey]::PressKey($vkPrintScreen, 80, $true)
                for ($poll = 0; $poll -lt 35; $poll++) {
                    Start-Sleep -Milliseconds 150
                    $afterFiles = @(Get-ChildItem -LiteralPath $RunOutputDir -Filter "*.rdc" -File -ErrorAction SilentlyContinue)
                    foreach ($af in $afterFiles) {
                        if (-not $beforeNames.ContainsKey($af.FullName)) {
                            $newFile = $af
                            break
                        }
                    }
                    if ($newFile) { break }
                }
            }

            if ($newFile) {
                Wait-FileReady -FilePath $newFile.FullName
                $finalItem = Get-Item -LiteralPath $newFile.FullName
                $mb = [Math]::Round($finalItem.Length / 1MB, 2)
                Write-Host "[$i/$CaptureCount] 取得完了: $($finalItem.Name) (${mb} MB)" -ForegroundColor Green
            }
            else {
                Write-Warning "[$i/$CaptureCount] キャプチャファイルの生成を確認できませんでした。"
            }

            if ($i -lt $CaptureCount -and $CaptureIntervalMs -gt 0) {
                Start-Sleep -Milliseconds $CaptureIntervalMs
            }
        }
    }
    finally {
        if ($targetProc -and -not $targetProc.HasExited) {
            Write-Host "対象アプリを終了しています..." -ForegroundColor Cyan
            Start-Sleep -Milliseconds 400
            [void]$targetProc.CloseMainWindow()
            $exited = $targetProc.WaitForExit(5000)
            if (-not $exited -and -not $targetProc.HasExited) {
                Stop-Process -Id $targetProc.Id -Force -ErrorAction SilentlyContinue
                $targetProc.WaitForExit(3000) | Out-Null
            }
        }
        if ($rdCmdProc -and -not $rdCmdProc.HasExited) {
            $rdCmdProc.WaitForExit(10000) | Out-Null
        }
        if ($rdCmdProc -and $rdCmdProc.HasExited) {
            $capExit = $rdCmdProc.ExitCode
        }
    }
}

$capturedFiles = Get-ChildItem -LiteralPath $RunOutputDir -Filter "*.rdc" -File -ErrorAction SilentlyContinue | Sort-Object Name
Write-Host ""
if (-not $capturedFiles -or $capturedFiles.Count -eq 0) {
    Write-Warning ".rdc ファイルが 1 件も生成されませんでした。"
    exit 1
}

Write-Host "取得した .rdc ファイル ($($capturedFiles.Count) 件):" -ForegroundColor Green
foreach ($f in $capturedFiles) {
    $sizeMB = [Math]::Round($f.Length / 1MB, 2)
    Write-Host "  - $($f.FullName) (${sizeMB} MB)"
}

if ($AutoExport) {
    Write-Host ""
    $rc = Invoke-AnalyzeCaptures -TargetPath $RunOutputDir -QRenderDocExe $QRenderDocExe
    exit $rc
}

if ($OpenInUi) {
    $firstRdc = $capturedFiles[0].FullName
    Write-Host ""
    Write-Host "QRenderDoc UI を起動します: $firstRdc" -ForegroundColor Cyan
    Write-Host "UI 上で [Tools > Export RTO GPU Timings (CSV / TXT)] または [Window > Python Shell > $ExporterScriptPath] を実行すると CSV/TXT を出力できます。" -ForegroundColor Yellow
    Start-Process -FilePath $QRenderDocExe -ArgumentList @("`"$firstRdc`"")
}
else {
    Write-Host ""
    Write-Host "CSV / TXT を抽出するには次を実行してください:" -ForegroundColor Yellow
    Write-Host "  .\Tools\ProfileWithRenderDoc.ps1 -Action Analyze -CapturePath `"$RunOutputDir`""
}

exit $capExit

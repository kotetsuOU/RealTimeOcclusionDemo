# パフォーマンス計測・最適化基盤 (Spec Profiling & Performance) 仕様書

> 📂 **親ノード**: [Wiki.md](./Wiki.md) | 🏷️ **種類**: 🏗️ システム設計書  
> [RealTimeOcclusion Wiki (ポータル)](./Wiki.md) に戻る

本ドキュメントは、RealTimeOcclusion プロジェクトにおける **RenderDoc キャプチャ基盤**、**Spec 計測モード（Spec Profiling Mode）**、および **v1.1.0 以降で実施した CPU / GPU / Editor 最適化と PCD 4K GPU / VRAM 帯域最適化の設計・仕様・運用手順** を定義します。

---

## 1. 概要

本基盤は、Sony Spatial Reality Display (`SRDisplay`) を含むステレオ描画パイプライン、RealSense 点群処理 (`PointCloudPipeline`)、GPU 衝突判定 (`HCD`)、および超音波触覚出力 (`AUTD`) について、Editor の描画負荷や評価用カメラの影響を切り分けながら定量的に GPU・CPU 性能を計測・改善するために構築されました。

### 主な特徴

* **SRD / GameView 対応 RenderDoc キャプチャ (`RenderDocCaptureWindow`)**: フルスクリーン表示中の `SRD Game View` および通常 `GameView` を対象に、即時キャプチャ、遅延タイマー撮影、およびショートカット (`Ctrl+Shift+F12`) によるフレーム取得を提供します。
* **非破壊 Editor Spec 計測モード (案 A / `EditorSpecProfilingController`)**: シーンファイル (`*.unity`) を書き換えることなく、Play 開始時に `SceneView` タブ退避、Gizmos 無効化、`Selection` クリア、補助カメラ・デバッグオブジェクトの自動停止を一括適用し、停止時に元の状態へ自動復元します。
* **ノイズゼロ Standalone Spec ビルド (案 B / `SpecBuildUtility`)**: Unity Editor の `EditorLoop` オーバーヘッドを完全に排除した Windows 64bit Development Build (`RealTimeOcclusionSpec.exe`) の生成、`.cap` ファイル出力、RenderDoc GUI 起動、および `-spec-mode` による自動ミュートを実行します。
* **Profile Analyzer (`.pdata`) 連携による定量検証**: 定常フレームの `PlayerLoop` / `EditorLoop` / `Render Thread` / `GC.Alloc` を継続的に計測し、URP・`HCD`・`HAP`・RealSense・Editor 常駐処理のボトルネックを解消しています。

---

## 2. 設計思想・アーキテクチャ

### 2.1 ディレクトリ構成

計測・プロファイリング基盤は `Assets/Features/Debug/` 配下（Runtime / Editor 分離）および `Tools/` 配下に配置しています。

```text
RealTimeOcclusion-unity67/
├── Assets/
│   ├── Features/Debug/
│   │   ├── Editor/
│   │   │   ├── RenderDoc/
│   │   │   │   ├── RenderDocCaptureUtility.cs        # GameView / SRD Game View 探索・RenderDoc API 呼び出し
│   │   │   │   └── RenderDocCaptureWindow.cs         # RenderDoc キャプチャ & Spec Mode 統合 EditorWindow
│   │   │   └── SpecProfiling/
│   │   │       ├── EditorSpecProfilingController.cs  # 案 A: Editor UI / 補助オブジェクト一時停止・復元制御
│   │   │       └── SpecBuildUtility.cs               # 案 B: Standalone Spec ビルド & .cap 生成・RenderDoc 起動
│   │   └── Scripts/SpecProfiling/
│   │       ├── SpecProfilingRuntimeGate.cs           # 補助カメラ・DebugOnly・UnityLogger の停止/復元ゲート
│   │       └── SpecProfilingSettings.cs              # ScriptableObject 設定（Resources 読み込み・既定値提供）
│   ├── Features/3DDisplay/Scripts/Occlusion/Debug/
│   │   ├── PCDSceneStatsCalculator.cs                # 手点群数・画素種別内訳の統計計算 (Pure C#)
│   │   └── PCDSceneStatsRecorder.cs                  # 定常区間のシーン統計記録・CSV/TXT 出力
│   └── Resources/
│       └── SpecProfilingSettings.asset               # SpecProfilingSettings アセット（任意配置）
└── Tools/
    ├── LaunchUnityWithRenderDoc.bat                  # Unity Editor を -load-renderdoc 付きで起動
    ├── LaunchSpecBuildWithRenderDoc.bat              # Standalone Spec ビルドを renderdoccmd capture で起動
    ├── ExportRenderDocTimings.py                     # RenderDoc EventGPUDuration 自動分類・CSV/TXT 出力
    └── RenderDocExtension/rto_timing_exporter/       # QRenderDoc 自動エクスポート用拡張機能
```

### 2.2 クラス相関図

```mermaid
flowchart TD
    Window["RenderDocCaptureWindow (EditorWindow)"] -->|"即時/遅延キャプチャ"| CapUtil["RenderDocCaptureUtility"]
    Window -->|"案 A 適用/復元・設定変更"| EdCtrl["EditorSpecProfilingController"]
    Window -->|"案 B ビルド/RenderDoc 起動"| BuildUtil["SpecBuildUtility"]

    EdCtrl -->|"Play 状態監視 (InitializeOnLoad)"| Gate["SpecProfilingRuntimeGate (Runtime)"]
    BuildUtil -->|"ビルド設定・.cap 生成"| Exe["RealTimeOcclusionSpec.exe (-spec-mode)"]
    Exe -->|"AfterSceneLoad 自動適用"| Gate

    Gate -->|"設定参照"| Settings["SpecProfilingSettings (ScriptableObject)"]
    CapUtil -->|"CaptureRenderDocScene / FullContent"| Views["SRD Game View / GameView"]
```

### 2.3 処理フロー

1. **案 A（Editor Spec 計測モード）**:
   * `EditorSpecProfilingController` は `[InitializeOnLoad]` により `EditorApplication.playModeStateChanged`、`AssemblyReloadEvents.beforeAssemblyReload`、および `EditorApplication.quitting` を監視します。
   * Play 突入時（または手動適用時）に、各 `SceneView` の `drawGizmos` / `autoRepaintOnSceneChange` の退避と無効化、`DockArea` の別タブへの切り替え、`Selection.objects` のクリア、および `SpecProfilingRuntimeGate.Apply(...)` を実行します。
   * Play 終了時またはリロード前に `SpecProfilingRuntimeGate.Restore()` と各退避状態の復元を確実に実行します。
2. **案 B（Standalone Spec 計測ビルド）**:
   * `SpecBuildUtility.TryBuildSpecPlayer(...)` が現在のアクティブシーンを対象に `Builds/SpecProfile/RealTimeOcclusionSpec.exe`（Windows 64bit Development Build）を出力します。
   * ビルドしたプレイヤー起動後、`SpecProfilingRuntimeGate.OnAfterSceneLoad()` がコマンドライン引数（`-spec-mode` / `-no-spec-mode`）および `SpecProfilingSettings` を判定し、条件に合致する場合に `SpecProfilingRuntimeGate.Apply(...)` を自動実行します。
3. **RenderDoc キャプチャ**:
   * `Tools/LaunchUnityWithRenderDoc.bat` で `-load-renderdoc` を指定して Unity を起動するか、`LaunchSpecBuildWithRenderDoc.bat` で Standalone ビルドを起動します。
   * Editor 上では `RenderDocCaptureUtility.CollectCaptureTargets(...)` が `SRD Game View` を優先選択し、`GUIView.CaptureRenderDocScene` または `CaptureRenderDocFullContent` を呼び出して 1 フレームを撮影します。

---

## 3. セットアップ・使用方法

### Step 1: RenderDoc ロード状態で Unity を起動する

1. Unity Editor で RenderDoc キャプチャを使用する場合は、事前に `Tools/LaunchUnityWithRenderDoc.bat` を実行して `-load-renderdoc` 付きでプロジェクトを起動します。
2. メニュー `Tools -> Debug -> RenderDoc -> RenderDoc Capture Window` を開き、`RenderDoc Loaded` が有効であることを確認します。
3. キーボードショートカット `Ctrl+Shift+F12`（`%#F12`）による即時撮影も利用可能です。

### Step 2: Editor 上で Spec 計測モード（案 A）を有効化する

1. `RenderDoc Capture Window` 内の Spec 計測セクションで、Play 開始時自動適用 (`AutoApplyOnPlay`) または手動適用トグルを ON にします。
2. 必要に応じて、タブ退避 (`HideSceneViewBySwitchingTab`)、Gizmos 無効化 (`DisableSceneViewGizmos`)、選択解除 (`ClearSelection`)、ランタイムミュート (`ApplyRuntimeMute`) を調整します。
3. Play モードを開始し、停止時に補助カメラや `SceneView` 状態が元の設定へ自動復元されることを確認します。

### Step 3: Standalone Spec ビルド（案 B）で純粋な計測を行う

1. メニュー `Tools -> Debug -> RenderDoc -> Build Spec Profiling Player (Win64 Dev)`、または `RenderDoc Capture Window` 内のビルドボタンを実行し、`Builds/SpecProfile/RealTimeOcclusionSpec.exe` を生成します。
2. `Tools -> Debug -> RenderDoc -> Launch Spec Build in RenderDoc GUI` で RenderDoc GUI 上から起動するか、`Tools/LaunchSpecBuildWithRenderDoc.bat` を実行します。
3. 実行中に `F12` または `PrintScreen` を押下すると、`Builds/SpecProfile/Captures/` 配下に `.rdc` ファイルが保存されます。

<details>
<summary>補助バッチスクリプトおよびコマンドライン起動例</summary>

* **Editor を RenderDoc ロード状態で起動**:
  ```bat
  Tools\LaunchUnityWithRenderDoc.bat
  ```
* **Standalone Spec ビルドを `renderdoccmd capture` 経由で起動（ミュート有効）**:
  ```bat
  Tools\LaunchSpecBuildWithRenderDoc.bat
  ```
* **Standalone Spec ビルド単体起動時にミュートを一時無効化**:
  ```bat
  Builds\SpecProfile\RealTimeOcclusionSpec.exe -no-spec-mode
  ```

</details>

### Step 4: Profile Analyzer (`.pdata`) による定量計測

1. Unity Profiler で対象区間を記録したのち、Profile Analyzer ウィンドウから `Pull Data` を実行し、`ProfileAnalyzer/` 配下へ `.pdata` ファイルを保存します。
2. 定常フレーム（起動直後のスパイクを除いた区間）において、`TotalFrame`、`PlayerLoop`、`EditorLoop`、`PlayerLoop GC`、および Render Thread の `Gfx.InitializeBuffer` 発生回数を確認し、最適化前後の差分を検証します。

---

## 4. 仕様・パラメータ詳細

### 4.1 `SpecProfilingSettings` 設定項目

`Assets/Resources/SpecProfilingSettings.asset` が存在しない場合は、`SpecProfilingSettings.LoadOrCreateDefault()` がメモリ上の既定値インスタンスを生成します。

| プロパティ名 | 型 | 既定値 | 説明 |
|:---|:---|:---|:---|
| `enableInStandaloneBuild` | `bool` | `true` | Standalone ビルド起動時に Spec 計測ミュートを自動適用するかどうかを指定します。 |
| `requireSpecArgInStandaloneBuild` | `bool` | `false` | `true` の場合、`-spec-mode` 引数指定時のみ Standalone でミュートを適用します。 |
| `disableEvaluationCameras` | `bool` | `true` | 名前に `SICESI` または `OPE` を含む補助・評価用 `Camera` を自動無効化します。 |
| `disableDebugOnlyRoot` | `bool` | `false` | シーン内の `DebugOnly` ルート `GameObject` を丸ごと非アクティブ化します。 |
| `muteUnityLoggerDuringSpec` | `bool` | `false` | 計測中に `Debug.unityLogger.logEnabled` を `false` に切り替えます。 |
| `disabledGameObjectNames` | `string[]` | `SICESISceneCameraAdditional`, `SICESISceneCamera`, `PointCloudViewerController`, `PCV_Analysis`, `OccupancyPatternExperiment` | 完全一致で非アクティブ化するデバッグ・評価用 `GameObject` 名の一覧です。 |
| `disabledBehaviourTypeNames` | `string[]` | `HCD_DebugVisualizer` | 型名一致で無効化する `Behaviour` コンポーネント名の一覧です。 |

### 4.2 `EditorSpecProfilingController` (`EditorPrefs`) 設定項目

| プロパティ名 | `EditorPrefs` キー | 既定値 | 説明 |
|:---|:---|:---|:---|
| `AutoApplyOnPlay` | `RealTimeOcclusion.SpecProfiling.AutoApplyOnPlay` | `false` | Play 開始時に Spec 計測モードを自動適用するかどうかを制御します。 |
| `HideSceneViewBySwitchingTab` | `RealTimeOcclusion.SpecProfiling.HideSceneView` | `true` | 同一 `DockArea` 内に別タブがある `SceneView` を裏タブへ退避します。 |
| `DisableSceneViewGizmos` | `RealTimeOcclusion.SpecProfiling.DisableGizmos` | `true` | すべての `SceneView` の Gizmos 描画と自動再描画を停止します。 |
| `ClearSelection` | `RealTimeOcclusion.SpecProfiling.ClearSelection` | `true` | `Selection` をクリアして Camera Preview や `OnDrawGizmosSelected` の負荷を抑止します。 |
| `ApplyRuntimeMute` | `RealTimeOcclusion.SpecProfiling.ApplyRuntimeMute` | `true` | Editor Play 中に `SpecProfilingRuntimeGate.Apply(...)` を実行します。 |

### 4.3 Standalone コマンドライン引数

| 引数 | 動作 | 優先度 |
|:---|:---|:---|
| `-spec-mode` | `SpecProfilingSettings` の条件に関わらず `SpecProfilingRuntimeGate.Apply` を適用します。 | 高 |
| `-no-spec-mode` | Standalone ビルド起動時の自動ミュートを強制スキップします。 | 最優先 |

### 4.4 v1.1.0 パフォーマンス最適化項目一覧

| 対象領域 | 主な最適化内容 | 主な変更ファイル |
|:---|:---|:---|
| **URP / 描画設定** | `URP-HighFidelity-Renderer_PCD` を Forward+ から Forward へ変更し、未使用の MSAA・Shadow・VolumeFramework 自動更新 (`ViaScripting`)・RenderPass 設定 (`NativeRenderPass`)・`QualitySettings` の AA / LODCrossFade を無効化 | `URP-HighFidelity.asset`, `URP-HighFidelity-Renderer_PCD.asset`, `QualitySettings.asset` |
| **点群・SRD・ゼロ GC** | RealSense のゼロコピーメインスレッド GPU アップロード、`AppLogger` / `SRD` コールバック / `PCD` パス / `HCD` / `HAP` の毎フレーム GC 割り当て排除 | `RsIntegratedPointCloudProcessor.cs`, `PCDComputePassBuilder.cs`, `HCD_ClusterDecoder.cs`, `HAP_FociGenerator.cs` 等 |
| **GPU バッファ再確保解消** | `HCD_DistanceProcessor` の `_resultBuffer` および `_targetPositionsBuffer` を「毎フレーム一致比較 (`!=`)」から「容量不足時のみ拡張する grow-only 方式」へ変更し、`Gfx.InitializeBuffer` 詰まりを完全に解消 | `HCD_DistanceProcessor.cs` |
| **Editor 軽量化** | `OPE_ReCaptureTrigger` の `File.Exists` ポーリングを 1 秒間隔へ間引き、`EXP_ExperimentControlWindow` を Play 中約 10Hz 更新＋参照キャッシュ化、`PR_BoneDetector` の Edit Mode 同期を Transform 変化時のみ実行 | `OPE_ReCaptureTrigger.cs`, `EXP_ExperimentControlWindow.cs`, `PR_BoneDetector.cs` |
| **パッケージ & Play 高速化** | 未使用パッケージ（`com.unity.collab-proxy`, `com.unity.visualscripting`, `com.unity.multiplayer.center`）を削除し、`EditorSettings` で Enter Play Mode 時の Domain Reload を無効化（`m_EnterPlayModeOptions: 1`） | `Packages/manifest.json`, `ProjectSettings/EditorSettings.asset` |

<details>
<summary>Profile Analyzer (.pdata) による v1.1.0 定量計測結果（修正前後比較）</summary>

Editor 上で Profile Analyzer 記録を実行した状態における定常フレーム（起動直後および 50ms 超の初期スパイクを除外）の計測結果です。

| 指標 | `tmp0.pdata`（`HCD` バッファ修正前 / 1,719 f） | バッファ修正直後（1,899 f） | パッケージ削除・Domain Reload 無効化後 (`tmp2.pdata` / 1,895 f) |
|:---|---:|---:|---:|
| **Render Thread `Gfx.InitializeBuffer` 発生率** | 1,640 / 1,719 f (95.4%) | **0 / 1,899 f (0.0%)** | **0 / 1,895 f（定常区間）** |
| **Render Thread `Gfx.InitializeBuffer` (mean)** | `9.731 ms` | **`0.000 ms`** | **`0.000 ms`（定常区間）** |
| **`TotalFrame` (med / mean / p95)** | `16.842 / 17.487 / 24.573 ms` | **`11.618 / 12.080 / 16.649 ms`** | **`12.302 / 12.669 / 17.597 ms`** |
| **`PlayerLoop` (med / mean)** | `3.892 / 4.074 ms` | **`3.308 / 3.439 ms`** | **`3.496 / 3.703 ms`** |
| **`EditorLoop` (med / mean)** | `12.659 / 13.344 ms` | **`7.675 / 8.201 ms`** | **`8.121 / 8.467 ms`** |
| **`PlayerLoop GC` (med / mean)** | `318 / 40,622 B/f` | **`278 / 2,356 B/f`** | **`278 / 3,883 B/f`** |
| **`Plastic SCM` 常駐スレッド** | あり | あり | **消滅 (`False`)** |

* `HCD_DistanceProcessor` の grow-only 化により、Render Thread で発生していた約 `9.75 ms/f` のバッファ初期化待機が完全に解消しました。
* `tmp2.pdata` では 2 回目 Play 切替直後の 4 フレーム（`f=1298〜1302`）でのみ初期化用バッファ確保が発生し、その後の定常フレームは `Gfx.InitializeBuffer` ゼロで安定動作することを確認しています。

</details>

### 4.5 PCD 4K GPU / VRAM 帯域最適化一覧と定量計測結果

4K ステレオ描画時の VRAM 消費とメモリ帯域を削減するため、RenderGraph パイプラインおよび `PCDResourcePool` に対して以下の最適化を実施しました（テクスチャメモリ型の詳細仕様は [OcclusionRendering.md](./OcclusionRendering.md) 第 4.6 節を参照してください）。

| 最適化項目 | 主な最適化内容 | 主な変更ファイル |
|:---|:---|:---|
| **① 色系マップの `RGBA8_UNorm` 化** | `ColorMap`・`OcclusionResultMap`・`FinalImage`・`DebugDisplayMap`・`MorphColor*` を `R16G16B16A16_SFloat` (`8 B/px`) から `R8G8B8A8_UNorm` (`4 B/px`) へ変更 | `PCDResourcePool.cs` |
| **② 4K `CalculateNeighborhoodSize` 条件付き廃止** | 勾配補正および近傍記録の無効時、4K 展開パスを省略して `_FilteredGridLevelMap` / `_MinSearchLevel` を直接参照（`_NeighborhoodSourceMode`） | `PCDPreProcessStage.cs`, `PCD_Occlusion_Helpers.hlsl`, `PCDResourceRequirements.cs` |
| **③ `ComputeOcclusion` In-place 書き込み化** | `holeFillingMethod == None` かつソフトフェード無効時、`ColorMap` を直接書き換えて色コピーと独立出力マップの 4K 確保を省略（`OcclusionResultMap` / `FinalImage` を `PCDOptionalTexture` 化） | `PCDOcclusionStage.cs`, `PCDComputePassBuilder.cs`, `PCD_Occlusion_Kernels_Occlusion.hlsl` |
| **④-A/B 重複 4K Blit 削減 & URP HDR 無効化** | `PCDComputePassBuilder` で `Write` 依存宣言後、`PCDBlitPassBuilder` で `resourceData.cameraColor` を差し替えて `PCD Blit Pass` を省略し、`URP-HighFidelity.asset` の `m_SupportsHDR` を `0` へ設定 | `PCDComputePassBuilder.cs`, `PCDBlitPassBuilder.cs`, `URP-HighFidelity.asset` |

* **評価条件維持に関する除外判断**: Sony SRD 側のローパスフィルタ省略（`IsPerformancePriorityEnabled`）やレンダースケール変更は、表示品質および評価条件の同一性に影響するため意図的に適用対象外としています。

<details>
<summary>RenderDoc (.rdc) および Profile Analyzer (.pdata) による 4K VRAM・帯域最適化の定量計測結果</summary>

1. **RenderDoc キャプチャ構造・VRAM 比較（4K 両眼 / ①〜③適用前後）**

| 指標 | ①〜③ 変更前 | ①〜③ 変更後 | 削減効果 |
|:---|---:|---:|---:|
| **PCD 大型マップ VRAM 総量** | `516.1 MB`（18 枚） | **`310.5 MB`（14 枚）** | **`-205.6 MB` (`-39.8%`)** |
| **PCD 4K (`3840×2160`) マップ数（両眼計）** | `12 枚`（`474.6 MB`） | **`8 枚`（`269.0 MB`）** | **`-4 枚` (`-43.3%`)** |
| **PCD 4K (`480×270`) Dispatch 数 / フレーム** | `6 回` | **`4 回`** | **`-2 回` (`-33.3%`)** |

2. **Profile Analyzer (`.pdata` 定常 `1,949` フレーム) 比較**

| 指標 | ①〜③ 変更前 | ①〜③ 変更後 (`tmp1.pdata`) | ④-A/B 適用後 (`tmp0.pdata`) |
|:---|---:|---:|---:|
| **`PCD Blit Pass` 出現数** | あり | あり | **`0`（完全消滅）** |
| **`WaitPresent` (mean / p95)** | `0.237 / 1.598 ms` | `0.178 / 1.294 ms` | **`0.124 / 0.928 ms`（累計 mean `-47.7%`, p95 `-41.9%`）** |
| **`RT Active` (med)** | `2.778 ms` | `2.761 ms` | **`2.657 ms`** |
| **`RT RL self` (med)** | `-` | `1.862 ms` | **`1.735 ms`** |
| **`PlayerLoop` (med / p95)** | `-` | `2.405 / 4.086 ms` | **`2.358 / 3.820 ms`** |
| **`TotalFrame` (med)** | `3.960 ms` | `4.054 ms` (`246.7 FPS`) | **`3.984 ms` (`251.0 FPS`)** |
| **`RT InitBuf` / `PlayerLoop GC` (med)** | `0` / `-` | `0` / `62 B/f` | **`0` / `62 B/f`** |

</details>

### 4.6 Standalone 連続計測・工程別計測結果（Nsight Systems / RenderDoc）

`RealTimeOcclusionDemo.exe -spec-mode`（両眼各 `3840×2160`、合計 `16,588,800` 画素、RTX 4080 / Core i9-13900KF / Windows 11）において、**オクルージョン OFF（通常 URP）**・**最適化なし（全画素探索）**・**最適化あり（提案手法）** の 3 条件を計測しました。

1. **シーン統計（`PCDSceneStatsRecorder` / 定常 `10.001 s`, `3,484` フレーム）**

| 指標 | 中央値 | 平均 ± 標準偏差 | 画面占有率（中央値） |
|:---|---:|---:|---:|
| 手の三次元点群数 (`HandPointCount`) | `336,551` 点 | `336,551.0 ± 0.0` 点 | — |
| 仮想オブジェクト評価画素 ($\mathcal{P}_{\mathrm{virt}}$) | `242,175` 画素 | `247,583.4 ± 16,773.3` 画素 | **`1.46%`** |
| 手点群画素 ($\mathcal{P}_{\mathrm{meas}}$) | `340,709` 画素 | `338,817.8 ± 3,459.4` 画素 | **`2.05%`** |
| 背景画素 ($\mathcal{P}_{\mathrm{bg}}$) | `16,007,114` 画素 | `16,002,398.8 ± 15,990.1` 画素 | **`96.49%`** |

※各項目の独立した中央値のため、中央値の和は両眼総画素数 `16,588,800` とは厳密には一致しません（平均値の和は一致します）。探索除外対象（$\mathcal{P}_{\mathrm{meas}} + \mathcal{P}_{\mathrm{bg}}$）は中央値で **`98.54%`** です。

2. **システム全体性能（Nsight Systems：`Mode B`, 定常 10 秒間連続計測）**

同一基準（`DXGI_API` `Present` 完了間隔、`GPU_METRICS` `GR Active` 換算、`SCHED_EVENTS` 実稼働時間）で集計した結果です。

| 評価指標 | オクルージョン OFF<br>（通常 URP） | 最適化なし<br>（全画素探索） | 最適化あり<br>（提案手法） |
|:---|---:|---:|---:|
| **総フレーム数** (10 s) | `4,939` | `3,141` | `3,745` |
| **1フレーム時間（中央値）** [ms] | **`1.914`** | `3.041` | `2.520` |
| **1フレーム時間（平均 ± SD）** [ms] | `2.022 ± 0.448` | `3.179 ± 0.738` | `2.668 ± 0.658` |
| **1フレーム時間（P95 / P99）** [ms] | `2.820 / 3.334` | `4.390 / 5.166` | `3.796 / 4.307` |
| **フレームレート（実測平均 / 中央値換算）** [fps] | **`494.61 / 522.38`** | `314.61 / 328.88` | `374.83 / 396.76` |
| **GPU 処理時間（中央値）** [ms] | **`1.845`** | `2.972` | `2.468` |
| **GPU 処理時間（平均 ± SD）** [ms] | `1.895 ± 0.403` | `3.089 ± 0.639` | `2.592 ± 0.590` |
| **CPU `Unity Main Thread`（中央値）** [ms] | **`0.932`** | `1.208` | `1.166` |
| **CPU `UnityGfxDeviceWorker`（中央値）** [ms] | **`1.398`** | `2.420` | `1.934` |

<details>
<summary>RenderDoc（`EventGPUDuration` / 10 フレーム単独実行時間，両眼合計）工程別内訳</summary>

数値は **中央値（平均 ± 標準偏差）** [ms] です（`warmup=1`, `replay=3` 回中央値）。

| GPU 処理工程 | オクルージョン OFF<br>（通常 URP） | 最適化なし<br>（全画素探索） | 最適化あり<br>（提案手法） |
|:---|---:|---:|---:|
| **視覚描画 + SRD 立体視合成** (`Draw_And_SRD_Total`) | `1.069` (`1.080 ± 0.034`) | `1.027` (`1.036 ± 0.030`) | `1.027` (`1.036 ± 0.032`) |
| **HCD 触覚衝突判定合計** (`HCD_HapticsCollision_Total`) | `0.672` (`0.790 ± 0.352`) | `0.673` (`0.912 ± 0.489`) | `0.339` (`0.612 ± 0.548`) |
| 　└ `HCD_CheckCollisionMesh` | `0.637` (`0.754 ± 0.346`) | `0.644` (`0.879 ± 0.484`) | `0.312` (`0.582 ± 0.542`) |
| **RealSense 点群統合** (`RsMergePoints`) | `0.028` (`0.028 ± 0.001`) | `0.028` (`0.028 ± 0.001`) | `0.028` (`0.028 ± 0.001`) |
| **PCD 遮蔽処理合計** (`PCD_Occlusion_Pipeline_Total`) | **`0.000`** | `2.327` (`2.342 ± 0.057`) | `0.843` (`0.851 ± 0.025`) |
| 　└ `ComputeOcclusion`（遮蔽判定コア） | **`0.000`** | `1.666` (`1.681 ± 0.046`) | `0.189` (`0.192 ± 0.016`) |
| 　└ 前処理・密度・LOD・深度ピラミッド | **`0.000`** | `0.660` (`0.662 ± 0.012`) | `0.655` (`0.658 ± 0.010`) |
| **その他**（Clear / Copy / Present・Skinning） | `0.067` | `0.050` | `0.048` |
| **全 GPU イベント合計** | **`1.838`** (`1.966 ± 0.345`) | `4.108` (`4.368 ± 0.540`) | `2.354` (`2.575 ± 0.548`) |

* 通常 URP（`1.914 ms`）に対する提案手法（`2.520 ms`）の追加コストは実動作中央値で **`+0.606 ms`** に収まります（最適化なしでは `+1.127 ms`）。
* **`ComputeOcclusion` の短縮幅が RenderDoc（`-1.477 ms`）と Nsight Systems（`-0.51 ms` 相当）で異なる理由**: RenderDoc の `EventGPUDuration` リプレイ計測ではイベント分離・同期挿入に伴うキャッシュ挙動や計測環境の差異が、全画素（`1,659` 万画素）へ高密度なメモリ参照を行う最適化なし条件の `ComputeOcclusion` に強く表れるためです（実連続動作時の他工程との並列オーバーラップも一部寄与します）。絶対的なフレーム時間短縮量は **Nsight Systems**、工程ごとの寄与切り分けは **RenderDoc** で評価してください。

</details>

---

## 5. デバッグ・留意事項

### 5.1 統制ログシステム (`AppLogManager`) との連携

* Spec Profiling および RenderDoc ツール群自体には `[AppLoggable]` 属性や `AppLogManager` サブトリガーは登録していません。
* 本番・計測用途で Unity 標準ログ出力自体を抑止したい場合は、`SpecProfilingSettings.muteUnityLoggerDuringSpec` を有効化することで `Debug.unityLogger.logEnabled` を一時的に `false` へ切り替えられます。
* ランタイム各モジュールのログ制御仕様については、[Logging.md](./Logging.md) を参照してください。

### 5.2 Enter Play Mode (`Disable Domain Reload`) 運用時の留意事項

* `ProjectSettings/EditorSettings.asset` では `m_EnterPlayModeOptionsEnabled: 1` および `m_EnterPlayModeOptions: 1`（`Reload Domain: OFF` / `Reload Scene: ON`）を設定しています。
* この設定により Play 開始時の Domain Reload が省略され高速化しますが、C# の `static` フィールド・イベント・キャッシュは Play 終了後もメモリ上に残ります。
* 新規クラスに可変な `static` 状態を追加する場合は、`OnDestroy` / `OnDisable` での確実なクリア、または `[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]` による明示的な初期化を実装してください。

<details>
<summary>トラブルシューティング</summary>

1. **`RenderDoc Capture Window` で `RenderDoc Loaded` が無効のままになる場合**:
   * Unity Hub から直接起動すると `-load-renderdoc` が付与されないため、必ず `Tools/LaunchUnityWithRenderDoc.bat` から起動してください。
   * `UNITY_EDITOR_EXE` 環境変数を設定すると任意の `Unity.exe` パスを指定できます。
2. **Standalone ビルドで本来残したいオブジェクトが非表示になる場合**:
   * `SpecProfilingSettings.asset` の `disabledGameObjectNames` / `disableEvaluationCameras` / `disableDebugOnlyRoot` を調整するか、起動時に `-no-spec-mode` を付与して切り分けてください。
3. **2 回目以降の Play で `static` 状態起因の不具合が出た場合**:
   * 一時切り分けとして `Edit -> Project Settings -> Editor -> Enter Play Mode Settings` で `Reload Domain` を有効に戻すか、対象クラスの `static` フィールドを `SubsystemRegistration` でリセットしてください。

</details>

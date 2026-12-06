using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// 触覚定位の曖昧域の調査（恒常法・3パターン予備）。
/// 1回の実行 = 1パターン。208試行（側2 × 水準26 × 視覚2 × 繰り返し2）。
/// 触覚の出力は IAmbiguityHaptics 経由（MultiAUTD3Controller は AmbiguityMultiAUTD3Haptics が担当）。
/// </summary>
public class AmbiguityTask : MonoBehaviour
{
    private enum Phase { Setup, AlignWait, Measuring, Confirm, Running, Rest, Finished }
    public enum RunMode { Experiment, DebugSweep }

    /// <summary>強度の与え方（指示書 3.2）。値は従来のパターン番号 1〜3 と同じ（シーンの保存値と CSV の数値を保つため）。</summary>
    public enum IntensityPattern
    {
        [InspectorName("1：上下とも同じ強度で変化")] BothVary = 1,
        [InspectorName("2：手のひら側は固定、手の甲側だけ変化")] PalmFixed_BackVaries = 2,
        [InspectorName("3：手の甲側は固定、手のひら側だけ変化")] BackFixed_PalmVaries = 3,
    }

    [Header("被験者・パターン（開始前UIでも変更可）")]
    [Tooltip("P1, P2, ... （本人は S0）。氏名は入れない")]
    public string participant = "S0";
    [Tooltip("強度の与え方。2・3 のときの固定側の強度は、下の Fixed Value")]
    public IntensityPattern pattern = IntensityPattern.BothVary;
    [Tooltip("パターン2・3の固定側の強度")]
    [Range(0, 255)] public int fixedValue = 125;
    [Tooltip("0 = 被験者ラベルとパターンから自動で決める")]
    public int seed = 0;

    [Header("出力・視覚")]
    [Tooltip("IAmbiguityHaptics を実装した MonoBehaviour。未設定なら同じ GameObject から探し、無ければダミー出力")]
    [SerializeField] private MonoBehaviour hapticsBehaviour;
    [Tooltip("手のひら側に出す視覚刺激（仮実装）。視覚あり試行のみ SetActive(true)")]
    [SerializeField] private GameObject visualStimulus;
    [Tooltip("ONなら触覚終了と同時に視覚を消す。OFFなら視覚も触覚と同じ長さ（どちらも 1.0 s で同じ）")]
    public bool visualOffWithHaptics = true;

    [Header("時間（秒 / ms）")]
    public float fixationSec = 1.0f;
    public float hapticDurationSec = 1.0f;
    public float visualDelayMinMs = 0f;
    public float visualDelayMaxMs = 500f;
    public float responseWindowSec = 3.0f;
    public float itiMinSec = 1.5f;
    public float itiMaxSec = 2.5f;

    [Header("進行")]
    public int breakEvery = 40;
    [Tooltip("空なら persistentDataPath/AmbiguityLogs")]
    public string logDirectory = "";
    [Tooltip("現在の試行番号・側・水準・出力強度を Console に出す（本番では OFF）")]
    public bool debugLog = true;

    [Header("位置合わせ（palmTracker が未設定ならスキップして、すぐ試行を始める）")]
    [Tooltip("手の位置合わせ。Space で計測して焦点を固定する")]
    [SerializeField] private AmbiguityPalmTracker palmTracker;
    [Tooltip("位置合わせの間だけ、視覚刺激を表示する（目印と視覚刺激が同じオブジェクトのとき用）。試行が始まると、通常どおり試行ごとに出し入れする")]
    public bool showVisualDuringAlignment = true;
    [Tooltip("計測時間（この間に届いた点群フレームの中央値を使う）")]
    public float measureDurationSec = 0.5f;
    [Tooltip("有効な点群フレームがこの数未満なら計測失敗")]
    public int measureMinFrames = 3;

    [Header("被験者向け表示（SRD。未設定なら出さない）")]
    [SerializeField] private AmbiguityParticipantDisplay participantDisplay;
    [TextArea(2, 5)] public string participantAlignText = "準備中です。\n手を動かさずに、しばらくお待ちください。";
    [TextArea(4, 10)] public string instructionText =
        "これから、手に弱い振動が出ます。\n"
      + "振動が手のひら側（上）と手の甲側（下）のどちらから来たかを、感じたままキーで答えてください。\n"
      + "↑：手のひら側　↓：手の甲側　→：感じなかった\n"
      + "手は動かさず、画面中央の＋を見ていてください。\n"
      + "約3秒以内に答えてください。";
    [TextArea(2, 5)] public string restText = "休憩です。";
    [TextArea(2, 5)] public string finishText = "実験は終了しました。ありがとうございました。";

    [Header("実験者向け文言（PC画面）")]
    [TextArea(2, 4)] public string expAlignWait = "手のひらを上にして、目印の位置に手を置いてください。置いたら Space キーを押してください。";
    [TextArea(2, 4)] public string expAlignNotReady = "点群または AUTD に接続されていません。接続を確認してください。";
    [TextArea(2, 4)] public string expMeasuring = "計測中です。手を動かさないでください。";
    [TextArea(2, 4)] public string expMeasureFailed = "手の位置を読み取れませんでした。手を置き直して、Space キーを押してください。";
    [Tooltip("{0} = 手のひら高さ(m)")]
    [TextArea(2, 4)] public string expConfirm = "計測できました（手のひらの高さ: {0:F3} m）。\nEnter：実験を始める ／ Space：もう一度計測する";
    [Tooltip("{0} = 終了試行数, {1} = 全試行数")]
    [TextArea(2, 4)] public string expRest = "休憩です（{0}/{1}）。手の位置がずれていないか確認してください。\nEnter：続ける ／ Space：位置合わせをやり直す";

    [Header("実行モード")]
    [Tooltip("Experiment: 通常の実験。DebugSweep: 触覚が出ているかの動作確認。上→下→上→下…と交互に、最強から強度を下げながら提示する（回答・試行ログは記録しない。位置合わせは行う）")]
    public RunMode runMode = RunMode.Experiment;
    [Tooltip("DebugSweep の最初（最強）の強度")]
    [Range(0, 255)] public int debugStartLevel = 250;
    [Tooltip("DebugSweep で、側のペア（上・下）ごとに下げる強度の刻み")]
    [Range(1, 50)] public int debugLevelStep = 10;
    [Tooltip("DebugSweep で、提示と提示の間の待ち時間（秒）")]
    public float debugIntervalSec = 2.5f;

    [Header("刺激提示中の表示（被験者向け。SRD）")]
    [Tooltip("触覚の提示時間（Haptic Duration Sec）の間、被験者向け表示に出す文言。空なら出さない。強度 0（無音）の試行でも出す（提示区間の目印のため）")]
    [TextArea(1, 3)] public string stimulusText = "刺激提示中";
    [Tooltip("提示が終わって、回答を待っている間の文言。空なら何も出さない")]
    [TextArea(1, 3)] public string responseText = "";

    [Header("マスキングノイズ（未設定なら鳴らさない）")]
    [Tooltip("試行のまとまりの間は鳴らし続け、位置合わせ・休憩・終了では止める。DebugSweep の間も鳴らす")]
    [SerializeField] private AmbiguityMaskingNoise maskingNoise;

    [Header("実験者向け表示（Game ビューは SRD に出るため、既定では出さない）")]
    [Tooltip("ON なら Play 後すぐに開始する（Inspector の被験者・パターン設定を使う）。OFF なら Setup 画面（IMGUI）から開始")]
    public bool autoStart = true;
    [Tooltip("ON なら実験者向けの案内と Setup 画面を Game ビュー（IMGUI）に出す。Game ビューが SRD のときは OFF のままにする")]
    public bool showExperimenterGUI = false;
    [Tooltip("実験者向けの現在の案内（読み取り用）。Console にも同じ内容を出す。Play 中にこのオブジェクトを選択して見る")]
    [SerializeField, TextArea(2, 6)] private string experimenterStatus = "";

    private Phase _phase = Phase.Setup;
    private string _expMsgValue = "";
    private string _expMsg
    {
        get => _expMsgValue;
        set
        {
            if (value == _expMsgValue) return;
            _expMsgValue = value;
            experimenterStatus = value;
            if (!string.IsNullOrEmpty(value)) Debug.Log("[Ambiguity][実験者向け] " + value);
        }
    }
    private StreamWriter _alignWriter;
    private string _logPath, _alignPath;      // 終了時に Console へ表示する保存先
    private int _rowsWritten;                 // CSV に書き込んだ試行数
    private bool _finishedAll;                // 全試行を完了したか（false なら中断）
    private bool _summaryPrinted;
    private IAmbiguityHaptics _haptics;
    private List<AmbiguityTrial> _trials;
    private StreamWriter _writer;
    private System.Random _timingRng;
    private int _trialIndex;      // 実行中の試行（1始まり）
    private int _usedSeed;
    private string _status = "";
    private bool _showFixationValue;
    private bool _showFixation
    {
        get => _showFixationValue;
        set
        {
            _showFixationValue = value;
            if (participantDisplay != null) participantDisplay.ShowFixation(value);
        }
    }
    private string _setupParticipant, _setupSeedText, _setupFixedText;
    private int _setupPattern;

    // ------------------------------------------------------------------

    private void Awake()
    {
        _haptics = hapticsBehaviour as IAmbiguityHaptics;
        if (_haptics == null)
        {
            foreach (var mb in GetComponents<MonoBehaviour>())
                if (mb is IAmbiguityHaptics h) { _haptics = h; break; }
        }
        if (_haptics == null)
        {
            Debug.LogWarning("[Ambiguity] 触覚出力が未設定のため、ダミー出力（ログのみ）で動作します。");
            _haptics = gameObject.AddComponent<AmbiguityLogOnlyHaptics>();
        }

        // 回答キーの変更（Space → →）に伴う、旧文言からの移行。
        // 教示文はシーンに保存された値が優先されるため、旧い文言が残っていても、新しいキーの表記にそろえる
        if (!string.IsNullOrEmpty(instructionText))
            instructionText = instructionText.Replace("Space：感じなかった", "→：感じなかった");

        SetVisual(false);
        if (participantDisplay != null) { participantDisplay.ShowFixation(false); participantDisplay.ShowMessage(""); }
        _setupParticipant = participant;
        _setupPattern = (int)pattern;
        _setupSeedText = seed.ToString(CultureInfo.InvariantCulture);
        _setupFixedText = fixedValue.ToString(CultureInfo.InvariantCulture);
    }

    private void Start()
    {
        if (autoStart) StartExperiment();
    }

    private void OnDisable() => Shutdown();
    private void OnApplicationQuit() => Shutdown();

    private void Shutdown()
    {
        StopAllCoroutines();
        SetVisual(false);
        _haptics?.Stop();
        if (maskingNoise != null) maskingNoise.StopNoise();
        if (_writer != null)
        {
            try { _writer.Flush(); _writer.Dispose(); } catch { }
            _writer = null;
        }
        if (_alignWriter != null)
        {
            try { _alignWriter.Flush(); _alignWriter.Dispose(); } catch { }
            _alignWriter = null;
        }
        PrintSummary();
    }

    /// <summary>Play を止めたとき（または終了時）に、ログの保存先と記録した試行数を Console に1回だけ出す。</summary>
    private void PrintSummary()
    {
        if (_summaryPrinted || string.IsNullOrEmpty(_logPath)) return;   // ログを開いていない（デバッグモードなど）なら出さない
        _summaryPrinted = true;
        int total = _trials != null ? _trials.Count : 0;
        Debug.Log($"[Ambiguity] 終了: {(_finishedAll ? "全試行を完了" : "途中で終了")} / 記録した試行 {_rowsWritten}/{total}\n" +
                  $"  試行ログ: {_logPath}\n  位置合わせログ: {_alignPath}" +
                  (maskingNoise != null && maskingNoise.WasPlayed ? $"\n  マスキングノイズ: {maskingNoise.Describe()}" : ""));
    }

    // ------------------------------------------------------------------ UI

    private void OnGUI()
    {
        if (showExperimenterGUI) DrawExperimenterGUI();

        if (participantDisplay == null && _phase == Phase.Running && _showFixation)
        {
            var style = new GUIStyle(GUI.skin.label) { fontSize = 48, alignment = TextAnchor.MiddleCenter };
            GUI.Label(new Rect(0, 0, Screen.width, Screen.height), "+", style);
        }
    }

    private void DrawExperimenterGUI()
    {
        const int w = 420;
        var area = new Rect((Screen.width - w) / 2f, Screen.height * 0.25f, w, 400);
        GUILayout.BeginArea(area);
        switch (_phase)
        {
            case Phase.Setup:
                GUILayout.Label("触覚定位の曖昧域 実験");
                GUILayout.BeginHorizontal(); GUILayout.Label("被験者ラベル", GUILayout.Width(110));
                _setupParticipant = GUILayout.TextField(_setupParticipant); GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal(); GUILayout.Label("パターン", GUILayout.Width(110));
                _setupPattern = GUILayout.SelectionGrid(Mathf.Clamp(_setupPattern, 1, 3) - 1,
                    new[] { "1 同値", "2 手のひら固定", "3 甲固定" }, 3) + 1; GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal(); GUILayout.Label("固定値(0-255)", GUILayout.Width(110));
                _setupFixedText = GUILayout.TextField(_setupFixedText); GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal(); GUILayout.Label("シード(0=自動)", GUILayout.Width(110));
                _setupSeedText = GUILayout.TextField(_setupSeedText); GUILayout.EndHorizontal();
                if (GUILayout.Button("開始", GUILayout.Height(32))) BeginFromUi();
                break;
            case Phase.AlignWait:
            case Phase.Measuring:
            case Phase.Confirm:
            case Phase.Rest:
                GUILayout.Label(_expMsg);
                break;
            case Phase.Finished:
                GUILayout.Label("終了しました");
                break;
        }
        GUILayout.EndArea();

        if (!string.IsNullOrEmpty(_status) && debugLog)
            GUI.Label(new Rect(8, 8, 600, 24), _status);
    }

    private void BeginFromUi()
    {
        participant = SanitizeLabel(_setupParticipant);
        pattern = (IntensityPattern)Mathf.Clamp(_setupPattern, 1, 3);
        if (int.TryParse(_setupFixedText, out int f)) fixedValue = Mathf.Clamp(f, 0, 255);
        if (int.TryParse(_setupSeedText, out int s)) seed = s;
        StartExperiment();
    }

    // ------------------------------------------------------------------ 開始

    /// <summary>Inspector の設定で開始する（UI を使わない場合はこれを呼ぶ）。</summary>
    public void StartExperiment()
    {
        if (_phase != Phase.Setup) return;
        participant = SanitizeLabel(participant);

        if (runMode == RunMode.DebugSweep)
        {
            _timingRng = new System.Random();
            Debug.Log("[Ambiguity] デバッグモード（上下交互・最強から強度を下げる）を開始します。回答と試行ログは記録しません。");
            StartCoroutine(DebugMain());
            return;
        }

        _usedSeed = seed != 0 ? seed : AmbiguityTrialGenerator.DeriveSeed(participant, (int)pattern);
        _trials = AmbiguityTrialGenerator.Generate((int)pattern, fixedValue, _usedSeed, visualDelayMinMs, visualDelayMaxMs);

        string err = AmbiguityTrialGenerator.Validate(_trials, (int)pattern, fixedValue);
        if (err != null) { Debug.LogError("[Ambiguity] 試行リスト検証に失敗: " + err); return; }

        _timingRng = new System.Random(_usedSeed ^ 0x5A5A5A5A); // ITI 用（試行順序とは独立）
        OpenLog();
        StartCoroutine(Main());
    }

    private void OpenLog()
    {
        string dir = string.IsNullOrEmpty(logDirectory)
            ? Path.Combine(Application.persistentDataPath, "AmbiguityLogs") : logDirectory;
        Directory.CreateDirectory(dir);
        string name = $"{participant}_pattern{(int)pattern}_{DateTime.Now:yyyyMMdd_HHmmss}.csv";
        string path = Path.Combine(dir, name);
        _logPath = path;
        _writer = new StreamWriter(path, false, new UTF8Encoding(true)) { AutoFlush = true };
        _writer.WriteLine("participant,pattern,seed,trialIndex,side,level,outputIntensity,visual,visualDelayMs,response,rtMs,timestamp");
        _writer.Flush();
        Debug.Log("[Ambiguity] ログ: " + path);

        string alignPath = Path.Combine(dir, $"{participant}_pattern{(int)pattern}_{DateTime.Now:yyyyMMdd_HHmmss}_alignment.csv");
        _alignPath = alignPath;
        _alignWriter = new StreamWriter(alignPath, false, new UTF8Encoding(true)) { AutoFlush = true };
        _alignWriter.WriteLine("timestamp,trialsCompleted,success,palmY,upperX,upperY,upperZ,downX,downY,downZ");
        _alignWriter.Flush();
    }

    // ------------------------------------------------------------------ 進行

    private IEnumerator Main()
    {
        if (palmTracker != null) { yield return AlignRoutine(); SetVisual(false); }
        SetParticipantMessage("");
        _phase = Phase.Running;
        if (maskingNoise != null) maskingNoise.Play();
        yield return RunAll();
    }

    /// <summary>
    /// 動作確認用。上→下→上→下…と交互に、最強から強度を下げながら提示する。
    /// 回答は取らず、試行ログも残さない（位置合わせの記録のみ）。強度は指令値 0〜255 をそのまま使う（パターンの固定値は使わない）。
    /// </summary>
    private IEnumerator DebugMain()
    {
        if (palmTracker != null) { yield return AlignRoutine(); SetVisual(false); }
        SetParticipantMessage("");
        _phase = Phase.Running;
        if (maskingNoise != null) maskingNoise.Play();

        var levels = new List<int>();
        for (int l = Mathf.Clamp(debugStartLevel, 0, 255); l >= 0; l -= Mathf.Max(1, debugLevelStep)) levels.Add(l);
        if (levels.Count == 0 || levels[levels.Count - 1] != 0) levels.Add(0);   // 最後は無音

        var sides = new[] { AmbiguitySide.Upper, AmbiguitySide.Down };
        int total = levels.Count * sides.Length, n = 0;
        foreach (int level in levels)
        {
            foreach (var side in sides)
            {
                n++;
                _expMsg = $"[デバッグ] {n}/{total}: {(side == AmbiguitySide.Upper ? "上（手のひら側）" : "下（手の甲側）")} 強度 {level}";
                _showFixation = true;
                yield return WaitSeconds(fixationSec);

                _haptics.Present(side, level);
                SetParticipantMessage(stimulusText);
                yield return WaitSeconds(hapticDurationSec);

                _haptics.Stop();
                SetParticipantMessage("");
                _showFixation = false;
                yield return WaitSeconds(debugIntervalSec);
            }
        }

        if (maskingNoise != null) maskingNoise.StopNoise();
        _phase = Phase.Finished;
        _expMsg = "デバッグ終了";
        SetParticipantMessage(finishText);
        if (palmTracker != null) palmTracker.Unfreeze();
        _haptics.Stop();
    }

    /// <summary>
    /// AlignWait → (Space) → Measuring → 成功: Confirm → (Enter: 終了 / Space: 再計測)、失敗: AlignWait に戻る。
    /// </summary>
    private IEnumerator AlignRoutine()
    {
        string note = "";
        _showFixation = false;
        if (showVisualDuringAlignment) SetVisual(true);
        while (true)
        {
            // --- AlignWait ---
            _phase = Phase.AlignWait;
            SetParticipantMessage(participantAlignText);
            while (true)
            {
                bool ready = palmTracker.IsConnected && _haptics.IsReady;
                _expMsg = (string.IsNullOrEmpty(note) ? "" : note + "\n\n")
                        + (ready ? expAlignWait
                                 : $"{expAlignNotReady}\n（点群: {palmTracker.IsConnected} / AUTD: {_haptics.IsReady}）");
                if (ready && SpacePressed()) break;
                yield return null;
            }

            // --- Measuring（Confirm で Space なら、ここへ戻って再計測）---
            while (true)
            {
                _phase = Phase.Measuring;
                _expMsg = expMeasuring;
                bool ok = false, done = false;
                palmTracker.Measure(measureDurationSec, measureMinFrames, r => { ok = r; done = true; });
                while (!done) yield return null;
                LogAlignment(ok);

                if (!ok) { note = expMeasureFailed; break; }   // AlignWait に戻る
                note = "";

                // --- Confirm ---
                _phase = Phase.Confirm;
                SetParticipantMessage(instructionText);
                _expMsg = string.Format(expConfirm, palmTracker.PalmPoint.y);
                bool again = false;
                while (true)
                {
                    if (EnterPressed()) yield break;                 // 実験へ
                    if (SpacePressed()) { again = true; break; }     // 再計測
                    yield return null;
                }
                if (again) continue;
            }
        }
    }

    private IEnumerator RestRoutine()
    {
        _showFixation = false;
        _phase = Phase.Rest;
        if (maskingNoise != null) maskingNoise.StopNoise();   // 休憩では止める
        SetParticipantMessage(restText);
        _expMsg = string.Format(expRest, _trialIndex, _trials.Count);
        while (true)
        {
            if (EnterPressed()) break;
            if (palmTracker != null && SpacePressed())
            {
                yield return AlignRoutine();
                SetVisual(false);
                break;
            }
            yield return null;
        }
        SetParticipantMessage("");
        _phase = Phase.Running;
        if (maskingNoise != null) maskingNoise.Play();
    }

    private void SetParticipantMessage(string text)
    {
        if (participantDisplay != null) participantDisplay.ShowMessage(text);
    }

    private void LogAlignment(bool ok)
    {
        if (_alignWriter == null) return;
        var inv = CultureInfo.InvariantCulture;
        string pos = ",,,,,,";
        if (ok)
        {
            var u = palmTracker.UpperFocusPosition; var d = palmTracker.DownFocusPosition;
            pos = string.Join(",", palmTracker.PalmPoint.y.ToString("F4", inv),
                u.x.ToString("F4", inv), u.y.ToString("F4", inv), u.z.ToString("F4", inv),
                d.x.ToString("F4", inv), d.y.ToString("F4", inv), d.z.ToString("F4", inv));
        }
        _alignWriter.WriteLine(string.Join(",",
            DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff", inv), _trialIndex, ok ? 1 : 0, pos));
        _alignWriter.Flush();
    }

    private IEnumerator RunAll()
    {
        for (int i = 0; i < _trials.Count; i++)
        {
            _trialIndex = i + 1;
            yield return RunTrial(_trials[i]);

            bool last = _trialIndex == _trials.Count;
            if (!last && breakEvery > 0 && _trialIndex % breakEvery == 0)
                yield return RestRoutine();
        }
        _showFixation = false;
        _phase = Phase.Finished;
        _expMsg = "実験は終了しました。";
        SetParticipantMessage(finishText);
        if (palmTracker != null) palmTracker.Unfreeze();
        _haptics.Stop();
        _finishedAll = true;
        if (maskingNoise != null) maskingNoise.StopNoise();
        if (_writer != null) { _writer.Flush(); _writer.Dispose(); _writer = null; }
    }

    private IEnumerator RunTrial(AmbiguityTrial t)
    {
        _status = $"trial {_trialIndex}/{_trials.Count} side={t.side} level={t.level} out={t.outputIntensity} visual={t.visual}";
        if (debugLog) Debug.Log("[Ambiguity] " + _status);

        // 1. 注視・準備
        _showFixation = true;
        _haptics.Stop();
        SetVisual(false);
        yield return WaitSeconds(fixationSec);

        // 2. 触覚提示開始（t = 0）
        double t0 = Time.realtimeSinceStartupAsDouble;
        _haptics.Present(t.side, t.outputIntensity);
        SetParticipantMessage(stimulusText);   // 刺激提示中（強度 0 でも、提示区間の目印として出す）
        bool hapticOn = true;
        bool visualOn = false;
        double visualOnAt = t.visualDelayMs / 1000.0;
        double hapticOff = hapticDurationSec;
        // 視覚は触覚終了と同時に消す（既定）。そうでなければ触覚と同じ長さ＝開始から 1.0 s 提示
        double visualOffAt = visualOffWithHaptics ? hapticOff : visualOnAt + hapticDurationSec;

        string response = "none";
        double rtMs = double.NaN;

        // 3-4. 視覚の制御と回答受付（触覚開始から最大 responseWindowSec）
        while (true)
        {
            double now = Time.realtimeSinceStartupAsDouble - t0;

            if (t.visual && !visualOn && now >= visualOnAt && now < visualOffAt) { SetVisual(true); visualOn = true; }
            if (visualOn && now >= visualOffAt) { SetVisual(false); visualOn = false; }
            if (hapticOn && now >= hapticOff) { _haptics.Stop(); hapticOn = false; SetParticipantMessage(responseText); }

            if (TryReadResponse(out string r))
            {
                // 入力を取りこぼさないよう、押下を検出したフレームの時刻を RT とする
                rtMs = (Time.realtimeSinceStartupAsDouble - t0) * 1000.0;
                response = r;
                break;
            }
            if (now >= responseWindowSec) break;
            yield return null;
        }

        _haptics.Stop();   // 前の試行の出力を残さない
        SetVisual(false);
        SetParticipantMessage("");
        WriteRow(t, response, rtMs);

        // 5. 試行間隔
        _showFixation = false;
        double iti = itiMinSec + _timingRng.NextDouble() * (itiMaxSec - itiMinSec);
        yield return WaitSeconds((float)iti);
    }

    private static IEnumerator WaitSeconds(float sec)
    {
        double end = Time.realtimeSinceStartupAsDouble + sec;
        while (Time.realtimeSinceStartupAsDouble < end) yield return null;
    }

    private void SetVisual(bool on)
    {
        if (visualStimulus != null && visualStimulus.activeSelf != on) visualStimulus.SetActive(on);
    }

    // ------------------------------------------------------------------ ログ

    private void WriteRow(AmbiguityTrial t, string response, double rtMs)
    {
        if (_writer == null) return;
        var inv = CultureInfo.InvariantCulture;
        string rt = double.IsNaN(rtMs) ? "" : rtMs.ToString("F1", inv);
        _writer.WriteLine(string.Join(",",
            participant, (int)pattern, _usedSeed, _trialIndex,
            t.side.ToString().ToLowerInvariant(), t.level, t.outputIntensity,
            t.visual ? 1 : 0, t.visualDelayMs.ToString("F1", inv),
            response, rt, DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff", inv)));
        _writer.Flush();
        _rowsWritten++;
    }

    private static string SanitizeLabel(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "S0";
        var sb = new StringBuilder();
        foreach (char c in s.Trim())
            sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
        return sb.ToString();
    }

    // ------------------------------------------------------------------ 入力

    private static bool TryReadResponse(out string response)
    {
        response = null;
#if ENABLE_INPUT_SYSTEM
        var kb = Keyboard.current;
        if (kb == null) return false;
        if (kb.upArrowKey.wasPressedThisFrame) response = "up";
        else if (kb.downArrowKey.wasPressedThisFrame) response = "down";
        else if (kb.rightArrowKey.wasPressedThisFrame) response = "felt_nothing";
#else
        if (Input.GetKeyDown(KeyCode.UpArrow)) response = "up";
        else if (Input.GetKeyDown(KeyCode.DownArrow)) response = "down";
        else if (Input.GetKeyDown(KeyCode.RightArrow)) response = "felt_nothing";
#endif
        return response != null;
    }

    private static bool SpacePressed()
    {
#if ENABLE_INPUT_SYSTEM
        var kb = Keyboard.current;
        return kb != null && kb.spaceKey.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.Space);
#endif
    }

    private static bool EnterPressed()
    {
#if ENABLE_INPUT_SYSTEM
        var kb = Keyboard.current;
        return kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame);
#else
        return Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter);
#endif
    }

    // ------------------------------------------------------------------ 動作確認（仕様 10章）

    [ContextMenu("Self Check (全パターン)")]
    private void SelfCheck()
    {
        bool ok = true;
        for (int p = 1; p <= 3; p++)
        {
            int sd = AmbiguityTrialGenerator.DeriveSeed(participant, p);
            var a = AmbiguityTrialGenerator.Generate(p, fixedValue, sd, visualDelayMinMs, visualDelayMaxMs);
            var b = AmbiguityTrialGenerator.Generate(p, fixedValue, sd, visualDelayMinMs, visualDelayMaxMs);
            string err = AmbiguityTrialGenerator.Validate(a, p, fixedValue);
            bool same = a.Count == b.Count;
            for (int i = 0; same && i < a.Count; i++)
                same = a[i].side == b[i].side && a[i].level == b[i].level && a[i].visual == b[i].visual
                    && Mathf.Approximately(a[i].visualDelayMs, b[i].visualDelayMs);
            Debug.Log($"[Ambiguity SelfCheck] pattern {p}: n={a.Count} validate={(err ?? "OK")} 同シード再現={same}");
            ok &= err == null && same;
        }
        Debug.Log("[Ambiguity SelfCheck] " + (ok ? "ALL OK" : "FAILED"));
    }
}

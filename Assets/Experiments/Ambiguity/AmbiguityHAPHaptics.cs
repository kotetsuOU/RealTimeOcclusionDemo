using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// このプロジェクトの触覚系（HAP_AUTDHardwareController / IHAP_AUTDBackend、autd3-sdk 0.14.x）に
/// 接続する、AmbiguityTask 用の出力アダプタ。
/// 上グループ・下グループの片方だけを使って、手の面に 1 点の静止焦点を出す。
/// 強度 0〜255 は、既存の FociStm と同じ線形対応（255 = maxPascal Pa）で音圧に換算する。
/// </summary>
public class AmbiguityHAPHaptics : MonoBehaviour, IAmbiguityHaptics
{
    [Header("接続")]
    [SerializeField] private HAP_AUTDHardwareController hardware;

    [Header("焦点位置（手の中央付近）")]
    [Tooltip("手のひら面（手のひら側＝上）の焦点位置")]
    [SerializeField] private Transform upperFocus;
    [Tooltip("手の甲面（手の甲側＝下）の焦点位置")]
    [SerializeField] private Transform downFocus;

    [Header("デバイスグループ（AUTD3Device.ID）")]
    [Tooltip("上側（手のひら側へ照射）。MultiAUTD3Controller の既定は 0,1,6,7")]
    [SerializeField] private int[] upperDeviceIds = { 0, 1, 6, 7 };
    [Tooltip("下側（手の甲側へ照射）。MultiAUTD3Controller の既定は 2,3,4,5")]
    [SerializeField] private int[] downDeviceIds = { 2, 3, 4, 5 };

    [Header("出力")]
    [Tooltip("強度 255 に対応する音圧（Pa）。既存の FociStm の換算（Pa/10000*255）に合わせた値")]
    [SerializeField] private float maxPascal = 10000f;
    [Tooltip("AM 変調の周波数（Hz）")]
    [SerializeField] private float modulationFreq = 250f;

    [Header("診断")]
    [Tooltip("出力のたびに、側・強度・音圧・焦点位置・接続状態・競合コンポーネントの状態を Console に出す")]
    [SerializeField] private bool debugLog = true;

    [Header("単体テスト（Play 中に、このコンポーネントの右上メニューから実行）")]
    [Tooltip("テストで出す音圧（Pa）。DebugFocus（Maximize Duty）は 50000")]
    [SerializeField] private float testPascal = 50000f;
    [Tooltip("テストの提示時間（秒）")]
    [SerializeField] private float testDurationSec = 2f;
    [Tooltip("全デバイステスト用の焦点座標。DebugFocus で感じられた座標を入れる")]
    [SerializeField] private Vector3 testWorldPosition = new Vector3(0.411f, 0.2098f, 0.27f);

    [Tooltip("ON なら、数字キー 1〜4（テンキー可）でテスト A〜D を実行する。1=A 全8台・テスト座標 / 2=B 上グループ / 3=C 下グループ / 4=D 全8台・Upper Focus 位置。本番の実験中は OFF にする")]
    [SerializeField] private bool enableTestKeys = true;

    [Tooltip("テスト（数字キー・右クリックメニュー）の提示中だけ、マスキングノイズを鳴らす。未設定なら鳴らさない。実験の進行中（すでに鳴っているとき）は、そちらを優先して止めない")]
    [SerializeField] private AmbiguityMaskingNoise maskingNoise;

    [Tooltip("診断用。0 なら 1 回だけ送る。正の値なら、その間隔(ms)で同じ焦点を送り続ける（DebugFocus は約 25 ms ごとに送り続けている）")]
    [SerializeField] private float testResendIntervalMs = 0f;
    [Tooltip("診断用。振動子マスクの true/false の意味が逆だった場合に、反転して試す（上下の出し分けに影響。全デバイスのテストには影響しない）")]
    [SerializeField] private bool invertMask = false;

    [Header("競合回避")]
    [Tooltip("ON なら、同じ GameObject にある HAP_AUTDHapticsController（既存の焦点送信）を、実験中は自動で止める。下のリストが空でも効く")]
    [SerializeField] private bool autoDisableHapticsController = true;
    [Tooltip("実験中は止めたいコンポーネント（例: HAP_AUTDHapticsController、HAP_FoxBody/FootHapticsController など）。"
           + "これらが毎フレーム焦点を送ると、実験の出力が上書きされる")]
    [SerializeField] private MonoBehaviour[] disableWhileRunning;

    private bool[] _wasEnabled;
    private HAP_AUTDHapticsController _autoController;
    private bool _autoControllerWasEnabled;
    private bool _autoControllerHandled;

    private void Reset() => hardware = FindFirstObjectByType<HAP_AUTDHardwareController>();

    private void OnEnable()
    {
        if (disableWhileRunning != null)
        {
            _wasEnabled = new bool[disableWhileRunning.Length];
            for (int i = 0; i < disableWhileRunning.Length; i++)
            {
                if (disableWhileRunning[i] == null) continue;
                _wasEnabled[i] = disableWhileRunning[i].enabled;
                disableWhileRunning[i].enabled = false;
            }
        }
        Debug.Log($"[AmbiguityHAP] OnEnable: hardware={(hardware != null ? hardware.name : "null")} autoDisable={autoDisableHapticsController}");
        EnsureSetup();
    }

    /// <summary>
    /// 既存の焦点送信（HAP_AUTDHapticsController）の停止と、AM 変調（Sine）のオーバーライドを、確実に有効にする。
    /// 起動時だけでなく Present の直前にも呼ぶ（既存コントローラーが毎フレーム ClearModulationOverride することがあるため）。
    /// </summary>
    private void EnsureSetup()
    {
        if (hardware == null) return;

        if (autoDisableHapticsController)
        {
            if (_autoController == null)
            {
                _autoController = hardware.GetComponent<HAP_AUTDHapticsController>();
                if (_autoController == null) _autoController = FindFirstObjectByType<HAP_AUTDHapticsController>();
            }
            if (_autoController != null && _autoController.enabled)
            {
                if (!_autoControllerHandled)
                {
                    _autoControllerWasEnabled = true;
                    _autoControllerHandled = true;
                }
                _autoController.enabled = false;   // OnDisable で出力停止とオーバーライド解除が走る
                Debug.Log("[AmbiguityHAP] HAP_AUTDHapticsController を停止しました。");
            }
        }

        hardware.SetModulationOverride(ModulationMode.Sine, modulationFreq);
    }

    private void OnDisable()
    {
        _testRunning = false;
        Stop();
        if (_autoController != null && _autoControllerHandled) _autoController.enabled = _autoControllerWasEnabled;
        _autoControllerHandled = false;
        if (hardware != null) hardware.ClearModulationOverride();
        if (disableWhileRunning != null && _wasEnabled != null)
            for (int i = 0; i < disableWhileRunning.Length; i++)
                if (disableWhileRunning[i] != null) disableWhileRunning[i].enabled = _wasEnabled[i];
    }

    public bool IsReady => hardware != null && hardware.IsConnected;

    // ------------------------------------------------------------------ 外部（焦点の探索ツールなど）向けの窓口

    /// <summary>強度 255 に対応する音圧（Pa）</summary>
    public float MaxPascal => maxPascal;
    /// <summary>AM 変調の周波数（Hz）</summary>
    public float ModulationFreqHz => modulationFreq;
    public System.Collections.Generic.IReadOnlyList<int> UpperDeviceIds => upperDeviceIds;
    public System.Collections.Generic.IReadOnlyList<int> DownDeviceIds => downDeviceIds;

    /// <summary>シーン上の、全デバイスの ID</summary>
    public System.Collections.Generic.List<int> AllDeviceIds()
    {
        var ids = new System.Collections.Generic.List<int>();
        if (hardware != null) foreach (var d in hardware.ConnectedDevices) ids.Add(d.ID);
        return ids;
    }

    /// <summary>数字キーのテスト（1〜4）を有効／無効にする。他のツールとキーが重なるときに止める</summary>
    public void SetTestKeysEnabled(bool on) => enableTestKeys = on;

    /// <summary>
    /// 任意の位置・音圧・デバイス群で、焦点を1回送る。変調（Sine）と既存コントローラーの停止を、送る前に確認する。
    /// </summary>
    public bool SendAt(Vector3 position, float pascal, System.Collections.Generic.IReadOnlyList<int> ids)
    {
        var backend = hardware != null ? hardware.Backend : null;
        if (backend == null || !backend.IsConnected) return false;
        EnsureSetup();
        backend.SendGroupedSingleFocus(position, pascal, ids, hardware.ConnectedDevices, invertMask);
        return true;
    }

    public void Present(AmbiguitySide side, int intensity)
    {
        intensity = Mathf.Clamp(intensity, 0, 255);

        // 強度 0 は、焦点を 0 Pa で出すのではなく、出力そのものを止める（無音）
        if (intensity == 0) { Stop(); return; }

        var backend = hardware != null ? hardware.Backend : null;
        if (backend == null || !backend.IsConnected)
        {
            Debug.LogWarning("[AmbiguityHAP] AUTD に未接続のため出力しません。");
            return;
        }

        EnsureSetup();

        Transform focus = side == AmbiguitySide.Upper ? upperFocus : downFocus;
        if (focus == null)
        {
            Debug.LogWarning($"[AmbiguityHAP] {side} の焦点位置（Transform）が未設定です。");
            return;
        }

        int[] ids = side == AmbiguitySide.Upper ? upperDeviceIds : downDeviceIds;
        float pascal = intensity / 255f * maxPascal;

        if (debugLog)
        {
            var deviceIds = new System.Text.StringBuilder();
            foreach (var d in hardware.ConnectedDevices) deviceIds.Append(d.ID).Append(' ');
            string ctrlOn = _autoController == null ? "未検出" : _autoController.enabled.ToString();
            Debug.Log($"[AmbiguityHAP] Present side={side} intensity={intensity} pascal={pascal:F0} focus={focus.position.ToString("F3")} " +
                      $"useIds=[{string.Join(",", ids)}] sceneDeviceIds=[{deviceIds.ToString().Trim()}] connected={backend.IsConnected} " +
                      $"HAPController有効={ctrlOn} 変調={hardware.EffectiveModulationMode}/{hardware.EffectiveSineFrequency:F0}Hz(override={hardware.HasModulationOverride})");
        }
        backend.SendGroupedSingleFocus(focus.position, pascal, ids, hardware.ConnectedDevices, invertMask);
    }

    // ------------------------------------------------------------------ 単体テスト

    private bool _testRunning;

    private void Update()
    {
        if (!enableTestKeys) return;
        if (DigitPressed(1)) TestAllDevices();
        else if (DigitPressed(2)) TestUpper();
        else if (DigitPressed(3)) TestDown();
        else if (DigitPressed(4)) TestAllAtUpperFocus();
    }

    private static bool DigitPressed(int n)
    {
#if ENABLE_INPUT_SYSTEM
        var kb = Keyboard.current;
        if (kb == null) return false;
        switch (n)
        {
            case 1: return kb.digit1Key.wasPressedThisFrame || kb.numpad1Key.wasPressedThisFrame;
            case 2: return kb.digit2Key.wasPressedThisFrame || kb.numpad2Key.wasPressedThisFrame;
            case 3: return kb.digit3Key.wasPressedThisFrame || kb.numpad3Key.wasPressedThisFrame;
            case 4: return kb.digit4Key.wasPressedThisFrame || kb.numpad4Key.wasPressedThisFrame;
            default: return false;
        }
#else
        return Input.GetKeyDown(KeyCode.Alpha1 + (n - 1)) || Input.GetKeyDown(KeyCode.Keypad1 + (n - 1));
#endif
    }

    [ContextMenu("Test A: 全8台・テスト座標・テスト音圧（DebugFocus と同条件）")]
    private void TestAllDevices()
    {
        if (hardware == null) return;
        var ids = new System.Collections.Generic.List<int>();
        foreach (var d in hardware.ConnectedDevices) ids.Add(d.ID);
        StartCoroutine(TestRoutine("A 全デバイス", testWorldPosition, testPascal, ids));
    }

    [ContextMenu("Test B: 上グループのみ・Upper Focus 位置・テスト音圧")]
    private void TestUpper()
    {
        if (upperFocus == null) { Debug.LogWarning("[AmbiguityHAP][Test] Upper Focus が未設定"); return; }
        StartCoroutine(TestRoutine("B 上グループ", upperFocus.position, testPascal, new System.Collections.Generic.List<int>(upperDeviceIds)));
    }

    [ContextMenu("Test C: 下グループのみ・Down Focus 位置・テスト音圧")]
    private void TestDown()
    {
        if (downFocus == null) { Debug.LogWarning("[AmbiguityHAP][Test] Down Focus が未設定"); return; }
        StartCoroutine(TestRoutine("C 下グループ", downFocus.position, testPascal, new System.Collections.Generic.List<int>(downDeviceIds)));
    }

    [ContextMenu("Test D: 全8台・Upper Focus 位置・テスト音圧")]
    private void TestAllAtUpperFocus()
    {
        if (hardware == null || upperFocus == null) return;
        var ids = new System.Collections.Generic.List<int>();
        foreach (var d in hardware.ConnectedDevices) ids.Add(d.ID);
        StartCoroutine(TestRoutine("D 全デバイス・Upper Focus 位置", upperFocus.position, testPascal, ids));
    }

    private System.Collections.IEnumerator TestRoutine(string label, Vector3 pos, float pascal, System.Collections.Generic.List<int> ids)
    {
        var backend = hardware != null ? hardware.Backend : null;
        if (backend == null || !backend.IsConnected) { Debug.LogWarning("[AmbiguityHAP][Test] 未接続"); yield break; }
        if (_testRunning) { Debug.Log($"[AmbiguityHAP][Test] {label}: 別のテストを実行中のため無視しました"); yield break; }
        _testRunning = true;
        bool noiseStartedByTest = maskingNoise != null && !maskingNoise.IsPlaying;
        if (noiseStartedByTest) maskingNoise.Play();
        EnsureSetup();
        Debug.Log($"[AmbiguityHAP][Test] {label}: pos={pos.ToString("F3")} pascal={pascal:F0} ids=[{string.Join(",", ids)}] {testDurationSec:F1}s  変調={hardware.EffectiveModulationMode}/{hardware.EffectiveSineFrequency:F0}Hz");
        backend.SendGroupedSingleFocus(pos, pascal, ids, hardware.ConnectedDevices, invertMask);
        if (testResendIntervalMs > 0f)
        {
            float end = Time.realtimeSinceStartup + testDurationSec;
            while (Time.realtimeSinceStartup < end)
            {
                yield return new WaitForSecondsRealtime(testResendIntervalMs / 1000f);
                backend.SendGroupedSingleFocus(pos, pascal, ids, hardware.ConnectedDevices, invertMask);
            }
        }
        else
        {
            yield return new WaitForSecondsRealtime(testDurationSec);
        }
        Stop();
        if (noiseStartedByTest) maskingNoise.StopNoise();
        _testRunning = false;
        Debug.Log($"[AmbiguityHAP][Test] {label}: 終了");
    }

    public void Stop()
    {
        if (hardware == null) return;
        var backend = hardware.Backend;
        if (backend != null && backend.IsConnected) backend.SendNull();
    }
}

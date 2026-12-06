using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// 焦点と強度を、キーボードで自由に動かして、「感じる場所・強さ」を探すためのツール（実験とは別のシーンで使う）。
///
/// 焦点の位置は、実験と同じ基準からの相対（mm）で動かす：
///   上のみ   : 手のひら面
///   下のみ   : 手のひら面 − 手の厚み（Tracker の Hand Thickness）
///   全 8 台  : 手のひら面
/// 強度は 0〜255 の指令値で、実験と同じ換算（強度 ÷ 255 × Max Pascal）で、音圧にする。
///
/// 操作：
///   テンキー 4/6 : X（左/右）　8/5 : Z（前/奥）　9/3 : Y（上/下）　（矢印キー・PageUp/PageDown でも同じ）
///   + / - : 強度　　Shift = 粗く、Ctrl = 細かく
///   数字キー（列）1 : 上のみ　2 : 下のみ　3 : 全 8 台
///   Space : 出力 ON/OFF　　Enter : 現在の位置・強度を CSV に記録
///   R : 相対位置を 0 に戻す　　P : 手のひら面を計測して固定　　U : 固定を解除　　N : マスキングノイズ ON/OFF　　H : 画面表示の切り替え
/// </summary>
public class AmbiguityFocusExplorer : MonoBehaviour
{
    public enum Target { UpperOnly = 1, DownOnly = 2, AllDevices = 3 }

    [Header("接続")]
    [SerializeField] private AmbiguityHAPHaptics haptics;
    [Tooltip("手のひら面の高さを測る Tracker。未設定、または未計測のときは、下の Fallback Base を基準にする")]
    [SerializeField] private AmbiguityPalmTracker palmTracker;
    [Tooltip("任意。マスキングノイズ（N キーで ON/OFF）")]
    [SerializeField] private AmbiguityMaskingNoise maskingNoise;
    [Tooltip("手のひら面を測れていないときの、基準位置（UpperFocus など）")]
    [SerializeField] private Transform fallbackBase;

    [Header("記録")]
    [Tooltip("被験者ラベル（S0 など）。氏名は入れない")]
    public string participant = "S0";
    [Tooltip("空なら persistentDataPath/AmbiguityLogs")]
    public string logDirectory = "";

    [Header("操作の刻み")]
    [Tooltip("位置の刻み（mm）。通常 / Ctrl（細かく）/ Shift（粗く）")]
    [SerializeField] private float moveStepMm = 5f;
    [SerializeField] private float moveFineStepMm = 1f;
    [SerializeField] private float moveCoarseStepMm = 20f;
    [Tooltip("強度の刻み。通常 / Ctrl（細かく）/ Shift（粗く）")]
    [SerializeField] private int intensityStep = 10;
    [SerializeField] private int intensityFineStep = 1;
    [SerializeField] private int intensityCoarseStep = 25;
    [Tooltip("キーを押し続けたときの、繰り返しまでの待ち（秒）と、繰り返しの間隔（秒）")]
    [SerializeField] private float repeatDelaySec = 0.35f;
    [SerializeField] private float repeatIntervalSec = 0.07f;
    [Tooltip("矢印キーの向きが、体感と逆のときに反転する")]
    [SerializeField] private bool invertX = false;
    [SerializeField] private bool invertZ = false;

    [Header("状態（実行中に変わる）")]
    [SerializeField] private Target target = Target.UpperOnly;
    [Range(0, 255)] [SerializeField] private int intensity = 100;
    [Tooltip("基準位置からの相対（mm）")]
    [SerializeField] private Vector3 offsetMm = Vector3.zero;
    [SerializeField] private bool outputOn = false;
    [SerializeField] private bool showHud = true;
    [SerializeField, TextArea(4, 10)] private string status = "";

    private enum K { Left, Right, Up, Down, PageUp, PageDown, Num4, Num6, Num8, Num5, Num9, Num3, Plus, Minus, Space, Enter, R, P, U, N, H, D1, D2, D3, Shift, Ctrl }

    private readonly float[] _next = new float[8];
    private StreamWriter _writer;
    private string _logPath;
    private int _rows;
    private string _lastMessage = "";

    // ------------------------------------------------------------------

    private void Awake()
    {
        // 数字キー 1〜3 を、ここで使うので、アダプタのテストキー（1〜4）と重ならないようにする
        if (haptics != null) haptics.SetTestKeysEnabled(false);
    }

    private void OnEnable() => Refresh(false);

    private void OnDisable() => Shutdown();
    private void OnApplicationQuit() => Shutdown();

    private void Shutdown()
    {
        if (haptics != null) haptics.Stop();
        if (maskingNoise != null) maskingNoise.StopNoise();
        if (_writer != null)
        {
            try { _writer.Flush(); _writer.Dispose(); } catch { }
            _writer = null;
            Debug.Log($"[Explorer] 終了: 記録 {_rows} 件 → {_logPath}");
        }
    }

    private void Update()
    {
        bool changed = false;

        // 対象の切り替え
        if (Check(K.D1, true)) { target = Target.UpperOnly; changed = true; }
        else if (Check(K.D2, true)) { target = Target.DownOnly; changed = true; }
        else if (Check(K.D3, true)) { target = Target.AllDevices; changed = true; }

        // 位置
        float mm = Check(K.Shift, false) ? moveCoarseStepMm : Check(K.Ctrl, false) ? moveFineStepMm : moveStepMm;
        float sx = invertX ? -1f : 1f, sz = invertZ ? -1f : 1f;
        if (Fire(K.Right, K.Num6, 0))    { offsetMm.x += sx * mm; changed = true; }
        if (Fire(K.Left, K.Num4, 1))     { offsetMm.x -= sx * mm; changed = true; }
        if (Fire(K.Up, K.Num8, 2))       { offsetMm.z += sz * mm; changed = true; }
        if (Fire(K.Down, K.Num5, 3))     { offsetMm.z -= sz * mm; changed = true; }
        if (Fire(K.PageUp, K.Num9, 4))   { offsetMm.y += mm; changed = true; }
        if (Fire(K.PageDown, K.Num3, 5)) { offsetMm.y -= mm; changed = true; }

        // 強度
        int step = Check(K.Shift, false) ? intensityCoarseStep : Check(K.Ctrl, false) ? intensityFineStep : intensityStep;
        if (Fire(K.Plus, 6))  { intensity = Mathf.Clamp(intensity + step, 0, 255); changed = true; }
        if (Fire(K.Minus, 7)) { intensity = Mathf.Clamp(intensity - step, 0, 255); changed = true; }

        // その他
        if (Check(K.R, true)) { offsetMm = Vector3.zero; changed = true; }
        if (Check(K.Space, true))
        {
            outputOn = !outputOn;
            changed = true;
            _lastMessage = outputOn ? "出力 ON" : "出力 OFF";
        }
        if (Check(K.Enter, true)) Record();
        if (Check(K.P, true) && palmTracker != null)
        {
            _lastMessage = "手のひら面を計測中…（手を動かさないで）";
            palmTracker.Measure(0.5f, 3, ok =>
            {
                _lastMessage = ok ? "手のひら面を計測して固定しました" : "計測に失敗しました（点が足りません）";
                Refresh(outputOn);
            });
        }
        if (Check(K.U, true) && palmTracker != null) { palmTracker.Unfreeze(); _lastMessage = "固定を解除（手のひら面を連続で追従）"; changed = true; }
        if (Check(K.N, true) && maskingNoise != null)
        {
            if (maskingNoise.IsPlaying) maskingNoise.StopNoise(); else maskingNoise.Play();
            _lastMessage = maskingNoise.IsPlaying ? "ノイズ ON" : "ノイズ OFF";
            changed = true;
        }
        if (Check(K.H, true)) showHud = !showHud;

        if (changed) Refresh(true);
    }

    // ------------------------------------------------------------------ 出力

    private Vector3? BaseFor(Target t)
    {
        if (palmTracker != null && palmTracker.HasPalm)
            return t == Target.DownOnly ? palmTracker.DownFocusPosition : palmTracker.UpperFocusPosition;
        if (fallbackBase != null) return fallbackBase.position;
        return null;
    }

    private Vector3? WorldPosition()
    {
        var b = BaseFor(target);
        return b.HasValue ? b.Value + offsetMm / 1000f : (Vector3?)null;
    }

    private float Pascal() => haptics != null ? intensity / 255f * haptics.MaxPascal : 0f;

    private void Refresh(bool send)
    {
        if (send && haptics != null)
        {
            var pos = WorldPosition();
            if (!outputOn || intensity <= 0)
            {
                haptics.Stop();   // 強度 0 は、焦点を 0 Pa で出さず、出力を止める
            }
            else if (!pos.HasValue)
            {
                _lastMessage = "基準位置がありません（P で手のひら面を計測、または Fallback Base を設定）";
                haptics.Stop();
            }
            else
            {
                System.Collections.Generic.IReadOnlyList<int> ids =
                    target == Target.UpperOnly ? haptics.UpperDeviceIds
                    : target == Target.DownOnly ? haptics.DownDeviceIds
                    : haptics.AllDeviceIds();
                if (!haptics.SendAt(pos.Value, Pascal(), ids))
                    _lastMessage = "AUTD に接続されていません";
            }
        }
        status = BuildStatus();
    }

    // ------------------------------------------------------------------ 表示

    private string BuildStatus()
    {
        var inv = CultureInfo.InvariantCulture;
        var pos = WorldPosition();
        var sb = new StringBuilder();
        sb.Append("対象: ").Append(target == Target.UpperOnly ? "上のみ（手のひら側）" : target == Target.DownOnly ? "下のみ（手の甲側）" : "全 8 台").Append('\n');
        sb.Append("強度: ").Append(intensity).Append("  音圧: ").Append(Pascal().ToString("F0", inv)).Append(" Pa  出力: ").Append(outputOn ? "ON" : "OFF").Append('\n');
        sb.Append("相対(mm): X=").Append(offsetMm.x.ToString("F0", inv)).Append(" Y=").Append(offsetMm.y.ToString("F0", inv)).Append(" Z=").Append(offsetMm.z.ToString("F0", inv)).Append('\n');
        sb.Append("ワールド(m): ").Append(pos.HasValue ? pos.Value.ToString("F3") : "（基準なし）").Append('\n');
        sb.Append("手のひら面: ").Append(palmTracker != null && palmTracker.HasPalm ? (palmTracker.IsFrozen ? "計測済み（固定）" : "連続追従") : "なし");
        if (!string.IsNullOrEmpty(_lastMessage)) sb.Append('\n').Append(_lastMessage);
        return sb.ToString();
    }

    private void OnGUI()
    {
        if (!showHud) return;
        const string help =
            "テンキー 4/6:X  8/5:Z  9/3:Y  +/-:強度  Shift:粗く Ctrl:細かく\n" +
            "1:上  2:下  3:全8台（数字列）  Space:出力ON/OFF  Enter:記録  R:相対を0に  P:手のひら計測  U:固定解除  N:ノイズ  H:表示";
        var style = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 16, wordWrap = true };
        GUI.Box(new Rect(10, 10, 760, 190), status + "\n\n" + help, style);
    }

    // ------------------------------------------------------------------ 記録

    private void Record()
    {
        var pos = WorldPosition();
        if (!pos.HasValue) { _lastMessage = "基準位置がないため記録できません"; Refresh(false); return; }
        if (_writer == null) OpenLog();

        var inv = CultureInfo.InvariantCulture;
        string palmY = palmTracker != null && palmTracker.HasPalm ? palmTracker.PalmPoint.y.ToString("F4", inv) : "";
        _writer.WriteLine(string.Join(",",
            DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff", inv),
            participant, target, intensity, Pascal().ToString("F0", inv),
            haptics != null ? haptics.ModulationFreqHz.ToString("F0", inv) : "",
            pos.Value.x.ToString("F4", inv), pos.Value.y.ToString("F4", inv), pos.Value.z.ToString("F4", inv),
            offsetMm.x.ToString("F1", inv), offsetMm.y.ToString("F1", inv), offsetMm.z.ToString("F1", inv),
            palmY, maskingNoise != null && maskingNoise.IsPlaying ? 1 : 0, outputOn ? 1 : 0));
        _writer.Flush();
        _rows++;
        _lastMessage = $"記録しました（{_rows} 件目）";
        Debug.Log($"[Explorer] 記録 {_rows}: target={target} intensity={intensity} pos={pos.Value.ToString("F4")} offsetMm={offsetMm.ToString("F1")}");
        Refresh(false);
    }

    private void OpenLog()
    {
        string dir = string.IsNullOrEmpty(logDirectory) ? Path.Combine(Application.persistentDataPath, "AmbiguityLogs") : logDirectory;
        Directory.CreateDirectory(dir);
        string label = string.IsNullOrWhiteSpace(participant) ? "S0" : participant.Trim();
        _logPath = Path.Combine(dir, $"explore_{label}_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        _writer = new StreamWriter(_logPath, false, new UTF8Encoding(true)) { AutoFlush = true };
        _writer.WriteLine("timestamp,participant,target,intensity,pascal,modulationHz,worldX,worldY,worldZ,offsetXmm,offsetYmm,offsetZmm,palmY,noiseOn,outputOn");
        _writer.Flush();
        Debug.Log("[Explorer] ログ: " + _logPath);
    }

    // ------------------------------------------------------------------ 入力

    /// <summary>押した瞬間は即実行。押し続けると、一定の待ちのあと、一定間隔で繰り返す。</summary>
    private bool Fire(K k, int slot) => Fire(k, k, slot);

    /// <summary>2つのキー（例: 矢印キーとテンキー）の、どちらでも同じ動作にする。</summary>
    private bool Fire(K a, K b, int slot)
    {
        float now = Time.unscaledTime;
        if (Check(a, true) || Check(b, true)) { _next[slot] = now + repeatDelaySec; return true; }
        if ((Check(a, false) || Check(b, false)) && now >= _next[slot]) { _next[slot] = now + repeatIntervalSec; return true; }
        return false;
    }

    private static bool Check(K k, bool edge)
    {
#if ENABLE_INPUT_SYSTEM
        var kb = Keyboard.current;
        if (kb == null) return false;
        bool B(UnityEngine.InputSystem.Controls.ButtonControl c) => edge ? c.wasPressedThisFrame : c.isPressed;
        switch (k)
        {
            case K.Left: return B(kb.leftArrowKey);
            case K.Right: return B(kb.rightArrowKey);
            case K.Up: return B(kb.upArrowKey);
            case K.Down: return B(kb.downArrowKey);
            case K.PageUp: return B(kb.pageUpKey);
            case K.PageDown: return B(kb.pageDownKey);
            case K.Num4: return B(kb.numpad4Key);
            case K.Num6: return B(kb.numpad6Key);
            case K.Num8: return B(kb.numpad8Key);
            case K.Num5: return B(kb.numpad5Key);
            case K.Num9: return B(kb.numpad9Key);
            case K.Num3: return B(kb.numpad3Key);
            case K.Plus: return B(kb.equalsKey) || B(kb.numpadPlusKey);
            case K.Minus: return B(kb.minusKey) || B(kb.numpadMinusKey);
            case K.Space: return B(kb.spaceKey);
            case K.Enter: return B(kb.enterKey) || B(kb.numpadEnterKey);
            case K.R: return B(kb.rKey);
            case K.P: return B(kb.pKey);
            case K.U: return B(kb.uKey);
            case K.N: return B(kb.nKey);
            case K.H: return B(kb.hKey);
            case K.D1: return B(kb.digit1Key);   // 数字キーの列だけ（テンキーの 3 は Y に使う）
            case K.D2: return B(kb.digit2Key);
            case K.D3: return B(kb.digit3Key);
            case K.Shift: return B(kb.leftShiftKey) || B(kb.rightShiftKey);
            case K.Ctrl: return B(kb.leftCtrlKey) || B(kb.rightCtrlKey);
            default: return false;
        }
#else
        bool B(KeyCode c) => edge ? Input.GetKeyDown(c) : Input.GetKey(c);
        switch (k)
        {
            case K.Left: return B(KeyCode.LeftArrow);
            case K.Right: return B(KeyCode.RightArrow);
            case K.Up: return B(KeyCode.UpArrow);
            case K.Down: return B(KeyCode.DownArrow);
            case K.PageUp: return B(KeyCode.PageUp);
            case K.PageDown: return B(KeyCode.PageDown);
            case K.Num4: return B(KeyCode.Keypad4);
            case K.Num6: return B(KeyCode.Keypad6);
            case K.Num8: return B(KeyCode.Keypad8);
            case K.Num5: return B(KeyCode.Keypad5);
            case K.Num9: return B(KeyCode.Keypad9);
            case K.Num3: return B(KeyCode.Keypad3);
            case K.Plus: return B(KeyCode.Equals) || B(KeyCode.Plus) || B(KeyCode.KeypadPlus);
            case K.Minus: return B(KeyCode.Minus) || B(KeyCode.KeypadMinus);
            case K.Space: return B(KeyCode.Space);
            case K.Enter: return B(KeyCode.Return) || B(KeyCode.KeypadEnter);
            case K.R: return B(KeyCode.R);
            case K.P: return B(KeyCode.P);
            case K.U: return B(KeyCode.U);
            case K.N: return B(KeyCode.N);
            case K.H: return B(KeyCode.H);
            case K.D1: return B(KeyCode.Alpha1);
            case K.D2: return B(KeyCode.Alpha2);
            case K.D3: return B(KeyCode.Alpha3);
            case K.Shift: return B(KeyCode.LeftShift) || B(KeyCode.RightShift);
            case K.Ctrl: return B(KeyCode.LeftControl) || B(KeyCode.RightControl);
            default: return false;
        }
#endif
    }
}

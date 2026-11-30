using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Core.Logging;
using Features.Haptics.Core;
using Features.Haptics.Debug;

#nullable enable

/// <summary>
/// AUTD3デバイス群との物理接続、ハードウェア設定（Modulation, Silencer, Fan, Temperature）を管理するコントローラー。
/// 実際の通信・送信処理は登録されている <see cref="IHAP_AUTDBackend"/> に委譲します。
/// </summary>
public class HAP_AUTDHardwareController : MonoBehaviour
{
    [Header("Link Settings")]
    [Tooltip("AUTDデバイスとの接続方法を選択します")]
#if USE_AUTD3_LEGACY
    public AUTDLinkType linkType = AUTDLinkType.TwinCAT;
#else
    public AUTDLinkType linkType = AUTDLinkType.LAN;
#endif

    [Tooltip("SOEM使用時のネットワークアダプタ名（旧SDK用・必要であれば指定）")]
    public string soemAdapterName = "";

    [Tooltip("LAN (UDP/IPv6) 使用時のネットワークインタフェース名（空欄時は自動検出 Interface.Auto）")]
    public string lanInterfaceName = "";

    [Tooltip("Simulator 接続先アドレス（新SDK v0.14 既定: [::1]:44336）")]
    public string simulatorAddress = "[::1]:44336";

    [Header("Hardware Environment")]
    [Tooltip("環境温度（摂氏）。音速計算に使用され、焦点の正確さに影響します。室温に合わせてください。")]
    public float temperature = 25f;

    [Tooltip("デバイス冷却ファンのON/OFF。高出力で長時間使用する場合は ON にしてください。")]
    public bool enableFan = false;

    [Header("Modulation Settings")]
    [Tooltip("変調モード。\nSine: 指定周波数で明滅（ブーンという感触）。\nStatic: 連続出力（押される感触）。")]
    public ModulationMode modulationMode = ModulationMode.Sine;

    [Tooltip("サイン波の変調周波数 (Hz)。一般的に人間の皮膚は 150〜200Hz で最も感度が高くなります。")]
    public float sineFrequency = 150f;

    [Tooltip("定常波(Static)の振幅 (0.0〜1.0)。通常は1.0を使用します。")]
    public float staticAmplitude = 1.0f;

    [Header("Silencer Settings")]
    [Tooltip("サイレンサーのモード。可聴ノイズ（ジージー音）を減らします。\nFixedUpdateRate: 強度と位相のステップで指定。\nFixedCompletionTime: 完了時間で指定。")]
    public SilencerMode silencerMode = SilencerMode.FixedUpdateRate;

    [Tooltip("位相の変化ステップ。小さいほど静かになりますが、応答が遅れます。")]
    public ushort silencerStepPhase = 500;

    [Tooltip("振幅の変化ステップ。小さいほど静かになりますが、応答が遅れます。")]
    public ushort silencerStepAmplitude = 65535;

    private IHAP_AUTDBackend? _backend;
    public IHAP_AUTDBackend? Backend => _backend;

    // 実行時一時オーバーライド用状態（シリアライズ対象外・デバッグ単焦点モード等で使用）
    private bool _hasModulationOverride;
    private ModulationMode _overrideModulationMode = ModulationMode.Sine;
    private float _overrideSineFrequency = 150f;

    /// <summary>
    /// 実行時の変調オーバーライドが有効かどうか。
    /// </summary>
    public bool HasModulationOverride => _hasModulationOverride;

    /// <summary>
    /// オーバーライドを考慮した実効変調モード。
    /// </summary>
    public ModulationMode EffectiveModulationMode => _hasModulationOverride ? _overrideModulationMode : modulationMode;

    /// <summary>
    /// オーバーライドを考慮した実効サイン波変調周波数 (Hz)。
    /// </summary>
    public float EffectiveSineFrequency => _hasModulationOverride ? _overrideSineFrequency : sineFrequency;

    public List<AUTD3Device> ConnectedDevices { get; private set; } = new List<AUTD3Device>();
    public bool IsConnected => _backend != null && _backend.IsConnected;

    private async void Awake()
    {
        _backend = HAP_AUTDBackendRegistry.CreateBackend();
        if (_backend == null)
        {
            AppLogger.LogWarning(this, HAP_LogTriggers.TagLinkService, "No AUTD backend registered. Ultrasonic haptics will be disabled.");
            return;
        }

        ConnectedDevices = FindObjectsByType<AUTD3Device>(FindObjectsSortMode.None)
            .OrderBy(obj => obj.ID)
            .ToList();

        var debugDisabler = GetComponent<HAP_AUTDDebugDisabler>();
        if (debugDisabler == null) debugDisabler = GetComponentInParent<HAP_AUTDDebugDisabler>();
        if (debugDisabler == null) debugDisabler = FindAnyObjectByType<HAP_AUTDDebugDisabler>(FindObjectsInactive.Include);
        if (debugDisabler == null)
        {
            var hapticsCtrl = FindAnyObjectByType<HAP_AUTDHapticsController>(FindObjectsInactive.Include);
            if (hapticsCtrl != null) debugDisabler = hapticsCtrl.debugDisabler;
        }

        if (debugDisabler != null)
        {
            string mutedIds = string.Join(", ", ConnectedDevices.Where(d => debugDisabler.IsDisabled(d.ID)).Select(d => d.ID));
            AppLogger.Log(this, HAP_LogTriggers.TagLinkService,
                $"[HAP_Hardware] DebugDisabler detected: excludeFromConn={debugDisabler.excludeDisabledFromConnection}, mutedIDs=[{mutedIds}], totalDevices={ConnectedDevices.Count}");

            if (debugDisabler.AreAllDisabled(ConnectedDevices))
            {
                AppLogger.Log(this, HAP_LogTriggers.TagLinkService,
                    "[HAP_Hardware] All AUTD3 devices are muted by HAP_AUTDDebugDisabler. Skipping hardware connection.");
                return;
            }

            if (debugDisabler.excludeDisabledFromConnection)
            {
                int beforeCount = ConnectedDevices.Count;
                ConnectedDevices = ConnectedDevices
                    .Where(d => !debugDisabler.IsDisabled(d.ID))
                    .ToList();

                if (ConnectedDevices.Count != beforeCount)
                {
                    AppLogger.Log(this, HAP_LogTriggers.TagLinkService,
                        $"[HAP_Hardware] Excluded muted devices from connection: {beforeCount} -> {ConnectedDevices.Count} device(s).");
                }

                if (ConnectedDevices.Count == 0)
                {
                    AppLogger.Log(this, HAP_LogTriggers.TagLinkService,
                        "[HAP_Hardware] No enabled AUTD3 devices remain after mute filtering. Skipping hardware connection.");
                    return;
                }
            }
        }
        else
        {
            AppLogger.Log(this, HAP_LogTriggers.TagLinkService,
                "[HAP_Hardware] No HAP_AUTDDebugDisabler found in scene.");
        }

        string linkTarget = linkType switch
        {
            AUTDLinkType.SOEM => soemAdapterName,
            AUTDLinkType.Simulator => simulatorAddress,
            _ => lanInterfaceName
        };

        await _backend.OpenAsync(linkType, linkTarget, ConnectedDevices);

        if (_backend.IsConnected)
        {
            _backend.ApplyModulation(EffectiveModulationMode, EffectiveSineFrequency, staticAmplitude);
            _backend.ApplySilencer(silencerMode, silencerStepPhase, silencerStepAmplitude);
            _backend.ApplyFan(enableFan);
            _backend.ApplyTemperature(temperature);
        }
    }

    private void Update()
    {
        if (_backend == null || !_backend.IsConnected) return;

        _backend.ApplyModulation(EffectiveModulationMode, EffectiveSineFrequency, staticAmplitude);
        _backend.ApplySilencer(silencerMode, silencerStepPhase, silencerStepAmplitude);
        _backend.ApplyFan(enableFan);
        _backend.ApplyTemperature(temperature);
    }

    /// <summary>
    /// シリアライズ済みのシーン設定を書き換えずに、実行時のみ一時的な変調設定を適用します。
    /// </summary>
    public void SetModulationOverride(ModulationMode mode, float frequencyHz)
    {
        float clampedFreq = Mathf.Clamp(frequencyHz, 1f, 1999f);
        if (_hasModulationOverride &&
            _overrideModulationMode == mode &&
            Mathf.Approximately(_overrideSineFrequency, clampedFreq))
        {
            return;
        }

        _hasModulationOverride = true;
        _overrideModulationMode = mode;
        _overrideSineFrequency = clampedFreq;
        ApplyModulation();
    }

    /// <summary>
    /// 一時的な変調オーバーライドを解除し、シーン本来の変調設定へ復帰させます。
    /// </summary>
    public void ClearModulationOverride()
    {
        if (!_hasModulationOverride) return;

        _hasModulationOverride = false;
        ApplyModulation();
    }

    public void ApplyModulation() => _backend?.ApplyModulation(EffectiveModulationMode, EffectiveSineFrequency, staticAmplitude);
    public void ApplySilencer() => _backend?.ApplySilencer(silencerMode, silencerStepPhase, silencerStepAmplitude);
    public void ApplyFan() => _backend?.ApplyFan(enableFan);
    public void ApplyTemperature() => _backend?.ApplyTemperature(temperature);

    public void SetFan(bool on)
    {
        enableFan = on;
        ApplyFan();
    }

    public void SetNull()
    {
        _backend?.SendNull();
    }

    /// <summary>
    /// シーン上の <see cref="AUTD3Device"/> の現在 Transform をバックエンドの Geometry へ再反映します。
    /// </summary>
    public void RefreshDeviceGeometry()
    {
        if (_backend == null || !_backend.IsConnected) return;
        _backend.RefreshGeometry(ConnectedDevices);
    }

    private bool _isShuttingDown = false;

    private void OnEnable()
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
#endif
    }

    private void OnDisable()
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
#endif
    }

#if UNITY_EDITOR
    private void OnPlayModeStateChanged(UnityEditor.PlayModeStateChange state)
    {
        if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode)
        {
            ShutdownHardware();
        }
    }
#endif

    private void OnApplicationQuit()
    {
        ShutdownHardware();
    }

    private void OnDestroy()
    {
        ShutdownHardware();
    }

    /// <summary>
    /// AUTD3 ハードウェアの安全シャットダウン（ファン停止、サイレンサー無効化、超音波停止、接続切断）を実行します。
    /// Play 終了時やオブジェクト破棄時に確実に同期呼び出しされます。
    /// </summary>
    public void ShutdownHardware()
    {
        if (_isShuttingDown || _backend == null) return;
        _isShuttingDown = true;

        try
        {
            if (_backend.IsConnected)
            {
                _backend.SendNull();
                _backend.ApplyFan(false);
                _backend.ApplySilencer(SilencerMode.Disabled, 0, 0);
            }
            _backend.Dispose();
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning(this, HAP_LogTriggers.TagLinkService, $"[HardwareController] Error during shutdown: {ex.Message}");
        }
        finally
        {
            _backend = null;
        }
    }
}

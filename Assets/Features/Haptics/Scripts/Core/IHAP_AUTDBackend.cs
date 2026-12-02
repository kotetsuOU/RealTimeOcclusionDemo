using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

#nullable enable

namespace Features.Haptics.Core
{
    /// <summary>
    /// AUTD3 ハードウェアとの通信・設定・焦点送信を担当するバックエンドの抽象インターフェース。
    /// 旧 SDK (AUTD3Sharp v3.x) および 新 SDK (autd3-sdk 0.14.x) の具象実装がこれを実装します。
    /// </summary>
    public interface IHAP_AUTDBackend : IDisposable
    {
        /// <summary>バックエンドの識別名（例: "Legacy (AUTD3Sharp)", "Current (autd3-sdk 0.14.1)"）。</summary>
        string BackendName { get; }

        /// <summary>現在ハードウェアまたはシミュレータに接続中かどうか。</summary>
        bool IsConnected { get; }

        /// <summary>
        /// AUTD3 デバイスへの接続を開始します。
        /// </summary>
        /// <param name="linkType">接続リンク種別</param>
        /// <param name="linkTarget">接続先識別子（SOEM: アダプタ名, LAN: インタフェース名, Simulator: アドレス文字列）</param>
        /// <param name="devices">接続対象のデバイス一覧</param>
        Task OpenAsync(AUTDLinkType linkType, string linkTarget, IReadOnlyList<AUTD3Device> devices);

        /// <summary>
        /// デバイス接続を破棄・クローズします。
        /// </summary>
        Task CloseAsync();

        /// <summary>出力停止（Null）を送信します。</summary>
        void SendNull();

        /// <summary>変調（Modulation）設定を送信します。</summary>
        void ApplyModulation(ModulationMode mode, float sineFreq, float staticAmp);

        /// <summary>サイレンサー（Silencer）設定を送信します。</summary>
        void ApplySilencer(SilencerMode mode, ushort stepPhase, ushort stepAmp);

        /// <summary>冷却ファンの ON/OFF を適用します。</summary>
        void ApplyFan(bool enableFan);

        /// <summary>環境温度（音速計算用）を適用します。</summary>
        void ApplyTemperature(float temperature);

        /// <summary>
        /// 計算済みの焦点データ群を各デバイスへ送信します。
        /// </summary>
        void SendFoci(
            IReadOnlyList<HAP_FociGenerator.ClusterFociData> clusterData,
            IReadOnlyList<AUTD3Device> connectedDevices,
            HoloAlgorithm holoAlgorithm,
            bool enableDirectionalGrouping,
            float directionalAngleThreshold,
            float focusIntensityPascal,
            bool synchronousSend,
            HAP_AUTDPerformanceProfiler? profiler,
            HAP_AUTDDebugDisabler? debugDisabler = null,
            uint gspatRepeat = 20);

        /// <summary>
        /// 指定デバイス群だけを使って、1点の静止焦点を指定音圧（Pa）で出力します（実験用）。
        /// 指定外のデバイスの振動子は出力しません。未対応バックエンドでは何もしません。
        /// </summary>
        /// <param name="position">焦点のワールド座標</param>
        /// <param name="pascal">焦点の目標音圧（Pa）。0 以下は無音扱い（呼び出し側で SendNull を使うこと）</param>
        /// <param name="activeDeviceIds">出力に使う AUTD3Device.ID の一覧</param>
        /// <param name="connectedDevices">接続中のデバイス一覧（Geometry の並びと対応付ける）</param>
        /// <param name="invertMask">診断用。マスクの true/false の意味が逆だった場合に、反転して試す</param>
        void SendGroupedSingleFocus(
            Vector3 position,
            float pascal,
            IReadOnlyList<int> activeDeviceIds,
            IReadOnlyList<AUTD3Device> connectedDevices,
            bool invertMask = false)
        {
            UnityEngine.Debug.LogWarning($"[{BackendName}] SendGroupedSingleFocus is not supported by this backend.");
        }
    }
}

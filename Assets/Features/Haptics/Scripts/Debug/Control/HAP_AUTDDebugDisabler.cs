#nullable enable
using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// Debug用に、特定のAUTD3Deviceの出力をいかなる場合でも強制的に停止（Null出力）させる機能を提供します。
/// HAP_AUTDController と同じ GameObject にアタッチして使用します。
/// </summary>
[RequireComponent(typeof(HAP_AUTDHapticsController))]
public class HAP_AUTDDebugDisabler : MonoBehaviour
{
    [HideInInspector]
    public List<bool> disabledDevices = new List<bool>();

    [Tooltip("有効にすると、Mute したデバイスを起動時のハードウェア接続（OpenAsync）対象からも除外します。電源を切っているデバイスを Mute にする場合に有効にしてください。")]
    public bool excludeDisabledFromConnection = true;

    /// <summary>
    /// 指定されたデバイスIDが無効化されているかどうかを判定します。
    /// </summary>
    public bool IsDisabled(int deviceID)
    {
        if (deviceID >= 0 && deviceID < disabledDevices.Count)
        {
            return disabledDevices[deviceID];
        }
        return false;
    }

    /// <summary>
    /// 指定されたデバイス群のすべてが無効化（Mute）されているかどうかを判定します。
    /// </summary>
    public bool AreAllDisabled(IReadOnlyList<AUTD3Device>? devices)
    {
        if (devices == null || devices.Count == 0) return false;

        for (int i = 0; i < devices.Count; i++)
        {
            var dev = devices[i];
            if (dev != null && !IsDisabled(dev.ID))
            {
                return false;
            }
        }
        return true;
    }
}

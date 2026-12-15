using UnityEngine;
using UnityEditor;

#nullable enable

/// <summary>
/// 【実験用コントロールダッシュボード】（EditorWindow）
/// Unity Editor メニュー Tools -> EXP -> 実験コントロールパネル から開けます。
/// <para>
/// 描画ロジックは <see cref="EXP_ControlPanelDrawer"/> にモジュール化・分離されています。
/// </para>
/// </summary>
public class EXP_ExperimentControlWindow : EditorWindow
{
    [MenuItem("Tools/EXP/実験コントロールパネル")]
    [MenuItem("Tools/EXP/Experiment Control Panel")]
    public static void OpenWindow()
    {
        var window = GetWindow<EXP_ExperimentControlWindow>("実験コントロールパネル");
        window.minSize = new Vector2(460, 640);
        window.Show();
    }

    private EXP_ExperimentManager? _cachedManager;

    private void OnEnable()
    {
        RefreshManagerReference();
    }

    private void OnFocus()
    {
        if (_cachedManager == null)
        {
            RefreshManagerReference();
        }
    }

    private void OnHierarchyChange()
    {
        if (_cachedManager == null)
        {
            RefreshManagerReference();
            Repaint();
        }
    }

    private void OnInspectorUpdate()
    {
        // Play 中のみ約 10Hz で状態を更新し、不要な毎フレーム全再描画を抑止する
        if (Application.isPlaying)
        {
            Repaint();
        }
    }

    private void RefreshManagerReference()
    {
        _cachedManager = Object.FindAnyObjectByType<EXP_ExperimentManager>();
    }

    void OnGUI()
    {
        if (_cachedManager == null)
        {
            RefreshManagerReference();
        }
        if (_cachedManager == null)
        {
            EditorGUILayout.HelpBox("❌ シーン内に EXP_ExperimentManager が見つかりません。ヒエラルキーを確認してください。", UnityEditor.MessageType.Error);
            return;
        }

        EXP_ControlPanelDrawer.DrawDashboard(_cachedManager, isEditorWindow: true);
    }
}

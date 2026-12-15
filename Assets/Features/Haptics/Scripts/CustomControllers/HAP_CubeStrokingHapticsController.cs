using System.Collections.Generic;
using UnityEngine;
using Features.Haptics.Debug;
using Features.Haptics.Processors;

#nullable enable

/// <summary>
/// 立方体（静的・動的）を対象に、上面や任意点を中心とした球表面と手実測点群重心との距離を判定し、
/// 条件を満たす点群重心位置に時分割（STM）で超音波焦点を形成する撫で動作向けコントローラー。
/// 距離評価・焦点生成・Gizmo描画・診断出力は各専任クラスへ委譲します。
/// </summary>
public class HAP_CubeStrokingHapticsController : HAP_BaseObjectHapticsController
{
    [Header("Stroking Sphere Settings")]
    [Tooltip("各ターゲット点を中心に設定する球の半径（メートル）。デフォルト 0.01m = 10mm。")]
    [Min(0.0001f)]
    public float sphereRadius = 0.01f;

    [Tooltip("球表面と手点群重心との許容距離しきい値（メートル）。デフォルト 0.01m = 10mm。")]
    [Min(0f)]
    public float surfaceDistanceThreshold = 0.01f;

    [Tooltip("球表面との距離判定方式。UnsignedSurfaceDistance は |d - R| <= D、IncludeInterior は max(0, d - R) <= D。")]
    public SphereSurfaceDistanceMode surfaceDistanceMode = SphereSurfaceDistanceMode.UnsignedSurfaceDistance;

    [Tooltip("STM 焦点として採用するクラスタの選択方式。PerSphereClosestCluster で各離散球につき最近傍の1点のみを時分割対象にします。")]
    public StrokingFocusSelectionMode focusSelectionMode = StrokingFocusSelectionMode.PerSphereClosestCluster;

    [Tooltip("同時に時分割（STM）へ送る最大焦点数。最大4点に抑えることで各点の音圧・知覚強度を維持します（デフォルト: 4）。")]
    [Min(1)]
    public int maxFocusCount = 4;

    [Header("Single-Point STM Settings")]
    [Tooltip("有効時、ヒット点が1点のみのときに微小円軌道 STM を生成します（1フレームだと静的 Holo にフォールバックして無変調になるのを防ぎます）。")]
    public bool enableSinglePointCircleSTM = true;

    [Tooltip("1点ヒット時の微小円 STM 半径（メートル）。デフォルト 0.004m = 4mm。")]
    [Min(0.0005f)]
    public float singlePointSTMRadius = 0.004f;

    [Tooltip("1点ヒット時の微小円 STM サンプル点数（2以上）。")]
    [Range(2, 32)]
    public int singlePointSTMSamples = 12;

    [Header("Cube Sphere Point Source")]
    [Tooltip("球中心点の生成ソース。TopSurfaceGrid で立方体上面に自動グリッド配置、CustomTransforms で任意Transformを使用します。")]
    public CubeSpherePointSourceMode pointSourceMode = CubeSpherePointSourceMode.TopSurfaceGrid;

    [Tooltip("立方体のローカルサイズ取得に優先使用する BoxCollider（未指定時は自身から自動取得）。")]
    public BoxCollider? targetBoxCollider;

    [Tooltip("BoxCollider がない場合に参照する MeshFilter（未指定時は自身から自動取得）。")]
    public MeshFilter? targetMeshFilter;

    [Tooltip("BoxCollider / MeshFilter が存在しない場合に使用する立方体のローカルサイズ（メートル）。")]
    public Vector3 manualCubeSize = new Vector3(0.1f, 0.1f, 0.1f);

    [Tooltip("上面グリッドの X 方向分割数。")]
    [Min(1)]
    public int gridCountX = 3;

    [Tooltip("上面グリッドの Z 方向分割数。")]
    [Min(1)]
    public int gridCountZ = 3;

    [Tooltip("上面グリッドの辺縁からの内側余白（ローカルメートル）。")]
    [Min(0f)]
    public float surfaceInset = 0.01f;

    [Tooltip("上面（+Y）に対する球中心の法線方向オフセット（ローカルメートル）。")]
    public float surfaceNormalOffset = 0f;

    [Tooltip("CustomTransforms または Both モード時に使用する球中心 Transform リスト。")]
    public List<Transform> customSphereTransforms = new List<Transform>();

    [Header("Stroking Touch Direction")]
    [Tooltip("方向グルーピング用の照射対象表面法線（デフォルト: Vector3.up、上からの照射・撫で動作向け）。")]
    public Vector3 targetTouchDirection = Vector3.up;

    [Header("Stroking Debug Visualization")]
    [Tooltip("Scene ビューに球表面の許容距離シェル (R + D) を半透明で追加描画します。")]
    public bool drawThresholdShell = true;

    private readonly List<Vector3> _sphereCentersBuffer = new List<Vector3>(16);
    private readonly List<TrackedCluster> _activeClustersBuffer = new List<TrackedCluster>(8);

    /// <summary>
    /// 基底クラス互換用のターゲット情報一覧を返します（カスタム Transform がある場合はそれらを列挙、なければ自身を返します）。
    /// </summary>
    public override List<HapticsTargetInfo> TargetInfos
    {
        get
        {
            var list = new List<HapticsTargetInfo>();
            if (customSphereTransforms.Count > 0)
            {
                for (int i = 0; i < customSphereTransforms.Count; i++)
                {
                    Transform? t = customSphereTransforms[i];
                    if (t == null) continue;
                    list.Add(new HapticsTargetInfo
                    {
                        Name = $"Sphere_{i}",
                        Transform = t,
                        IsEnabled = true,
                        IsTail = true,
                        ApplyAirborneCheck = false,
                        Offset = Vector3.zero,
                        TouchDirection = targetTouchDirection,
                        HandContactThreshold = sphereRadius + surfaceDistanceThreshold
                    });
                }
            }
            else
            {
                list.Add(new HapticsTargetInfo
                {
                    Name = "CubeRoot",
                    Transform = transform,
                    IsEnabled = true,
                    IsTail = true,
                    ApplyAirborneCheck = false,
                    Offset = Vector3.zero,
                    TouchDirection = targetTouchDirection,
                    HandContactThreshold = sphereRadius + surfaceDistanceThreshold
                });
            }
            return list;
        }
    }

    private void Reset()
    {
        CacheComponents();
        autdController = FindAnyObjectByType<HAP_AUTDHapticsController>();
        if (rootTransform == null) rootTransform = transform;
    }

    private void Awake()
    {
        CacheComponents();
        if (autdController == null) autdController = FindAnyObjectByType<HAP_AUTDHapticsController>();
        if (rootTransform == null) rootTransform = transform;
    }

    private void OnEnable()
    {
        RegisterSelfToController();
    }

    /// <summary>
    /// 親の <see cref="HAP_AUTDHapticsController"/> へ自身を登録します。
    /// </summary>
    public void RegisterSelfToController()
    {
        if (autdController == null) autdController = FindAnyObjectByType<HAP_AUTDHapticsController>();
        if (autdController != null && !autdController.objectHapticsControllers.Contains(this))
        {
            autdController.objectHapticsControllers.Add(this);
        }
    }

    /// <summary>
    /// いずれかの球表面としきい値以内にある手点群重心が 1 つ以上存在するかを返します。
    /// </summary>
    public override bool HasActiveTargets()
    {
        RefreshSphereCenters();
        IReadOnlyList<TrackedCluster>? clusters = HAP_TargetContactEvaluator.GetTrackedClusters(this);
        return HAP_SphereStrokingEvaluator.HasAnyActiveCluster(
            clusters,
            _sphereCentersBuffer,
            sphereRadius,
            surfaceDistanceThreshold,
            surfaceDistanceMode);
    }

    /// <summary>
    /// 球表面条件を満たした手点群重心の位置に、時分割（STM）または同時焦点データを生成して返します。
    /// </summary>
    public override List<HAP_FociGenerator.ClusterFociData> GetHapticsTargets(float defaultIntensityPascal, Vector3 offset)
    {
        RefreshSphereCenters();
        IReadOnlyList<TrackedCluster>? clusters = HAP_TargetContactEvaluator.GetTrackedClusters(this);
        HAP_SphereStrokingEvaluator.CollectActiveClusters(
            clusters,
            _sphereCentersBuffer,
            sphereRadius,
            surfaceDistanceThreshold,
            surfaceDistanceMode,
            _activeClustersBuffer,
            focusSelectionMode,
            maxFocusCount);

        return HAP_StrokingFociGenerator.Generate(
            _activeClustersBuffer,
            targetTouchDirection,
            stmMode,
            trackMode,
            sequentialSTMFrequency,
            defaultIntensityPascal,
            offset,
            enableSinglePointCircleSTM,
            singlePointSTMRadius,
            singlePointSTMSamples);
    }

    /// <summary>
    /// 現在の設定に基づいてワールド空間の球中心座標リストを更新します。
    /// </summary>
    public IReadOnlyList<Vector3> RefreshSphereCenters()
    {
        CacheComponents();
        Transform cubeTransform = rootTransform != null ? rootTransform : transform;
        Vector3 localSize = HAP_CubeSpherePointGenerator.ResolveLocalCubeSize(manualCubeSize, targetBoxCollider, targetMeshFilter);
        Vector3 localCenter = HAP_CubeSpherePointGenerator.ResolveLocalCubeCenter(targetBoxCollider, targetMeshFilter);

        HAP_CubeSpherePointGenerator.CollectWorldSphereCenters(
            cubeTransform,
            pointSourceMode,
            gridCountX,
            gridCountZ,
            surfaceInset,
            surfaceNormalOffset,
            localSize,
            localCenter,
            customSphereTransforms,
            _sphereCentersBuffer);

        return _sphereCentersBuffer;
    }

    protected override void OnDrawGizmos()
    {
        RefreshSphereCenters();
        HAP_StrokingGizmoDrawer.Draw(
            this,
            _sphereCentersBuffer,
            sphereRadius,
            surfaceDistanceThreshold,
            surfaceDistanceMode,
            drawThresholdShell);
    }

    public override void LogDiagnostics()
    {
        RefreshSphereCenters();
        HAP_StrokingDiagnostics.LogDiagnostics(
            this,
            _sphereCentersBuffer,
            sphereRadius,
            surfaceDistanceThreshold,
            surfaceDistanceMode,
            focusSelectionMode,
            maxFocusCount);
    }

    private void CacheComponents()
    {
        if (targetBoxCollider == null) targetBoxCollider = GetComponent<BoxCollider>();
        if (targetMeshFilter == null) targetMeshFilter = GetComponent<MeshFilter>();
    }
}


using UnityEngine;
using System;
using Features.HapticsCollision.Processors;

[Serializable]
public class HCD_DistanceProcessor : IHCD_Processor
    {
        public string ProcessorName => "DistanceCalculator";

        public enum DetectionMode { TransformOnly, SkinnedMeshRenderer, MeshFilter, FootPlane }
        public enum DistanceMode { MeshSurface, ViewDirection }

        [Header("Mode Settings")]
        public DetectionMode detectionMode;

        [Header("FootPlane Mode Settings")]
        public Transform footPlaneTarget;
        public Vector3 footPlaneBoundsMin;
        public Vector3 footPlaneBoundsMax;
        public float footPlaneRefY;
        public float footPlaneDepthThreshold = 0.05f;
        public float footPlaneUpperMargin = 0.005f;
        public Vector3 footPlaneNormal = Vector3.up;

        [Header("Distance Mode Settings")]
        [Tooltip("距離判定モード (MeshSurface: メッシュ表面基準の手前奥 / ViewDirection: 視線方向基準の手前奥)")]
        public DistanceMode distanceMode = DistanceMode.MeshSurface;

        [Tooltip("視線方向モードで基準とするカメラ。null の場合は Camera.main を使用します。")]
        public Camera viewCamera;

        [Header("Transform Mode Settings")]
        public Transform targetObject;
        public Transform[] targetTransforms;

        [Header("SkinnedMesh Mode Settings")]
        public SkinnedMeshRenderer[] targetSkinnedMeshes;

        [Header("MeshFilter Mode Settings")]
        public MeshFilter[] targetMeshFilters;

        [Header("Mesh Surface Parameters")]
        [Tooltip("【メッシュ表面モード】これより近いと接触と判定する距離(m)")]
        public float meshSurfaceDistanceThreshold = 0.02f;
        [Tooltip("【メッシュ表面モード】これより深くめり込むと貫通として無視する距離(m)")]
        public float meshBackfaceDistanceThreshold = 0.05f;

        [Header("View Direction Parameters")]
        [Tooltip("【視線方向モード】視線可視（表向き）の手前判定距離(m)")]
        public float visibleSurfaceDistanceThreshold = 0.02f;
        [Tooltip("【視線方向モード】視線可視（表向き）の奥判定距離(m)")]
        public float visibleBackfaceDistanceThreshold = 0.05f;
        [Tooltip("【視線方向モード】視線非可視（裏向き）の手前判定距離(m)")]
        public float occludedSurfaceDistanceThreshold = 0.02f;
        [Tooltip("【視線方向モード】視線非可視（裏向き）の奥判定距離(m)")]
        public float occludedBackfaceDistanceThreshold = 0.05f;

        public float surfaceDistanceThreshold => distanceMode == DistanceMode.ViewDirection ? visibleSurfaceDistanceThreshold : meshSurfaceDistanceThreshold;
        public float backfaceDistanceThreshold => distanceMode == DistanceMode.ViewDirection ? visibleBackfaceDistanceThreshold : meshBackfaceDistanceThreshold;

        public Bounds MeshBounds => _meshBaker.MeshBounds;
        public int BakedVerticesCount => _meshBaker.VerticesCount;
        public int BakedTrianglesCount => _meshBaker.TrianglesCount;
        public Transform TargetTransform => _meshBaker.TargetTransform;

        public ComputeShader collisionComputeShader;
        public const string ResultBufferName = "CollisionResultBuffer";

        private HCD_Pipeline _pipeline;
        private ComputeBuffer _resultBuffer;
        private ComputeBuffer _targetPositionsBuffer;
        private int _kernelTransform;
        private int _kernelMesh;
        private int _kernelClearGrid;
        private int _kernelBuildGrid;
        private int _kernelFootPlane;

        private readonly HCD_MeshBaker _meshBaker = new HCD_MeshBaker();
        private readonly HCD_SpatialGridBuilder _gridBuilder = new HCD_SpatialGridBuilder();
        private readonly Features.HapticsCollision.Debug.HCD_Diagnostics _diagnostics = new Features.HapticsCollision.Debug.HCD_Diagnostics();
        private readonly System.Collections.Generic.List<Vector3> _targetPosScratch = new System.Collections.Generic.List<Vector3>();

        private const int STRIDE = 44;

        private static readonly int _pointCloudBufferId = Shader.PropertyToID("PointCloudBuffer");
        private static readonly int _resultBufferId = Shader.PropertyToID("ResultBuffer");
        private static readonly int _targetPositionsBufferId = Shader.PropertyToID("TargetPositionsBuffer");
        private static readonly int _targetPositionsCountId = Shader.PropertyToID("TargetPositionsCount");
        private static readonly int _pointsCountId = Shader.PropertyToID("PointsCount");
        private static readonly int _targetPositionId = Shader.PropertyToID("TargetPosition");
        private static readonly int _surfaceDistanceThresholdId = Shader.PropertyToID("SurfaceDistanceThreshold");
        private static readonly int _backfaceDistanceThresholdId = Shader.PropertyToID("BackfaceDistanceThreshold");
        private static readonly int _visibleSurfaceDistanceThresholdId = Shader.PropertyToID("VisibleSurfaceDistanceThreshold");
        private static readonly int _visibleBackfaceDistanceThresholdId = Shader.PropertyToID("VisibleBackfaceDistanceThreshold");
        private static readonly int _occludedSurfaceDistanceThresholdId = Shader.PropertyToID("OccludedSurfaceDistanceThreshold");
        private static readonly int _occludedBackfaceDistanceThresholdId = Shader.PropertyToID("OccludedBackfaceDistanceThreshold");
        private static readonly int _distanceModeId = Shader.PropertyToID("DistanceMode");
        private static readonly int _cameraPositionId = Shader.PropertyToID("CameraPosition");
        private static readonly int _worldToTargetMatrixId = Shader.PropertyToID("WorldToTargetMatrix");
        private static readonly int _footPlaneBoundsMinId = Shader.PropertyToID("FootPlaneBoundsMin");
        private static readonly int _footPlaneBoundsMaxId = Shader.PropertyToID("FootPlaneBoundsMax");
        private static readonly int _footPlaneRefYId = Shader.PropertyToID("FootPlaneRefY");
        private static readonly int _footPlaneDepthThresholdId = Shader.PropertyToID("FootPlaneDepthThreshold");
        private static readonly int _footPlaneUpperMarginId = Shader.PropertyToID("FootPlaneUpperMargin");
        private static readonly int _footPlaneNormalId = Shader.PropertyToID("FootPlaneNormal");
        private static readonly int _meshVerticesBufferId = Shader.PropertyToID("MeshVerticesBuffer");
        private static readonly int _meshNormalsBufferId = Shader.PropertyToID("MeshNormalsBuffer");
        private static readonly int _meshIndicesBufferId = Shader.PropertyToID("MeshIndicesBuffer");
        private static readonly int _gridBufferId = Shader.PropertyToID("GridBuffer");
        private static readonly int _meshTrianglesCountId = Shader.PropertyToID("MeshTrianglesCount");
        private static readonly int _localToWorldMatrixId = Shader.PropertyToID("LocalToWorldMatrix");
        private static readonly int _meshBoundsMinId = Shader.PropertyToID("MeshBoundsMin");
        private static readonly int _meshBoundsMaxId = Shader.PropertyToID("MeshBoundsMax");
        private static readonly int _gridBoundsMinId = Shader.PropertyToID("GridBoundsMin");
        private static readonly int _gridCellSizeId = Shader.PropertyToID("GridCellSize");
        private static readonly int _gridResolutionId = Shader.PropertyToID("GridResolution");

        public void Setup(HCD_Pipeline pipeline)
        {
            _pipeline = pipeline;
            if (collisionComputeShader != null)
            {
                _kernelTransform = collisionComputeShader.FindKernel("CheckCollisionTransform");
                _kernelMesh = collisionComputeShader.FindKernel("CheckCollisionMesh");
                _kernelClearGrid = collisionComputeShader.FindKernel("ClearMeshGrid");
                _kernelBuildGrid = collisionComputeShader.FindKernel("BuildMeshGrid");
                _kernelFootPlane = collisionComputeShader.FindKernel("CheckCollisionFootPlane");
            }
            
            _gridBuilder.Setup();
        }

        public void Dispatch(ComputeBuffer pointCloudBuffer, int pointCount)
        {
            if (collisionComputeShader == null || pointCount == 0) return;

            // 点群数の毎フレーム変動による ComputeBuffer 再確保（Gfx.InitializeBuffer）を防ぐため、容量不足時のみ拡張する
            if (_resultBuffer == null || !_resultBuffer.IsValid() || _resultBuffer.count < pointCount)
            {
                int prevCapacity = (_resultBuffer != null && _resultBuffer.IsValid()) ? _resultBuffer.count : 0;
                int desiredCapacity = pointCount + (pointCount >> 2);
                int newCapacity = Mathf.Max(desiredCapacity, Mathf.Max(prevCapacity * 2, 65536));
                _resultBuffer?.Release();
                _resultBuffer = new ComputeBuffer(newCapacity, STRIDE);
                _pipeline.SetSharedBuffer(ResultBufferName, _resultBuffer);
            }

            Vector3 cameraPos = Vector3.zero;
            if (distanceMode == DistanceMode.ViewDirection)
            {
                var cam = viewCamera != null ? viewCamera : Camera.main;
                if (cam != null) cameraPos = cam.transform.position;
            }

            if (detectionMode == DetectionMode.TransformOnly)
            {
                DispatchTransformMode(pointCloudBuffer, pointCount, cameraPos);
            }
            else if (detectionMode == DetectionMode.SkinnedMeshRenderer || detectionMode == DetectionMode.MeshFilter)
            {
                DispatchMeshMode(pointCloudBuffer, pointCount, cameraPos);
            }
            else if (detectionMode == DetectionMode.FootPlane)
            {
                DispatchFootPlaneMode(pointCloudBuffer, pointCount);
            }
        }

        private void DispatchTransformMode(ComputeBuffer pointCloudBuffer, int pointCount, Vector3 cameraPos)
        {
            _targetPosScratch.Clear();
            if (targetTransforms != null && targetTransforms.Length > 0)
            {
                for (int i = 0; i < targetTransforms.Length; i++)
                {
                    Transform t = targetTransforms[i];
                    if (t != null) _targetPosScratch.Add(t.position);
                }
            }

            if (_targetPosScratch.Count == 0 && targetObject != null)
            {
                _targetPosScratch.Add(targetObject.position);
            }

            if (_targetPosScratch.Count == 0) return;

            if (_targetPositionsBuffer == null || !_targetPositionsBuffer.IsValid() || _targetPositionsBuffer.count < _targetPosScratch.Count)
            {
                int prevTargetCap = (_targetPositionsBuffer != null && _targetPositionsBuffer.IsValid()) ? _targetPositionsBuffer.count : 0;
                int newTargetCap = Mathf.Max(_targetPosScratch.Count, Mathf.Max(prevTargetCap * 2, 16));
                _targetPositionsBuffer?.Release();
                _targetPositionsBuffer = new ComputeBuffer(newTargetCap, sizeof(float) * 3);
            }

            _targetPositionsBuffer.SetData(_targetPosScratch, 0, 0, _targetPosScratch.Count);

            collisionComputeShader.SetBuffer(_kernelTransform, _pointCloudBufferId, pointCloudBuffer);
            collisionComputeShader.SetBuffer(_kernelTransform, _resultBufferId, _resultBuffer);
            collisionComputeShader.SetBuffer(_kernelTransform, _targetPositionsBufferId, _targetPositionsBuffer);
            collisionComputeShader.SetInt(_targetPositionsCountId, _targetPosScratch.Count);
            collisionComputeShader.SetInt(_pointsCountId, pointCount);
            collisionComputeShader.SetVector(_targetPositionId, _targetPosScratch[0]);
            collisionComputeShader.SetFloat(_surfaceDistanceThresholdId, surfaceDistanceThreshold);
            collisionComputeShader.SetFloat(_backfaceDistanceThresholdId, backfaceDistanceThreshold);
            collisionComputeShader.SetFloat(_visibleSurfaceDistanceThresholdId, visibleSurfaceDistanceThreshold);
            collisionComputeShader.SetFloat(_visibleBackfaceDistanceThresholdId, visibleBackfaceDistanceThreshold);
            collisionComputeShader.SetFloat(_occludedSurfaceDistanceThresholdId, occludedSurfaceDistanceThreshold);
            collisionComputeShader.SetFloat(_occludedBackfaceDistanceThresholdId, occludedBackfaceDistanceThreshold);
            collisionComputeShader.SetInt(_distanceModeId, (int)distanceMode);
            collisionComputeShader.SetVector(_cameraPositionId, cameraPos);

            int threadGroups = Mathf.CeilToInt(pointCount / 256.0f);
            collisionComputeShader.Dispatch(_kernelTransform, threadGroups, 1, 1);
        }

        private void DispatchFootPlaneMode(ComputeBuffer pointCloudBuffer, int pointCount)
        {
            if (footPlaneTarget == null) return;

            collisionComputeShader.SetBuffer(_kernelFootPlane, _pointCloudBufferId, pointCloudBuffer);
            collisionComputeShader.SetBuffer(_kernelFootPlane, _resultBufferId, _resultBuffer);

            collisionComputeShader.SetInt(_pointsCountId, pointCount);
            collisionComputeShader.SetMatrix(_worldToTargetMatrixId, footPlaneTarget.worldToLocalMatrix);
            collisionComputeShader.SetVector(_footPlaneBoundsMinId, footPlaneBoundsMin);
            collisionComputeShader.SetVector(_footPlaneBoundsMaxId, footPlaneBoundsMax);
            collisionComputeShader.SetFloat(_footPlaneRefYId, footPlaneRefY);
            collisionComputeShader.SetFloat(_footPlaneDepthThresholdId, footPlaneDepthThreshold);
            collisionComputeShader.SetFloat(_footPlaneUpperMarginId, footPlaneUpperMargin);
            collisionComputeShader.SetVector(_footPlaneNormalId, footPlaneNormal);

            int threadGroups = Mathf.CeilToInt(pointCount / 256.0f);
            collisionComputeShader.Dispatch(_kernelFootPlane, threadGroups, 1, 1);
        }

        private void DispatchMeshMode(ComputeBuffer pointCloudBuffer, int pointCount, Vector3 cameraPos)
        {
            if (!_meshBaker.BakeAndCombine(targetSkinnedMeshes, targetMeshFilters, targetObject))
            {
                return;
            }

            float maxThresh = Mathf.Max(surfaceDistanceThreshold, backfaceDistanceThreshold);

            _gridBuilder.BuildGrid(
                collisionComputeShader,
                _kernelClearGrid,
                _kernelBuildGrid,
                _meshBaker.VerticesList,
                _meshBaker.NormalsList,
                _meshBaker.TrianglesList,
                _meshBaker.VerticesDirty,
                _meshBaker.IndicesDirty,
                _meshBaker.MeshBounds,
                _meshBaker.TargetTransform,
                maxThresh);

            collisionComputeShader.SetBuffer(_kernelMesh, _pointCloudBufferId, pointCloudBuffer);
            collisionComputeShader.SetBuffer(_kernelMesh, _resultBufferId, _resultBuffer);
            collisionComputeShader.SetBuffer(_kernelMesh, _meshVerticesBufferId, _gridBuilder.MeshVerticesBuffer);
            collisionComputeShader.SetBuffer(_kernelMesh, _meshNormalsBufferId, _gridBuilder.MeshNormalsBuffer);
            collisionComputeShader.SetBuffer(_kernelMesh, _meshIndicesBufferId, _gridBuilder.MeshIndicesBuffer);
            collisionComputeShader.SetBuffer(_kernelMesh, _gridBufferId, _gridBuilder.GridBuffer);

            collisionComputeShader.SetInt(_pointsCountId, pointCount);
            collisionComputeShader.SetInt(_meshTrianglesCountId, _meshBaker.TrianglesCount);
            collisionComputeShader.SetMatrix(_localToWorldMatrixId, _meshBaker.TargetTransform.localToWorldMatrix);

            float totalPadding = _gridBuilder.TotalPadding;
            Bounds bounds = _meshBaker.MeshBounds;

            collisionComputeShader.SetVector(_meshBoundsMinId, bounds.min - new Vector3(totalPadding, totalPadding, totalPadding));
            collisionComputeShader.SetVector(_meshBoundsMaxId, bounds.max + new Vector3(totalPadding, totalPadding, totalPadding));
            
            collisionComputeShader.SetVector(_gridBoundsMinId, _gridBuilder.GridMin);
            collisionComputeShader.SetVector(_gridCellSizeId, _gridBuilder.CellSize);
            collisionComputeShader.SetInts(_gridResolutionId, _gridBuilder.GridResolution);
            
            collisionComputeShader.SetFloat(_surfaceDistanceThresholdId, surfaceDistanceThreshold);
            collisionComputeShader.SetFloat(_backfaceDistanceThresholdId, backfaceDistanceThreshold);
            collisionComputeShader.SetFloat(_visibleSurfaceDistanceThresholdId, visibleSurfaceDistanceThreshold);
            collisionComputeShader.SetFloat(_visibleBackfaceDistanceThresholdId, visibleBackfaceDistanceThreshold);
            collisionComputeShader.SetFloat(_occludedSurfaceDistanceThresholdId, occludedSurfaceDistanceThreshold);
            collisionComputeShader.SetFloat(_occludedBackfaceDistanceThresholdId, occludedBackfaceDistanceThreshold);
            collisionComputeShader.SetInt(_distanceModeId, (int)distanceMode);
            collisionComputeShader.SetVector(_cameraPositionId, cameraPos);

            bool shouldLogDiag = _diagnostics.PrepareMeshDiagnostics(collisionComputeShader, _kernelMesh, _pipeline);

            int threadGroups = Mathf.CeilToInt(pointCount / 64.0f);
            collisionComputeShader.Dispatch(_kernelMesh, threadGroups, 1, 1);

            _diagnostics.LogMeshModeIfNeeded(
                shouldLogDiag,
                _pipeline,
                _resultBuffer,
                pointCount,
                _meshBaker,
                _gridBuilder,
                targetMeshFilters?.Length ?? 0,
                maxThresh);
        }

        public void Release()
        {
            _resultBuffer?.Release();
            _resultBuffer = null;
            _targetPositionsBuffer?.Release();
            _targetPositionsBuffer = null;
            _diagnostics.Release();
            _meshBaker.Release();
            _gridBuilder.Release();
        }
    }

using System.Collections.Generic;
using UnityEngine;

namespace Features.HapticsCollision.Processors
{
    /// <summary>
    /// GPU側 8x8x8 空間グリッドのバッファ管理およびグリッドビルドディスパッチを担当するクラス。
    /// </summary>
    public class HCD_SpatialGridBuilder
    {
        private static readonly int _gridBufferId = Shader.PropertyToID("GridBuffer");
        private static readonly int _gridResolutionId = Shader.PropertyToID("GridResolution");
        private static readonly int _meshVerticesBufferId = Shader.PropertyToID("MeshVerticesBuffer");
        private static readonly int _meshIndicesBufferId = Shader.PropertyToID("MeshIndicesBuffer");
        private static readonly int _meshTrianglesCountId = Shader.PropertyToID("MeshTrianglesCount");
        private static readonly int _localToWorldMatrixId = Shader.PropertyToID("LocalToWorldMatrix");
        private static readonly int _gridBoundsMinId = Shader.PropertyToID("GridBoundsMin");
        private static readonly int _gridCellSizeId = Shader.PropertyToID("GridCellSize");

        private ComputeBuffer _meshVerticesBuffer;
        private ComputeBuffer _meshNormalsBuffer;
        private ComputeBuffer _meshIndicesBuffer;
        private ComputeBuffer _gridBuffer;

        public ComputeBuffer MeshVerticesBuffer => _meshVerticesBuffer;
        public ComputeBuffer MeshNormalsBuffer => _meshNormalsBuffer;
        public ComputeBuffer MeshIndicesBuffer => _meshIndicesBuffer;
        public ComputeBuffer GridBuffer => _gridBuffer;

        public const int CellResolution = 16;
        public const int TotalCells = CellResolution * CellResolution * CellResolution; // 4096 cells
        public const int CellCapacity = 128; // 1 count + 127 triangle indices

        public Vector3 GridMin { get; private set; }
        public Vector3 CellSize { get; private set; }
        public int[] GridResolution { get; } = new int[] { CellResolution, CellResolution, CellResolution };
        public float TotalPadding { get; private set; }

        public void Setup()
        {
            if (_gridBuffer == null)
            {
                _gridBuffer = new ComputeBuffer(TotalCells * CellCapacity, sizeof(int));
            }
        }

        public void BuildGrid(
            ComputeShader computeShader,
            int kernelClearGrid,
            int kernelBuildGrid,
            List<Vector3> vertices,
            List<Vector3> normals,
            List<int> triangles,
            bool verticesDirty,
            bool indicesDirty,
            Bounds bounds,
            Transform targetTransform,
            float maxThreshold)
        {
            if (vertices == null || triangles == null || vertices.Count == 0 || triangles.Count == 0) return;

            int trianglesCount = triangles.Count / 3;
            bool verticesReallocated = false;
            bool indicesReallocated = false;

            if (_meshVerticesBuffer == null || _meshVerticesBuffer.count != vertices.Count)
            {
                _meshVerticesBuffer?.Release();
                _meshNormalsBuffer?.Release();
                _meshVerticesBuffer = new ComputeBuffer(vertices.Count, sizeof(float) * 3);
                _meshNormalsBuffer = new ComputeBuffer(vertices.Count, sizeof(float) * 3);
                verticesReallocated = true;
            }

            if (_meshIndicesBuffer == null || _meshIndicesBuffer.count != triangles.Count)
            {
                _meshIndicesBuffer?.Release();
                _meshIndicesBuffer = new ComputeBuffer(triangles.Count, sizeof(int));
                indicesReallocated = true;
            }

            if (verticesDirty || verticesReallocated)
            {
                _meshVerticesBuffer.SetData(vertices);
                if (normals != null && normals.Count == vertices.Count)
                {
                    _meshNormalsBuffer.SetData(normals);
                }
            }

            if (indicesDirty || indicesReallocated)
            {
                _meshIndicesBuffer.SetData(triangles);
            }

            // メッシュの Bounds に対して過度な巨大セル化を防ぎつつ、閾値範囲の接触点を確実にカバーする適正パディング
            TotalPadding = Mathf.Max(0.03f, maxThreshold + 0.015f);
            Vector3 gridMin = bounds.min - new Vector3(TotalPadding, TotalPadding, TotalPadding);
            Vector3 gridMax = bounds.max + new Vector3(TotalPadding, TotalPadding, TotalPadding);
            Vector3 gridSize = gridMax - gridMin;

            GridMin = gridMin;
            CellSize = new Vector3(gridSize.x / (float)CellResolution, gridSize.y / (float)CellResolution, gridSize.z / (float)CellResolution);

            // 1. Clear Grid
            computeShader.SetBuffer(kernelClearGrid, _gridBufferId, _gridBuffer);
            computeShader.SetInts(_gridResolutionId, GridResolution);
            computeShader.Dispatch(kernelClearGrid, Mathf.CeilToInt(TotalCells / 256.0f), 1, 1);

            // 2. Build Grid
            computeShader.SetBuffer(kernelBuildGrid, _gridBufferId, _gridBuffer);
            computeShader.SetBuffer(kernelBuildGrid, _meshVerticesBufferId, _meshVerticesBuffer);
            computeShader.SetBuffer(kernelBuildGrid, _meshIndicesBufferId, _meshIndicesBuffer);
            computeShader.SetInt(_meshTrianglesCountId, trianglesCount);
            computeShader.SetMatrix(_localToWorldMatrixId, targetTransform.localToWorldMatrix);
            computeShader.SetVector(_gridBoundsMinId, GridMin);
            computeShader.SetVector(_gridCellSizeId, CellSize);
            computeShader.SetInts(_gridResolutionId, GridResolution);

            computeShader.Dispatch(kernelBuildGrid, Mathf.CeilToInt(trianglesCount / 256.0f), 1, 1);
        }

        public void Release()
        {
            _meshVerticesBuffer?.Release();
            _meshNormalsBuffer?.Release();
            _meshIndicesBuffer?.Release();
            _gridBuffer?.Release();
        }
    }
}

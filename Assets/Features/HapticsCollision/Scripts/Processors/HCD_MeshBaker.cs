using UnityEngine;
using System.Collections.Generic;

namespace Features.HapticsCollision.Processors
{
    /// <summary>
    /// SkinnedMeshRenderer や MeshFilter のメッシュ結合・Bake・頂点データ抽出および Bounds 計算を担当するクラス。
    /// </summary>
    public class HCD_MeshBaker
    {
        private Mesh _bakedMesh;
        private Mesh[] _tempBakedMeshes;
        private CombineInstance[] _combineInstances;
        private readonly List<CombineInstance> _validInstancesList = new List<CombineInstance>();
        private readonly List<Vector3> _verticesList = new List<Vector3>();
        private readonly List<Vector3> _normalsList = new List<Vector3>();
        private readonly List<int> _trianglesList = new List<int>();
        private readonly List<int> _submeshTrianglesScratch = new List<int>();

        private Vector3[] _verticesArray;
        private Vector3[] _normalsArray;
        private int[] _trianglesArray;

        // 単一メッシュ最適化・トポロジ変更検知用キャッシュ
        private int _lastBakePath; // 0: 未確定/複数結合, 1: 単一SkinnedMesh, 2: 単一MeshFilter
        private Mesh _lastSingleSourceMesh;
        private int _lastSingleVertexCount = -1;
        private int _lastSingleSubMeshCount = -1;
        private MeshFilter _cachedSingleMf;
        private MeshRenderer _cachedSingleMr;

        public List<Vector3> VerticesList => _verticesList;
        public List<Vector3> NormalsList => _normalsList;
        public List<int> TrianglesList => _trianglesList;

        public Vector3[] Vertices => EnsureArraySynced(_verticesList, ref _verticesArray);
        public Vector3[] Normals => EnsureArraySynced(_normalsList, ref _normalsArray);
        public int[] Triangles => EnsureArraySynced(_trianglesList, ref _trianglesArray);
        public Bounds MeshBounds { get; private set; }
        public Transform TargetTransform { get; private set; }
        public int VerticesCount => _verticesList.Count;
        public int TrianglesCount => _trianglesList.Count / 3;
        public bool HasValidMeshData => _verticesList.Count > 0 && _trianglesList.Count > 0;
        public int ValidInstanceCount { get; private set; }
        public bool VerticesDirty { get; private set; } = true;
        public bool IndicesDirty { get; private set; } = true;

        private static T[] EnsureArraySynced<T>(List<T> source, ref T[] cached)
        {
            int count = source.Count;
            if (cached == null || cached.Length != count)
            {
                cached = new T[count];
            }
            if (count > 0)
            {
                source.CopyTo(cached, 0);
            }
            return cached;
        }

        public bool BakeAndCombine(
            SkinnedMeshRenderer[] targetSkinnedMeshes,
            MeshFilter[] targetMeshFilters,
            Transform fallbackTargetObject)
        {
            TargetTransform = null;
            MeshBounds = default;
            ValidInstanceCount = 0;
            bool boundsInitialized = false;

            if (_bakedMesh == null) _bakedMesh = new Mesh();

            int smrCount = 0;
            SkinnedMeshRenderer singleSmr = null;
            if (targetSkinnedMeshes != null)
            {
                for (int i = 0; i < targetSkinnedMeshes.Length; i++)
                {
                    if (targetSkinnedMeshes[i] != null)
                    {
                        smrCount++;
                        singleSmr = targetSkinnedMeshes[i];
                    }
                }
            }

            int mfCount = 0;
            MeshFilter singleMf = null;
            if (targetMeshFilters != null)
            {
                for (int i = 0; i < targetMeshFilters.Length; i++)
                {
                    var mf = targetMeshFilters[i];
                    if (mf == null || mf.sharedMesh == null) continue;
                    if (!mf.sharedMesh.isReadable)
                    {
                        UnityEngine.Debug.LogWarning($"[HCD_DistanceProcessor] Mesh '{mf.sharedMesh.name}' on '{mf.gameObject.name}' is not readable. Please enable 'Read/Write Enabled' in the import settings. Skipping this mesh for haptic collision.");
                        continue;
                    }
                    mfCount++;
                    singleMf = mf;
                }
            }

            if (smrCount == 1 && mfCount == 0)
            {
                // 単一 SkinnedMeshRenderer 高速パス: CombineMeshes を回避して直接 Bake
                TargetTransform = singleSmr.transform;
                singleSmr.BakeMesh(_bakedMesh, true);

                MeshBounds = singleSmr.bounds;
                boundsInitialized = true;
                ValidInstanceCount = 1;

                _verticesList.Clear();
                _normalsList.Clear();
                _bakedMesh.GetVertices(_verticesList);
                _bakedMesh.GetNormals(_normalsList);
                VerticesDirty = true;

                Mesh sourceMesh = singleSmr.sharedMesh;
                int vCount = _bakedMesh.vertexCount;
                int smCount = _bakedMesh.subMeshCount;
                if (_lastBakePath != 1 || !ReferenceEquals(_lastSingleSourceMesh, sourceMesh) || _lastSingleVertexCount != vCount || _lastSingleSubMeshCount != smCount || _trianglesList.Count == 0)
                {
                    ReadAllTriangles(_bakedMesh, smCount);
                    _lastBakePath = 1;
                    _lastSingleSourceMesh = sourceMesh;
                    _lastSingleVertexCount = vCount;
                    _lastSingleSubMeshCount = smCount;
                    IndicesDirty = true;
                }
                else
                {
                    IndicesDirty = false;
                }
            }
            else if (smrCount == 0 && mfCount == 1)
            {
                // 単一静的 MeshFilter 高速パス: メッシュ同一時は頂点・インデックスの再抽出および GPU 転送をスキップ
                TargetTransform = singleMf.transform;
                if (!ReferenceEquals(_cachedSingleMf, singleMf))
                {
                    _cachedSingleMf = singleMf;
                    _cachedSingleMr = singleMf.GetComponent<MeshRenderer>();
                }
                MeshBounds = _cachedSingleMr != null ? _cachedSingleMr.bounds : new Bounds(singleMf.transform.position, singleMf.transform.lossyScale);
                boundsInitialized = true;
                ValidInstanceCount = 1;

                Mesh sourceMesh = singleMf.sharedMesh;
                int vCount = sourceMesh.vertexCount;
                int smCount = sourceMesh.subMeshCount;
                if (_lastBakePath != 2 || !ReferenceEquals(_lastSingleSourceMesh, sourceMesh) || _lastSingleVertexCount != vCount || _lastSingleSubMeshCount != smCount || _verticesList.Count == 0 || _trianglesList.Count == 0)
                {
                    _verticesList.Clear();
                    _normalsList.Clear();
                    sourceMesh.GetVertices(_verticesList);
                    sourceMesh.GetNormals(_normalsList);
                    ReadAllTriangles(sourceMesh, smCount);

                    _lastBakePath = 2;
                    _lastSingleSourceMesh = sourceMesh;
                    _lastSingleVertexCount = vCount;
                    _lastSingleSubMeshCount = smCount;
                    VerticesDirty = true;
                    IndicesDirty = true;
                }
                else
                {
                    VerticesDirty = false;
                    IndicesDirty = false;
                }
            }
            else
            {
                if (smrCount + mfCount == 0)
                {
                    if (fallbackTargetObject != null) TargetTransform = fallbackTargetObject;
                    return false;
                }

                _lastBakePath = 0;
                _lastSingleSourceMesh = null;
                _lastSingleVertexCount = -1;
                _lastSingleSubMeshCount = -1;

                if (targetSkinnedMeshes != null && targetSkinnedMeshes.Length > 0 && targetSkinnedMeshes[0] != null)
                {
                    TargetTransform = targetSkinnedMeshes[0].transform;
                }
                else if (targetMeshFilters != null && targetMeshFilters.Length > 0 && targetMeshFilters[0] != null)
                {
                    TargetTransform = targetMeshFilters[0].transform;
                }

                if (TargetTransform == null && fallbackTargetObject != null)
                {
                    TargetTransform = fallbackTargetObject;
                }

                if (TargetTransform == null) return false;

                _validInstancesList.Clear();

                if (smrCount > 0)
                {
                    if (_tempBakedMeshes == null || _tempBakedMeshes.Length != targetSkinnedMeshes.Length)
                    {
                        if (_tempBakedMeshes != null)
                        {
                            foreach (var m in _tempBakedMeshes) if (m != null) Object.Destroy(m);
                        }
                        _tempBakedMeshes = new Mesh[targetSkinnedMeshes.Length];
                        for (int i = 0; i < targetSkinnedMeshes.Length; i++) _tempBakedMeshes[i] = new Mesh();
                    }

                    for (int i = 0; i < targetSkinnedMeshes.Length; i++)
                    {
                        var smr = targetSkinnedMeshes[i];
                        if (smr == null) continue;

                        smr.BakeMesh(_tempBakedMeshes[i], true);

                        CombineInstance ci = new CombineInstance();
                        ci.mesh = _tempBakedMeshes[i];
                        ci.transform = TargetTransform.worldToLocalMatrix * smr.transform.localToWorldMatrix;
                        _validInstancesList.Add(ci);

                        if (!boundsInitialized)
                        {
                            MeshBounds = smr.bounds;
                            boundsInitialized = true;
                        }
                        else
                        {
                            Bounds current = MeshBounds;
                            current.Encapsulate(smr.bounds);
                            MeshBounds = current;
                        }
                    }
                }

                if (mfCount > 0)
                {
                    for (int i = 0; i < targetMeshFilters.Length; i++)
                    {
                        var mf = targetMeshFilters[i];
                        if (mf == null || mf.sharedMesh == null || !mf.sharedMesh.isReadable) continue;

                        CombineInstance ci = new CombineInstance();
                        ci.mesh = mf.sharedMesh;
                        ci.transform = TargetTransform.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                        _validInstancesList.Add(ci);

                        var renderer = mf.GetComponent<MeshRenderer>();
                        var mfBounds = renderer != null ? renderer.bounds : new Bounds(mf.transform.position, mf.transform.lossyScale);

                        if (!boundsInitialized)
                        {
                            MeshBounds = mfBounds;
                            boundsInitialized = true;
                        }
                        else
                        {
                            Bounds current = MeshBounds;
                            current.Encapsulate(mfBounds);
                            MeshBounds = current;
                        }
                    }
                }

                if (_validInstancesList.Count == 0) return false;

                if (_combineInstances == null || _combineInstances.Length != _validInstancesList.Count)
                {
                    _combineInstances = new CombineInstance[_validInstancesList.Count];
                }
                _validInstancesList.CopyTo(_combineInstances);
                ValidInstanceCount = _combineInstances.Length;
                _bakedMesh.CombineMeshes(_combineInstances, true, true);

                _verticesList.Clear();
                _normalsList.Clear();
                _trianglesList.Clear();

                _bakedMesh.GetVertices(_verticesList);
                _bakedMesh.GetNormals(_normalsList);
                _bakedMesh.GetTriangles(_trianglesList, 0);
                VerticesDirty = true;
                IndicesDirty = true;
            }

            // smr.bounds の遅延・キャッシュ狂いによる判定欠落を防ぐため、実際のBake頂点から真のワールドBoundsを補正
            int vertCount = _verticesList.Count;
            if (vertCount > 0 && TargetTransform != null)
            {
                Matrix4x4 l2w = TargetTransform.localToWorldMatrix;
                Vector3 firstWp = l2w.MultiplyPoint3x4(_verticesList[0]);
                Vector3 min = firstWp;
                Vector3 max = firstWp;
                int step = Mathf.Max(1, vertCount / 128);
                for (int v = 0; v < vertCount; v += step)
                {
                    Vector3 wp = l2w.MultiplyPoint3x4(_verticesList[v]);
                    min = Vector3.Min(min, wp);
                    max = Vector3.Max(max, wp);
                }
                Vector3 lastWp = l2w.MultiplyPoint3x4(_verticesList[vertCount - 1]);
                min = Vector3.Min(min, lastWp);
                max = Vector3.Max(max, lastWp);

                Bounds calculatedWorldBounds = new Bounds((min + max) * 0.5f, max - min);
                if (boundsInitialized)
                {
                    calculatedWorldBounds.Encapsulate(MeshBounds);
                }
                MeshBounds = calculatedWorldBounds;
            }

            return HasValidMeshData;
        }

        private void ReadAllTriangles(Mesh mesh, int subMeshCount)
        {
            if (subMeshCount <= 1)
            {
                _trianglesList.Clear();
                mesh.GetTriangles(_trianglesList, 0);
                return;
            }

            _trianglesList.Clear();
            for (int s = 0; s < subMeshCount; s++)
            {
                _submeshTrianglesScratch.Clear();
                mesh.GetTriangles(_submeshTrianglesScratch, s);
                _trianglesList.AddRange(_submeshTrianglesScratch);
            }
        }

        public void Release()
        {
            if (_bakedMesh != null) Object.Destroy(_bakedMesh);
            if (_tempBakedMeshes != null)
            {
                foreach (var m in _tempBakedMeshes) if (m != null) Object.Destroy(m);
            }
        }
    }
}

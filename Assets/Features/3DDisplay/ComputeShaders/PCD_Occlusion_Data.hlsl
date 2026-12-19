// Data Structures
#ifndef PCD_OCCLUSION_DATA_INCLUDED
#define PCD_OCCLUSION_DATA_INCLUDED

struct Point
{
    float3 position;    // ワールド座標
    float3 color;       // 点群の色情報
    uint originType;    // ピクセルのソース (0: 点群, 1: 静的メッシュ / 仮想オブジェクト, 2: 背景)
};

// ==========================================
// Buffers and Textures (データ構造体とテクスチャの定義)
// ==========================================
StructuredBuffer<Point> _PointBuffer;
RWTexture2D<float4> _ColorMap_RW;
RWTexture2D<uint> _DepthMap_RW;
RWTexture2D<float4> _ViewPositionMap_RW;
RWTexture2D<int> _GridLevelMap_RW;
RWTexture2D<int> _FilteredGridLevelMap_RW;
RWTexture2D<uint> _GridDensityBinMap_RW;
RWTexture2D<uint> _NeighborhoodSizeMap_RW;
RWTexture2D<float4> _DepthPyramidL1_RW;
RWTexture2D<float4> _DepthPyramidL2_RW;
RWTexture2D<float4> _DepthPyramidL3_RW;
RWTexture2D<float4> _DepthPyramidL4_RW;
RWTexture2D<float4> _DepthPyramidL5_RW;
RWTexture2D<float4> _DepthPyramidL6_RW;
RWTexture2D<uint> _CorrectedNeighborhoodSizeMap_RW;
RWTexture2D<uint> _OriginTypeMap_RW;
RWTexture2D<float4> _OcclusionResultMap_RW;
RWTexture2D<float2> _OcclusionValueMap_RW;
RWTexture2D<float4> _FinalImage_RW;
RWTexture2D<float4> _OriginMap_RW;
RWTexture2D<uint> _NeighborCountMap_RW; // neighborCountを記録するテクスチャ

RWTexture2D<float4> _PullPushLevel_In_RW;
RWTexture2D<float4> _PullPushLevel_Out_RW;

Texture2D<float4> _MorphColorIn;
RWTexture2D<float4> _MorphColorOut_RW;
Texture2D<uint> _MorphTypeIn;
RWTexture2D<uint> _MorphTypeOut_RW;

Texture2D<float4> _ColorMap;
Texture2D<uint> _DepthMap;
Texture2D<float4> _ViewPositionMap;
Texture2D<int> _GridLevelMap;
Texture2D<int> _FilteredGridLevelMap;
Texture2D<uint> _GridDensityBinMap;
Texture2D<uint> _NeighborhoodSizeMap;
Texture2D<float4> _DepthPyramidL1;
Texture2D<float4> _DepthPyramidL2;
Texture2D<float4> _DepthPyramidL3;
Texture2D<float4> _DepthPyramidL4;
Texture2D<float4> _DepthPyramidL5;
Texture2D<float4> _DepthPyramidL6;
Texture2D<uint> _OriginTypeMap;
Texture2D<uint> _FinalNeighborhoodSizeMap;
Texture2D<float4> _OcclusionResultMap;

Texture2D<float4> _PullPushLevel_In;
Texture2D<float4> _PullPushLevel_Out;

RWTexture2D<uint> _MorphTypePyramidL1_RW;
RWTexture2D<uint> _MorphTypePyramidL2_RW;
RWTexture2D<uint> _MorphTypePyramidL3_RW;
RWTexture2D<uint> _MorphTypePyramidL4_RW;
RWTexture2D<uint> _MorphTypePyramidL5_RW;
RWTexture2D<uint> _MorphTypePyramidL6_RW;

RWTexture2D<float4> _MorphColorPyramidL1_RW;
RWTexture2D<float4> _MorphColorPyramidL2_RW;
RWTexture2D<float4> _MorphColorPyramidL3_RW;
RWTexture2D<float4> _MorphColorPyramidL4_RW;
RWTexture2D<float4> _MorphColorPyramidL5_RW;
RWTexture2D<float4> _MorphColorPyramidL6_RW;

Texture2D<uint> _MorphTypePyramidL1;
Texture2D<uint> _MorphTypePyramidL2;
Texture2D<uint> _MorphTypePyramidL3;
Texture2D<uint> _MorphTypePyramidL4;
Texture2D<uint> _MorphTypePyramidL5;
Texture2D<uint> _MorphTypePyramidL6;

Texture2D<float4> _MorphColorPyramidL1;
Texture2D<float4> _MorphColorPyramidL2;
Texture2D<float4> _MorphColorPyramidL3;
Texture2D<float4> _MorphColorPyramidL4;
Texture2D<float4> _MorphColorPyramidL5;
Texture2D<float4> _MorphColorPyramidL6;

// Hybrid virtual depth (URP camera depth)
Texture2D<float> _VirtualDepthMap;
Texture2D<float4> _CameraColorTexture;
int _UseVirtualDepth;
float4x4 _InverseProjectionMatrix;
int _RecordOcclusionDebug;
int _EnableDebugDisplay;
int _IsReversedZ;
int _IsHalfMirrorEnabled;

// Merge Buffers
StructuredBuffer<Point> _MergeSrcBuffer;
RWStructuredBuffer<Point> _MergeDstBuffer;
int _MergeSrcOffset;
int _MergeDstOffset;
int _MergeCopyCount;

// Dynamic Density Multiplier Counters
RWStructuredBuffer<uint> _StaticMeshCounter_RW;

// Scene Statistics Counters (統計計測時のみバインド・使用)
// [0]: 実測点群画素数 (originType == 0u, P_meas)
// [1]: 判定対象仮想オブジェクト画素数 (originType == 1u, P_virt)
// [2]: 背景画素数 (originType == 2u, P_bg)
// [3]: 投影前の仮想オブジェクト全画素数 (_StaticMeshCounter_RW[0] のスナップショット)
RWStructuredBuffer<uint> _SceneStatsCounter_RW;

// ==========================================
// Uniforms (C#側のPCDRendererFeature等から設定される変数)
// ==========================================
uint _PointCount;                   // 対象点群バッファの要素数
float4 _ScreenParams;               // スクリーン解像度 (x: 幅, y: 高さ)
float4x4 _ViewMatrix;               // ワールド => ビュー変換行列
float4x4 _ViewProjMatrix;           // ワールド => クリップ変換行列 (Projection * View)
float _DensityThreshold_e;          // 密度計算時、表面近傍の点を判定するための厚み閾値
float _NeighborhoodParam_p_prime;   // フィルタリング(サンプリング)範囲を決めるための基本係数
float _GradientThreshold_g_th;      // 輪郭(エッジ)判定の強さ。超える場合は近傍範囲を縮小する
float _OcclusionThreshold_T_ave;    // Averageモード用オクルージョン閾値 T_ave
float _OcclusionThreshold_T_loc;    // セクター占有判定（その他手法）用局所閾値 T_loc
int _UseSectorSpecificThreshold;    // 8セクター個別閾値を使用するかどうかのフラグ
float4 _SectorThreshold_T_loc_0to3; // セクター 0..3 の T_loc (x:Sec0, y:Sec1, z:Sec2, w:Sec3)
float4 _SectorThreshold_T_loc_4to7; // セクター 4..7 の T_loc (x:Sec4, y:Sec5, z:Sec6, w:Sec7)
float _OcclusionThreshold;          // 互換用フォールバック閾値
float _OcclusionFadeWidth;          // ピクセルを滑らかにフェードアウトさせるための幅
uint _StaticMeshDensityMultiplier;  // 仮想オブジェクト(メッシュ)の密度を点群と同スケールに合わせるための補正スカラー値(x)

int _EnableTagBasedOptimization;
int _EnableTypeAwareDensity;
int _EnableSoftOcclusionFade;

int _EnableJointBilateralHoleFilling;

int _KernelType;
int _EvaluationMode;
int _MinOccludedSectors;
int _MaxConsecutiveEmptySectors;
int _MinSearchLevel;
float _Alpha;
uint4 _PatternLUT[2];
int _UseDensityAdaptiveLUT;              // 0: 単一 _PatternLUT, 1: _GridDensityBinMap で _DensityPatternLUT を切替
int _DensityLutCount;                    // 有効な密度ビン数 (1..8)
float4 _DensityLutThresholds[2];         // 各ビンの上限スクリーン密度閾値 (最大8要素)
uint4 _DensityPatternLUT[16];            // 最大8ビン × 256bit LUT (各ビン uint4[2])

int _PullPushMaxLevel;
int _PullPushCurrentLevel;
int _PullPushIsBaseLevel;

int _MorphKernelHalfSize;
int _NeighborhoodSourceMode;             // 0: _MinSearchLevel, 1: _FilteredGridLevelMap, 2: _FinalNeighborhoodSizeMap
int _InPlaceOcclusion;                   // 0: _ColorMap -> _OcclusionResultMap_RW, 1: _OcclusionResultMap_RW へ In-place 書き込み

#if defined(GRID_SIZE_8)
    #define GRID_SIZE 8u
#elif defined(GRID_SIZE_32)
    #define GRID_SIZE 32u
#else
    #define GRID_SIZE 16u
#endif
#define DEPTH_MAX_UINT 0x7FFFFFFFu
// RGBA16F の最大値 (65504) 内に安全に収まるセンチネル値
#define SENTINEL_DEPTH 10000.0
#define SENTINEL_THRESHOLD 1000.0

groupshared uint shared_z_min;
groupshared uint shared_point_count;

#endif // PCD_OCCLUSION_DATA_INCLUDED

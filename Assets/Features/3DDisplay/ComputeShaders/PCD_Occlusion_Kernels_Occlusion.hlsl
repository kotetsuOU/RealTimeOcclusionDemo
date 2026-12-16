#ifndef PCD_OCCLUSION_KERNELS_OCCLUSION_INCLUDED
#define PCD_OCCLUSION_KERNELS_OCCLUSION_INCLUDED

#include "PCD_Occlusion_Kernels_Occlusion_SingleDirection.hlsl"

[numthreads(8, 8, 1)]
void ComputeOcclusion(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint) _ScreenParams.x || id.y >= (uint) _ScreenParams.y)
        return;

    uint2 fullResUV = id.xy;
    uint originType = _OriginTypeMap_RW[fullResUV];

    bool useTagOptimization = (_EnableTagBasedOptimization > 0);

    // ==========================================
    // 1. 動的演算スキップ (ジオメトリバッファ利用)
    // ==========================================
    // 対象が物理点群(0u)または背景(2u)なら演算をスキップ
    // 【新規性要素】仮想オブジェクト(1u)の境界領域のみに計算を限定する
    if (useTagOptimization && (originType == 0u || originType == 2u))
    {
        if (_RecordOcclusionDebug > 0)
        {
            _OcclusionValueMap_RW[fullResUV] = (originType == 0u) ? float2(-3.0, 0.0) : float2(-1.0, 0.0);
            _NeighborCountMap_RW[fullResUV] = 0u;
        }

        if (_InPlaceOcclusion == 0)
        {
            _OcclusionResultMap_RW[fullResUV] = _ColorMap[fullResUV];
        }
        if (_EnableDebugDisplay > 0 && originType == 0u)
            _OriginMap_RW[fullResUV] = float4(0, 0, 0, 1);
        return;
    }

    float4 currentPos = _ViewPositionMap[fullResUV];

    // !useTagOptimizationの場合、背景はオクルージョン判定のため仮想的な遠方に配置
    if (!useTagOptimization && originType == 2u)
    {
        // currentPos はすでに_ViewPositionMapからの値(wがSENTINEL_DEPTHなど)かもしれないので、
        // 適切なビュー空間方向に設定し直す。_ViewPositionMapのw=SENTINEL_DEPTHのピクセルでも、
        // x,y,zにクリップ空間やUVから逆算したレイベクトルが格納されていればそれを使えるが、
        // 現在の構成では100m奥に押し込む処理を行う
        float3 ray = (currentPos.w >= SENTINEL_DEPTH && length(currentPos.xyz) > 0.001) ? currentPos.xyz : float3(0, 0, 1);
        currentPos = float4(normalize(ray) * 100.0, 100.0);
    }

    // 対象が仮想オブジェクト(1u)の場合のみ以下を実行
    if (currentPos.w >= SENTINEL_DEPTH)
    {
        if (_InPlaceOcclusion == 0)
        {
            _OcclusionResultMap_RW[fullResUV] = _ColorMap[fullResUV];
        }
        return;
    }

    // 事前計算
    float3 x = currentPos.xyz;
    float currentPosSq = dot(x, x);
    float invCurrentPosSq = 1.0 / max(currentPosSq, 0.0001);
    float3 negViewDir = (currentPosSq > 1e-8) ? (-x * rsqrt(currentPosSq)) : float3(0, 0, 0);

    int level = SampleNeighborhoodLevel(fullResUV);

    // 8方向のサンプリングオフセット（幾何学的円周順: 0=上, 1=右上, 2=右, 3=右下, 4=下, 5=左下, 6=左, 7=左上）
    static const int2 sectorOffsets[8] = {
        int2( 0, -1), // 0: North
        int2( 1, -1), // 1: North-East
        int2( 1,  0), // 2: East
        int2( 1,  1), // 3: South-East
        int2( 0,  1), // 4: South
        int2(-1,  1), // 5: South-West
        int2(-1,  0), // 6: West
        int2(-1, -1)  // 7: North-West
    };

    float occlusionSum = 0.0;
    uint validSectorCount = 0u;
    uint validSectorMask = 0u; // 深度ピラミッド上に手前点が存在したセクタのマスク (GT)
    uint binaryOccludedCount = 0u;
    uint occupiedSectorMask = 0u;
    float softOccludedCount = 0.0;

    // ==========================================
    // 2. 共通ピラミッドサンプリングと遮蔽評価 (階層 0〜level のマルチレベル近傍探索)
    // ==========================================
    // 各セクタ s の代表値（最小局所評価値）を F_max = 2.0 で初期化
    float minSectorOcclusion[8];
    [unroll]
    for (int init_s = 0; init_s < 8; ++init_s)
    {
        minSectorOcclusion[init_s] = 2.0;
    }

    // 占有判定閾値 (その他手法用 T_loc) および Average用閾値 (T_ave) の取得 (フォールバック対応)
    float baseLocTh = (_OcclusionThreshold_T_loc >= 0.0) ? _OcclusionThreshold_T_loc : _OcclusionThreshold;
    float aveTh = (_OcclusionThreshold_T_ave >= 0.0) ? _OcclusionThreshold_T_ave : _OcclusionThreshold;

    // 非Averageモードかつデバッグ記録無効時は、セクタ占有ビットが確定した時点で以降の階層探索をスキップ可能
    // (Mode 3/4 の LUT 判定は softOccludedCount を alpha に使用しないため、フェード有効時でもスキップ可能)
    bool canEarlyOutSector = (_EvaluationMode != 0) && (_RecordOcclusionDebug == 0) &&
                             ((_EvaluationMode >= 3) || (_EnableSoftOcclusionFade == 0) || (_OcclusionFadeWidth <= 1e-4));
    uint earlyOccupiedMask = 0u;

    // lv = 0 から level までの各階層で隣接8セルを参照し、各セクタの局所評価値の最小値を代表値とする
    for (int lv = 0; lv <= level; ++lv)
    {
        [unroll]
        for (int s = 0; s < 8; ++s)
        {
            if (canEarlyOutSector && ((earlyOccupiedMask & (1u << s)) != 0u))
                continue;

            float4 neighborPos = FetchPyramidPosition(lv, fullResUV, sectorOffsets[s]);

            // 深度プリチェック: センチネル値を排除し、近傍（物理点群）が仮想オブジェクトより手前にある場合のみ評価
            if (neighborPos.w < SENTINEL_DEPTH && (currentPos.w - neighborPos.w) > 1e-5)
            {
                // TagOptimizationがONの場合、ピラミッド(Level>=1)は既に物理点群(0u)のみにフィルタ済。
                // しかし、Level 0 の場合はフル解像度の_ViewPositionMapから直接取得するため、
                // 仮想オブジェクト(1u)などが混ざっている。ここで確実に除外する。
                if (useTagOptimization && lv == 0)
                {
                    uint2 nUV = clamp(fullResUV + sectorOffsets[s], 0, _ScreenParams.xy - 1);
                    if (_OriginTypeMap_RW[nUV] != 0u)
                        continue; // 物理点群以外はオクルーダーとして扱わない
                }

                float3 y = neighborPos.xyz;
                float occlusionValue = 0.0;

                // ==========================================
                // 3. カーネルごとの関数適用
                // ==========================================
                if (_KernelType == 0) // Pintus Operator (UI表記: Bouchiba)
                {
                    // Pintus式: dot(normalize(y-x), normalize(-x))
                    // 対象点自身の視点からの遮蔽を純粋に評価する。
                    // ジオメトリバッファによる異種レイヤー分離により自己遮蔽は原理的に不発生のため、
                    // Bouchibaの -y 補正は不要。
                    float3 y_minus_x = y - x;
                    float lenSq_y_minus_x = dot(y_minus_x, y_minus_x);

                    if (lenSq_y_minus_x > 1e-8 && currentPosSq > 1e-8)
                    {
                        // dot() の結果はコサイン値で理論上 [-1,1] だが、
                        // 点群が仮想オブジェクトのすぐ手前に来ると正規化誤差で範囲外になる場合がある。
                        // saturate でクランプして occlusionValue が 1 を超えないよう保護する。
                        float dotP = saturate(dot(y_minus_x, negViewDir) * rsqrt(lenSq_y_minus_x));
                        float val = 1.0 - dotP;
                        occlusionValue = val > 0.0 ? max(1e-7, val) : 0.0;
                    }
                }
                else // Exponential (1) or Linear (2) or DepthOnly (4)
                {
                    // 既存の関数をそのまま流用し、遮蔽度を計算
                    occlusionValue = ComputeOcclusionValue_SingleDirection(x, currentPosSq, invCurrentPosSq, y);
                }

                // どのカーネルでも計算誤差等で [0,1] を超えた場合に備えてクランプ
                occlusionValue = saturate(occlusionValue);

                // セクタ s の局所評価値の最小値を更新
                minSectorOcclusion[s] = min(minSectorOcclusion[s], occlusionValue);

                if (canEarlyOutSector)
                {
                    float locTh = baseLocTh;
                    if (_UseSectorSpecificThreshold > 0)
                    {
                        locTh = (s < 4) ? _SectorThreshold_T_loc_0to3[s] : _SectorThreshold_T_loc_4to7[s - 4];
                    }
                    if (minSectorOcclusion[s] < locTh)
                    {
                        earlyOccupiedMask |= (1u << s);
                    }
                }
            }
        }

        if (canEarlyOutSector && earlyOccupiedMask == 0xFFu)
            break;
    }

    if (canEarlyOutSector)
    {
        // 探索ループ中に占有マスクが確定済みのため、8セクタの再集計を省略
        occupiedSectorMask = earlyOccupiedMask;
        binaryOccludedCount = countbits(earlyOccupiedMask);
    }
    else
    {
        // 各セクタの代表値（最小値）に基づいて占有ビット・有効セクタ数・メトリクスを集計
        [unroll]
        for (int s = 0; s < 8; ++s)
        {
            float sVal = minSectorOcclusion[s];
            occlusionSum += sVal;
            // 8セクター個別閾値が有効な場合はセクターごとの T_loc,s を適用
            float locTh = baseLocTh;
            if (_UseSectorSpecificThreshold > 0)
            {
                locTh = (s < 4) ? _SectorThreshold_T_loc_0to3[s] : _SectorThreshold_T_loc_4to7[s - 4];
            }

            if (sVal < 1.999) // 少なくとも1つの階層で手前に点群が存在した
            {
                validSectorCount++;
                validSectorMask |= (1u << s); // 深度ピラミッド上に手前点が存在したセクタビット (GT)
            }

            // 占有ビット: セクタ s の最小値 < T_loc
            if (sVal < locTh)
            {
                binaryOccludedCount++; // N_occ(x)
                occupiedSectorMask |= (1u << s); // b_k(x) = 1 (占有セクタ)
            }

            if (_EnableSoftOcclusionFade > 0 && _OcclusionFadeWidth > 1e-4)
            {
                float halfFade = _OcclusionFadeWidth * 0.5;
                float fadeStart = max(0.0, locTh - halfFade);
                float fadeEnd = min(2.0, locTh + halfFade);
                float sectorAlpha = smoothstep(fadeStart, fadeEnd, sVal);
                softOccludedCount += (1.0 - sectorAlpha);
            }
        }
    }

    // 遮蔽度の評価と平均値の算出
    float avgOcclusion = 1.0;
    float alpha = 1.0;

    // 円環上の最大連続非占有セクタ数 L_max(x) は Mode 2 またはデバッグ記録時のみ計算する
    uint L_max = 0u;
    if (_EvaluationMode == 2 || _RecordOcclusionDebug > 0)
    {
        uint currentZeros = 0u;
        [unroll]
        for (int ci = 0; ci < 16; ++ci)
        {
            if (((occupiedSectorMask >> (ci % 8)) & 1u) == 0u)
            {
                currentZeros++;
                if (currentZeros > L_max) L_max = currentZeros;
            }
            else
            {
                currentZeros = 0u;
            }
        }
        if (occupiedSectorMask == 0u) L_max = 8u;
        else if (occupiedSectorMask == 0xFFu) L_max = 0u;
        else L_max = min(L_max, 8u);
    }

    if (_EvaluationMode == 0) // Average Mode
    {
        // 平均スコアは8セクタの最小値の平均とする（空セクタは初期値 2.0 のまま加算されている）
        avgOcclusion = occlusionSum / 8.0;

        if (_EnableSoftOcclusionFade > 0 && _OcclusionFadeWidth > 1e-4)
        {
            float halfFade = _OcclusionFadeWidth * 0.5;
            float fadeStart = max(0.0, aveTh - halfFade);
            float fadeEnd = min(2.0, aveTh + halfFade);
            alpha = smoothstep(fadeStart, fadeEnd, avgOcclusion);
        }
        else
        {
            if (avgOcclusion < aveTh)
                alpha = 0.0;
        }
    }
    else if (_EvaluationMode == 1) // SectorThreshold Mode (Each Mode: 占有数のみ)
    {
        if (_EnableSoftOcclusionFade > 0 && _OcclusionFadeWidth > 1e-4)
        {
            float countFadeStart = max(0.0, (float)_MinOccludedSectors - 1.0);
            float countFadeEnd = (float)_MinOccludedSectors;
            alpha = 1.0 - smoothstep(countFadeStart, countFadeEnd, softOccludedCount);
            if (_RecordOcclusionDebug > 0)
                avgOcclusion = 1.0 - (softOccludedCount / 8.0);
        }
        else
        {
            if (binaryOccludedCount >= (uint)_MinOccludedSectors)
                alpha = 0.0;
            if (_RecordOcclusionDebug > 0)
                avgOcclusion = 1.0 - ((float)binaryOccludedCount / 8.0);
        }
    }
    else if (_EvaluationMode == 2) // SectorConsecutiveZeros Mode (Mode 20: 占有数 N_occ + 最大連続非占有セクタ数 L_max 判定)
    {
        // 遮蔽条件: N_occ(x) >= R_th  and  L_max(x) <= L_th
        // R_th: _MinOccludedSectors (最低占有セクタ数)
        // L_th: _MaxConsecutiveEmptySectors (許容最大連続非占有セクタ数, 0〜8)
        // ※ L_th = 8 (K) の設定は、全画素で L_max <= 8 が成立するため占有数のみの判定と等価。
        bool passesDirectionCondition = (L_max <= (uint)_MaxConsecutiveEmptySectors);

        if (_EnableSoftOcclusionFade > 0 && _OcclusionFadeWidth > 1e-4)
        {
            float countFadeStart = max(0.0, (float)_MinOccludedSectors - 1.0);
            float countFadeEnd = (float)_MinOccludedSectors;
            float baseAlpha = 1.0 - smoothstep(countFadeStart, countFadeEnd, softOccludedCount);
            alpha = passesDirectionCondition ? baseAlpha : 1.0;
            if (_RecordOcclusionDebug > 0)
                avgOcclusion = 1.0 - (softOccludedCount / 8.0);
        }
        else
        {
            if (binaryOccludedCount >= (uint)_MinOccludedSectors && passesDirectionCondition)
                alpha = 0.0;
            if (_RecordOcclusionDebug > 0)
                avgOcclusion = 1.0 - ((float)binaryOccludedCount / 8.0);
        }
    }
    else // Mode 3 (RotationLUT36) or Mode 4 (PatternLUT256) - 1クロック高速LUT参照
    {
        // 256パターンのマスクビット occupiedSectorMask (0..255) から 256bit LUT を参照
        // ビットが 1 なら可視 (alpha = 1.0)、0 なら遮蔽 (alpha = 0.0)
        uint wordIdx = (occupiedSectorMask >> 5u) & 7u;
        uint bitIdx = occupiedSectorMask & 31u;
        uint wordVal;
        if (_UseDensityAdaptiveLUT > 0)
        {
            uint count = (uint)clamp(_DensityLutCount, 1, 8);
            uint bin = min(_GridDensityBinMap[fullResUV / GRID_SIZE], count - 1u);
            uint lutBase = bin * 2u;
            uint4 lutVec = (wordIdx < 4u) ? _DensityPatternLUT[lutBase] : _DensityPatternLUT[lutBase + 1u];
            wordVal = lutVec[wordIdx & 3u];
        }
        else
        {
            wordVal = (wordIdx < 4u) ? _PatternLUT[0][wordIdx] : _PatternLUT[1][wordIdx - 4u];
        }
        bool isVisible = ((wordVal >> bitIdx) & 1u) != 0u;

        // LUT判定: isVisible が false (0) なら完全に遮蔽 (alpha = 0.0)。
        // 誤った baseAlpha フォールバックによる遮蔽消失 (FP大量発生) を防止。
        alpha = isVisible ? 1.0 : 0.0;
        if (_RecordOcclusionDebug > 0)
        {
            avgOcclusion = (_EnableSoftOcclusionFade > 0 && _OcclusionFadeWidth > 1e-4)
                ? (1.0 - (softOccludedCount / 8.0))
                : (1.0 - ((float)binaryOccludedCount / 8.0));
        }
    }

    if (alpha <= 0.0)
    {
        if (_EnableJointBilateralHoleFilling > 0)
        {
            _OcclusionResultMap_RW[fullResUV] = float4(0, 0, 0, 1.0);
        }
        else
        {
            _OcclusionResultMap_RW[fullResUV] = float4(0, 0, 0, 1.0);
            _OriginTypeMap_RW[fullResUV] = 0u;
        }
    }
    else
    {
        if (_InPlaceOcclusion == 0)
        {
            float4 col = _ColorMap[fullResUV];
            col.a *= alpha;
            _OcclusionResultMap_RW[fullResUV] = col;
        }
        if (_EnableDebugDisplay > 0)
            _OriginMap_RW[fullResUV] = float4(1, 1, 1, 1);
    }

    // デバッグ情報の記録
    if (_RecordOcclusionDebug > 0)
    {
        float debugLabel = saturate(alpha);
        if (originType == 0u) debugLabel = -3.0; // 実点群は緑
        else if (originType == 2u) debugLabel = -1.0; // 背景は白

        // DebugMap の生値記録 (.y):
        // avgOcclusion は空セクタに 2.0 を代入したため [0.0, 2.0] の範囲を取りうる。
        // パレットおよび特殊ラベル(1.9以上=マゼンタ)との衝突を防ぎ、従来の配色(0=遮蔽/濃紺, 1=非遮蔽/赤)を
        // 完全に維持するため、デバッグ表示用の値は上限 1.0 にクランプして記録する。
        float debugAvgOcclusion = min(avgOcclusion, 1.0);

        _OcclusionValueMap_RW[fullResUV] = float2(debugLabel, debugAvgOcclusion);

        // 占有マスクとセクタ詳細のパッキング記録 (R32_UInt)
        // bit 0..7   (8bit): 実測占有ビットマスク occupiedSectorMask (0〜255)
        // bit 8..11  (4bit): 点群支持セクタ数 validSectorCount (0〜8)
        // bit 12     (1bit): セクタ評価対象フラグ isEvaluated (1: 仮想オブジェクト画素, 0: 未評価・背景)
        // bit 13     (1bit): GPU生判定結果 isGpuOccluded (1: 遮蔽, 0: 非遮蔽/可視)
        // bit 16..23 (8bit): 深度ピラミッドGT手前点存在セクタマスク validSectorMask (0〜255)
        // bit 24..27 (4bit): 最大連続非占有セクタ数 L_max (0〜8)
        // bit 28..31 (4bit): 占有セクタ数 N_occ (binaryOccludedCount: 0〜8)
        uint isEvaluated = 1u;
        uint isGpuOccluded = (alpha <= 0.0) ? 1u : 0u;
        uint packedDebug = (occupiedSectorMask & 0xFFu)
                         | ((validSectorCount & 0x0Fu) << 8)
                         | (isEvaluated << 12)
                         | (isGpuOccluded << 13)
                         | ((validSectorMask & 0xFFu) << 16)
                         | ((L_max & 0x0Fu) << 24)
                         | ((binaryOccludedCount & 0x0Fu) << 28);

        _NeighborCountMap_RW[fullResUV] = packedDebug;
    }
}

#endif // PCD_OCCLUSION_KERNELS_OCCLUSION_INCLUDED


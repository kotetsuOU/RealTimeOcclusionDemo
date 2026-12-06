using System;
using UnityEngine;

/// <summary>
/// マスキングノイズ。AUTD の駆動音（AM 変調に伴う可聴音）を隠すための帯域ノイズ。
/// スティック実験（OuterIllusion3 ブランチの ExperimentConductor）と同じ作り方：
///   中心周波数の ± 帯域幅/2 の範囲に、整数 Hz の正弦波を 30 本並べ、位相をランダムにして足し合わせた 1 秒の音を、ループ再生する。
///   各成分が整数 Hz なので、1 秒で位相が一周し、ループのつなぎ目でクリック音が出ない。
/// 中心周波数は手動で指定する（AM 変調周波数には追従しない）。変調周波数を変えたときは、ここも合わせる。
/// </summary>
[DisallowMultipleComponent]
public class AmbiguityMaskingNoise : MonoBehaviour
{
    [Tooltip("OFF なら、鳴らさない")]
    [SerializeField] private bool playMaskingNoise = true;
    [Tooltip("音量（0〜1）。Play 中も変更が反映される")]
    [Range(0f, 1f)] [SerializeField] private float volume = 0.3f;
    [Tooltip("中心周波数（Hz）。AM 変調周波数（実験では 250 Hz）に合わせる。追従はしない")]
    [SerializeField] private float centerFrequencyHz = 250f;
    [Tooltip("帯域幅（Hz）")]
    [SerializeField] private float bandwidthHz = 100f;

    private const int SampleRate = 44100;
    private const int Components = 30;

    private AudioSource _source;
    private AudioClip _clip;
    private float _clipCenter, _clipBandwidth;
    private bool _listenerWarned;

    /// <summary>これまでに、一度でも鳴らしたか（終了時のログに設定を残すため）</summary>
    public bool WasPlayed { get; private set; }
    public bool IsPlaying => _source != null && _source.isPlaying;

    private void Update()
    {
        if (_source != null) _source.volume = volume;
    }

    public void Play()
    {
        if (!playMaskingNoise) return;

        if (!_listenerWarned && FindFirstObjectByType<AudioListener>() == null)
        {
            _listenerWarned = true;
            Debug.LogWarning("[Ambiguity] シーンに AudioListener がないため、マスキングノイズの音が出ません。");
        }

        if (_source == null)
        {
            _source = gameObject.AddComponent<AudioSource>();
            _source.loop = true;
            _source.playOnAwake = false;
            _source.spatialBlend = 0f;   // 2D（聞こえ方が、位置に依存しない）
        }

        if (_clip == null || !Mathf.Approximately(_clipCenter, centerFrequencyHz) || !Mathf.Approximately(_clipBandwidth, bandwidthHz))
        {
            _clip = CreateBandNoise(centerFrequencyHz, bandwidthHz);
            _clipCenter = centerFrequencyHz;
            _clipBandwidth = bandwidthHz;
            _source.clip = _clip;
        }

        _source.volume = volume;
        if (!_source.isPlaying)
        {
            _source.Play();
            Debug.Log("[Ambiguity] マスキングノイズ開始: " + Describe());
        }
        WasPlayed = true;
    }

    public void StopNoise()
    {
        if (_source != null && _source.isPlaying) _source.Stop();
    }

    public string Describe() =>
        FormattableString.Invariant($"center={centerFrequencyHz:F1}Hz bandwidth={bandwidthHz:F1}Hz volume={volume:F2}");

    private void OnDisable() => StopNoise();

    private static AudioClip CreateBandNoise(float center, float bandwidth)
    {
        var data = new float[SampleRate];
        var rng = new System.Random(0);

        for (int k = 0; k < Components; k++)
        {
            float f = Mathf.Round(center - bandwidth / 2f + bandwidth * k / (Components - 1));
            float phase = (float)(rng.NextDouble() * 2.0 * Math.PI);
            for (int i = 0; i < data.Length; i++)
                data[i] += Mathf.Sin(2f * Mathf.PI * f * i / SampleRate + phase);
        }

        float max = 0f;
        for (int i = 0; i < data.Length; i++) max = Mathf.Max(max, Mathf.Abs(data[i]));
        if (max > 0f) for (int i = 0; i < data.Length; i++) data[i] /= max;

        var clip = AudioClip.Create("BandNoise", data.Length, 1, SampleRate, false);
        clip.SetData(data, 0);
        return clip;
    }
}

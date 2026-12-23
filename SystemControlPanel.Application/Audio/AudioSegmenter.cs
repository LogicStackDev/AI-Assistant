using SystemControlPanel.Domain.Models;

namespace SystemControlPanel.Application.Audio;

/// <summary>
/// Потоковый сегментатор речи. Принимает PCM 16-bit, 16 кГц, моно и выделяет фрагменты
/// по паузе (VAD по RMS) либо по достижении максимальной длительности.
/// Не зависит от NAudio и легко тестируется на синтетических сигналах.
/// </summary>
public sealed class AudioSegmenter
{
    public const int SampleRate = 16000;
    public const int FrameMilliseconds = 20;
    public const int PreRollMilliseconds = 200;
    private const int FrameSamples = SampleRate / 1000 * FrameMilliseconds; // 320 сэмплов
    private const int PreRollSamples = SampleRate / 1000 * PreRollMilliseconds;

    private readonly double _threshold;
    private readonly int _silenceTimeoutMs;
    private readonly int _maxSegmentSamples;
    private readonly short[] _frame = new short[FrameSamples];
    private readonly List<short> _segment = new();
    private readonly List<short> _preRoll = new();

    private int _frameFill;
    private long _frameStartSample;
    private bool _inSegment;
    private int _silenceMs;
    private long _segmentStartSample;

    public AudioSegmenter(int maxSegmentSeconds, int silenceTimeoutMs, double vadThreshold)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSegmentSeconds, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(silenceTimeoutMs, FrameMilliseconds);

        _threshold = Math.Clamp(vadThreshold, 0.0005, 0.5);
        _silenceTimeoutMs = silenceTimeoutMs;
        _maxSegmentSamples = maxSegmentSeconds * SampleRate;
    }

    /// <summary>Сбрасывает состояние перед новым сеансом прослушивания.</summary>
    public void Reset()
    {
        _frameFill = 0;
        _frameStartSample = 0;
        _inSegment = false;
        _silenceMs = 0;
        _segmentStartSample = 0;
        _segment.Clear();
        _preRoll.Clear();
    }

    /// <summary>
    /// Добавляет порцию сэмплов и возвращает готовые сегменты (обычно 0 или 1).
    /// </summary>
    public IReadOnlyList<AudioSegment> Push(ReadOnlySpan<short> samples)
    {
        var produced = new List<AudioSegment>();
        foreach (var sample in samples)
        {
            _frame[_frameFill++] = sample;
            if (_frameFill < FrameSamples)
            {
                continue;
            }

            ProcessFrame(_frame, FrameSamples, _frameStartSample, produced);
            _frameStartSample += FrameSamples;
            _frameFill = 0;
        }

        return produced;
    }

    /// <summary>
    /// Завершает сеанс: дообрабатывает неполный кадр и выдаёт незакрытый сегмент, если в нём была речь.
    /// </summary>
    public IReadOnlyList<AudioSegment> Flush()
    {
        var produced = new List<AudioSegment>();
        if (_frameFill > 0)
        {
            ProcessFrame(_frame, _frameFill, _frameStartSample, produced);
            _frameStartSample += _frameFill;
            _frameFill = 0;
        }

        if (_inSegment && _segment.Count > 0)
        {
            Emit(_segmentStartSample, produced);
        }

        Reset();
        return produced;
    }

    private void ProcessFrame(short[] frame, int count, long frameStartSample, List<AudioSegment> produced)
    {
        var sumSquares = 0.0;
        for (var i = 0; i < count; i++)
        {
            var normalized = frame[i] / 32768.0;
            sumSquares += normalized * normalized;
        }

        var rms = Math.Sqrt(sumSquares / count);
        var isSpeech = rms >= _threshold;

        if (!_inSegment)
        {
            if (!isSpeech)
            {
                RememberPreRoll(frame, count);
                return;
            }

            _inSegment = true;
            _silenceMs = 0;
            _segment.Clear();
            if (_preRoll.Count > 0)
            {
                _segment.AddRange(_preRoll);
                _segmentStartSample = Math.Max(0, frameStartSample - _preRoll.Count);
                _preRoll.Clear();
            }
            else
            {
                _segmentStartSample = frameStartSample;
            }
        }

        for (var i = 0; i < count; i++)
        {
            _segment.Add(frame[i]);
        }

        if (isSpeech)
        {
            _silenceMs = 0;
        }
        else
        {
            _silenceMs += FrameMilliseconds;
        }

        if (_silenceMs >= _silenceTimeoutMs || _segment.Count >= _maxSegmentSamples)
        {
            Emit(_segmentStartSample, produced);
        }
    }

    /// <summary>Хранит последние кадры перед началом речи, чтобы не обрезать первый слог.</summary>
    private void RememberPreRoll(short[] frame, int count)
    {
        for (var i = 0; i < count; i++)
        {
            _preRoll.Add(frame[i]);
        }

        if (_preRoll.Count > PreRollSamples)
        {
            _preRoll.RemoveRange(0, _preRoll.Count - PreRollSamples);
        }
    }

    private void Emit(long startSample, List<AudioSegment> produced)
    {
        var samples = _segment.ToArray();
        var wav = WavEncoder.CreatePcm16MonoWav(samples, SampleRate);
        var start = TimeSpan.FromSeconds((double)startSample / SampleRate);
        var duration = TimeSpan.FromSeconds((double)samples.Length / SampleRate);
        produced.Add(new AudioSegment(wav, start, duration));

        _inSegment = false;
        _silenceMs = 0;
        _segment.Clear();
    }
}

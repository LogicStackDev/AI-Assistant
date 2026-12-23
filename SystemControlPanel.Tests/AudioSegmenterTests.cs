using System.Buffers.Binary;
using System.Text;
using SystemControlPanel.Application.Audio;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Domain.Settings;

namespace SystemControlPanel.Tests;

public sealed class AudioSegmenterTests
{
    private const int SampleRate = 16000;

    private static short[] Speech(int milliseconds, short amplitude = 8000)
    {
        return Enumerable.Repeat(amplitude, SampleRate / 1000 * milliseconds).ToArray();
    }

    private static short[] Silence(int milliseconds)
    {
        return new short[SampleRate / 1000 * milliseconds];
    }

    [Fact]
    public void SpeechThenSilence_EmitsOneWavSegmentAfterPause()
    {
        var segmenter = new AudioSegmenter(maxSegmentSeconds: 30, silenceTimeoutMs: 700, vadThreshold: 0.02);
        var samples = Speech(1000).Concat(Silence(800)).ToArray();

        var segments = segmenter.Push(samples);

        var segment = Assert.Single(segments);
        Assert.Equal(TimeSpan.Zero, segment.StartOffset);
        Assert.Equal(TimeSpan.FromMilliseconds(1700), segment.Duration);
        Assert.Equal(44 + 1700 * 16 * 2, segment.WavBytes.Length);

        var wav = segment.WavBytes;
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal("fmt ", Encoding.ASCII.GetString(wav, 12, 4));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20, 2)));   // PCM
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22, 2)));   // моно
        Assert.Equal(SampleRate, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24, 4)));
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34, 2)));
        Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal(1700 * 16 * 2, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40, 4)));
        Assert.Equal(8000, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(44, 2)));
    }

    [Fact]
    public void SpeechAfterSilence_IncludesPreRollInsteadOfClippingOnset()
    {
        var segmenter = new AudioSegmenter(maxSegmentSeconds: 30, silenceTimeoutMs: 700, vadThreshold: 0.02);
        var samples = Silence(300).Concat(Speech(500)).Concat(Silence(800)).ToArray();

        var segment = Assert.Single(segmenter.Push(samples));

        Assert.Equal(TimeSpan.FromMilliseconds(100), segment.StartOffset);
        Assert.Equal(TimeSpan.FromMilliseconds(1400), segment.Duration);
        Assert.Equal(44 + 1400 * 16 * 2, segment.WavBytes.Length);
        Assert.Equal(0, BinaryPrimitives.ReadInt16LittleEndian(segment.WavBytes.AsSpan(44, 2)));
        Assert.Equal(8000, BinaryPrimitives.ReadInt16LittleEndian(segment.WavBytes.AsSpan(44 + (200 * 16 * 2), 2)));
    }

    [Fact]
    public void SilenceOnly_EmitsNothing()
    {
        var segmenter = new AudioSegmenter(30, 700, 0.02);

        var pushed = segmenter.Push(Silence(2000));
        var flushed = segmenter.Flush();

        Assert.Empty(pushed);
        Assert.Empty(flushed);
    }

    [Fact]
    public void ContinuousSpeech_IsSplitByMaximumLength()
    {
        var segmenter = new AudioSegmenter(maxSegmentSeconds: 1, silenceTimeoutMs: 700, vadThreshold: 0.02);

        var segments = segmenter.Push(Speech(3000));

        Assert.Equal(3, segments.Count);
        Assert.Equal(new[] { TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2) }, segments.Select(s => s.StartOffset));
        Assert.All(segments, s => Assert.Equal(TimeSpan.FromSeconds(1), s.Duration));
        Assert.Empty(segmenter.Flush());
    }

    [Fact]
    public void Flush_EmitsPendingSpeechAndResets()
    {
        var segmenter = new AudioSegmenter(30, 700, 0.02);
        var segments = segmenter.Push(Speech(500));
        Assert.Empty(segments);

        var flushed = segmenter.Flush();

        var segment = Assert.Single(flushed);
        Assert.Equal(TimeSpan.FromMilliseconds(500), segment.Duration);
        Assert.Empty(segmenter.Flush());
        Assert.Empty(segmenter.Push(Silence(500)));
    }

    [Fact]
    public void Push_WorksWithArbitraryChunkBoundaries()
    {
        var segmenter = new AudioSegmenter(30, 700, 0.02);
        var all = Speech(1000).Concat(Silence(800)).ToArray();
        var produced = new List<AudioSegment>();

        foreach (var chunk in all.Chunk(137))
        {
            produced.AddRange(segmenter.Push(chunk));
        }

        var segment = Assert.Single(produced);
        Assert.Equal(TimeSpan.FromMilliseconds(1700), segment.Duration);
    }

    [Fact]
    public void QuietSignalBelowThreshold_IsIgnored()
    {
        var segmenter = new AudioSegmenter(30, 700, 0.1);
        var quiet = Enumerable.Repeat((short)100, SampleRate).ToArray(); // RMS ≈ 0.003 << 0.1

        Assert.Empty(segmenter.Push(quiet));
        Assert.Empty(segmenter.Flush());
    }

    [Fact]
    public void DefaultPause_GroupsSeveralSentencesWithPausesIntoOneSegment()
    {
        var defaults = new AppSettings();
        var segmenter = new AudioSegmenter(defaults.MaxSegmentSeconds, defaults.SilenceTimeoutMs, defaults.VadThreshold);

        // Два предложения с паузами по 2,5 с: при старом пороге 1 с они бы разошлись на разные сегменты.
        var samples = Speech(1000).Concat(Silence(2500)).Concat(Speech(1200)).Concat(Silence(2500)).ToArray();

        Assert.Empty(segmenter.Push(samples));
        var segments = segmenter.Push(Silence(2600));

        var segment = Assert.Single(segments);
        Assert.Equal(TimeSpan.Zero, segment.StartOffset);
        Assert.Equal(TimeSpan.FromMilliseconds(9700), segment.Duration);
    }
}

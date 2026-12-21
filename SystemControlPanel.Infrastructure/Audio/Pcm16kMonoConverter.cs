using System.Buffers.Binary;
using NAudio.Wave;

namespace SystemControlPanel.Infrastructure.Audio;

/// <summary>
/// Приводит буферы NAudio (IEEE float или PCM, многоканальные, 8–48 кГц) к PCM 16 бит, 16 кГц, моно.
/// Линейная интерполяция с сохранением фазы между буферами достаточна для распознавания речи.
/// </summary>
public sealed class Pcm16kMonoConverter
{
    public const int TargetSampleRate = 16000;

    private readonly int _channels;
    private readonly int _bytesPerSample;
    private readonly bool _isFloat;
    private readonly bool _passthroughPcm16Mono16k;
    private readonly double _step;
    private double _position;
    private float _lastSample;

    public Pcm16kMonoConverter(WaveFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);

        if (format.Channels <= 0)
        {
            throw new NotSupportedException("Аудиоустройство сообщило некорректное число каналов.");
        }

        _channels = format.Channels;
        _step = (double)format.SampleRate / TargetSampleRate;

        if (format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
        {
            _isFloat = true;
            _bytesPerSample = 4;
        }
        else if (format.Encoding == WaveFormatEncoding.Pcm && format.BitsPerSample is 16 or 24 or 32)
        {
            _bytesPerSample = format.BitsPerSample / 8;
            _passthroughPcm16Mono16k = format.BitsPerSample == 16 && _channels == 1 && format.SampleRate == TargetSampleRate;
        }
        else
        {
            throw new NotSupportedException(
                $"Формат аудио {format.Encoding}, {format.BitsPerSample} бит не поддерживается. Ожидается PCM или IEEE float.");
        }
    }

    /// <summary>Преобразует сырые байты одного буфера в PCM16 16 кГц моно.</summary>
    public short[] Convert(byte[] buffer, int bytesRecorded)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (bytesRecorded <= 0)
        {
            return Array.Empty<short>();
        }

        var frameBytes = _bytesPerSample * _channels;
        var frames = Math.Min(bytesRecorded, buffer.Length) / frameBytes;
        if (frames <= 0)
        {
            return Array.Empty<short>();
        }

        if (_passthroughPcm16Mono16k)
        {
            // Уже целевой формат: копируем без преобразования float, чтобы не терять точность краевых значений.
            var direct = new short[frames];
            for (var i = 0; i < frames; i++)
            {
                direct[i] = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(i * 2, 2));
            }

            return direct;
        }

        var mono = new float[frames];
        for (var frame = 0; frame < frames; frame++)
        {
            var offset = frame * frameBytes;
            var sum = 0.0;
            for (var channel = 0; channel < _channels; channel++)
            {
                sum += ReadSample(buffer, offset + channel * _bytesPerSample);
            }

            mono[frame] = (float)(sum / _channels);
        }

        return Resample(mono);
    }

    private float ReadSample(byte[] buffer, int offset)
    {
        if (_isFloat)
        {
            return BinaryPrimitives.ReadSingleLittleEndian(buffer.AsSpan(offset, 4));
        }

        return _bytesPerSample switch
        {
            2 => BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(offset, 2)) / 32768f,
            3 => ReadInt24(buffer, offset) / 8388608f,
            _ => BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(offset, 4)) / 2147483648f,
        };
    }

    private static int ReadInt24(byte[] buffer, int offset)
    {
        var value = buffer[offset] | (buffer[offset + 1] << 8) | ((sbyte)buffer[offset + 2] << 16);
        return value;
    }

    private short[] Resample(float[] mono)
    {
        var count = mono.Length;
        var output = new List<short>((int)(count / _step) + 2);

        while (_position <= count - 1)
        {
            var index = (int)Math.Floor(_position);
            var fraction = _position - index;
            var a = index < 0 ? _lastSample : mono[index];
            var b = index + 1 >= 0 && index + 1 < count
                ? mono[index + 1]
                : mono[Math.Clamp(index, 0, count - 1)];
            var sample = (float)(a + (b - a) * fraction);
            output.Add((short)Math.Clamp(Math.Round(sample * 32767f), -32768f, 32767f));
            _position += _step;
        }

        _position -= count;
        _lastSample = mono[^1];
        return output.ToArray();
    }
}

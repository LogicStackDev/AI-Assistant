using System.Buffers.Binary;
using System.Text;

namespace SystemControlPanel.Application.Audio;

/// <summary>Кодирование PCM 16-bit в контейнер WAV. Используется для отправки сегментов в ASR.</summary>
public static class WavEncoder
{
    public const int HeaderSize = 44;

    /// <summary>Создаёт WAV-файл с одним моно-каналом 16-bit PCM.</summary>
    public static byte[] CreatePcm16MonoWav(ReadOnlySpan<short> samples, int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);

        var dataBytes = samples.Length * 2;
        var wav = new byte[HeaderSize + dataBytes];
        var span = wav.AsSpan();

        WriteAscii(span, 0, "RIFF");
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + dataBytes);
        WriteAscii(span, 8, "WAVE");
        WriteAscii(span, 12, "fmt ");
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);          // размер fmt-блока
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);           // PCM
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1);           // моно
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], sampleRate * 2); // byte rate
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 2);           // block align
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);          // bits per sample
        WriteAscii(span, 36, "data");
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], dataBytes);

        var offset = HeaderSize;
        foreach (var sample in samples)
        {
            BinaryPrimitives.WriteInt16LittleEndian(span[offset..], sample);
            offset += 2;
        }

        return wav;
    }

    private static void WriteAscii(Span<byte> destination, int offset, string value)
    {
        var bytes = Encoding.ASCII.GetBytes(value);
        bytes.CopyTo(destination[offset..]);
    }
}

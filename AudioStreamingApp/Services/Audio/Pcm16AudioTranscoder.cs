using NAudio.Wave;

namespace AudioStreamingApp.Services.Audio;

public sealed class Pcm16AudioTranscoder : IDisposable
{
    private static readonly WaveFormat TargetFormat = new(16000, 16, 1);

    private readonly BufferedWaveProvider _inputBuffer;
    private readonly MediaFoundationResampler _resampler;
    private readonly byte[] _readBuffer;

    public Pcm16AudioTranscoder(WaveFormat inputFormat)
    {
        _inputBuffer = new BufferedWaveProvider(inputFormat)
        {
            DiscardOnBufferOverflow = true,
            ReadFully = false,
            BufferDuration = TimeSpan.FromSeconds(5)
        };

        _resampler = new MediaFoundationResampler(_inputBuffer, TargetFormat)
        {
            ResamplerQuality = 60
        };

        _readBuffer = new byte[3200]; // ~100 ms at 16 kHz mono 16-bit.
    }

    public IReadOnlyList<byte[]> Push(byte[] data, int count)
    {
        if (count <= 0)
        {
            return Array.Empty<byte[]>();
        }

        _inputBuffer.AddSamples(data, 0, count);

        var chunks = new List<byte[]>();
        while (true)
        {
            var read = _resampler.Read(_readBuffer, 0, _readBuffer.Length);
            if (read <= 0)
            {
                break;
            }

            var chunk = new byte[read];
            Buffer.BlockCopy(_readBuffer, 0, chunk, 0, read);
            chunks.Add(chunk);

            if (_inputBuffer.BufferedBytes == 0)
            {
                break;
            }
        }

        return chunks;
    }

    public void Dispose()
    {
        _resampler.Dispose();
    }
}

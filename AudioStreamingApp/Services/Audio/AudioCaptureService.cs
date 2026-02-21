using AudioStreamingApp.Services.Logging;
using NAudio.Wave;

namespace AudioStreamingApp.Services.Audio;

public sealed class AudioCaptureService : IAudioCaptureService
{
    private readonly IAppLogger _logger;

    public AudioCaptureService(IAppLogger logger)
    {
        _logger = logger;
    }

    public async Task CaptureAsync(int processId, Func<byte[], Task> onAudioChunk, CancellationToken cancellationToken)
    {
        try
        {
            // Process loopback capture requires OS support for ActivateAudioInterfaceAsync
            // with PROCESS_LOOPBACK activation parameters. Unsupported builds/devices fall back.
            await CapturePerProcessAsync(processId, onAudioChunk, cancellationToken);
            return;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.Warn(
                $"Per-process capture is unavailable for PID {processId}. Falling back to full system loopback. Reason: {exception.Message}");
        }

        await CaptureSystemLoopbackAsync(onAudioChunk, cancellationToken);
    }

    private async Task CapturePerProcessAsync(int processId, Func<byte[], Task> onAudioChunk, CancellationToken cancellationToken)
    {
        Pcm16AudioTranscoder? transcoder = null;

        try
        {
            await ProcessLoopbackCapture.CaptureProcessAudioAsync(
                processId,
                async (bytes, inputFormat) =>
                {
                    transcoder ??= new Pcm16AudioTranscoder(inputFormat);
                    var pcmChunks = transcoder.Push(bytes, bytes.Length);
                    foreach (var chunk in pcmChunks)
                    {
                        await onAudioChunk(chunk);
                    }
                },
                _logger,
                cancellationToken);
        }
        finally
        {
            transcoder?.Dispose();
        }
    }

    private async Task CaptureSystemLoopbackAsync(Func<byte[], Task> onAudioChunk, CancellationToken cancellationToken)
    {
        using var capture = new WasapiLoopbackCapture();
        using var transcoder = new Pcm16AudioTranscoder(capture.WaveFormat);
        using var completed = new ManualResetEventSlim(false);

        Exception? backgroundException = null;

        capture.DataAvailable += (_, args) =>
        {
            try
            {
                var chunks = transcoder.Push(args.Buffer, args.BytesRecorded);
                foreach (var chunk in chunks)
                {
                    onAudioChunk(chunk).GetAwaiter().GetResult();
                }
            }
            catch (Exception ex)
            {
                backgroundException = ex;
                capture.StopRecording();
            }
        };

        capture.RecordingStopped += (_, args) =>
        {
            if (args.Exception is not null)
            {
                backgroundException = args.Exception;
            }

            completed.Set();
        };

        _logger.Info($"System loopback capture started. Input format: {capture.WaveFormat}.");
        capture.StartRecording();

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(100, cancellationToken);

                if (completed.IsSet)
                {
                    break;
                }
            }
        }
        finally
        {
            capture.StopRecording();
            completed.Wait(TimeSpan.FromSeconds(2));
        }

        if (backgroundException is not null)
        {
            throw new InvalidOperationException("System loopback capture failed.", backgroundException);
        }
    }
}

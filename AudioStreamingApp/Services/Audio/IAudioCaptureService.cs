namespace AudioStreamingApp.Services.Audio;

public interface IAudioCaptureService
{
    Task CaptureAsync(int processId, Func<byte[], Task> onAudioChunk, CancellationToken cancellationToken);
}

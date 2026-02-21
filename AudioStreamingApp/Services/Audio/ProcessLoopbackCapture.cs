using System.Runtime.InteropServices;
using AudioStreamingApp.Services.Logging;
using NAudio.Wave;

namespace AudioStreamingApp.Services.Audio;

public static class ProcessLoopbackCapture
{
    private const string VirtualDeviceProcessLoopback = "VAD\\Process_Loopback";
    private const int AudclntStreamFlagsLoopback = 0x00020000;
    private const ushort VtBlob = 65;

    [DllImport("Mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int ActivateAudioInterfaceAsync(
        string deviceInterfacePath,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        ref PropVariant activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation activationOperation);

    [DllImport("Ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    public static async Task CaptureProcessAudioAsync(
        int processId,
        Func<byte[], WaveFormat, Task> onRawAudio,
        IAppLogger logger,
        CancellationToken cancellationToken)
    {
        AudioClientActivationParams activationParams = new()
        {
            ActivationType = AudioClientActivationType.ProcessLoopback,
            ProcessLoopbackParams = new AudioClientProcessLoopbackParams
            {
                ProcessLoopbackMode = ProcessLoopbackMode.IncludeTargetProcessTree,
                TargetProcessId = (uint)processId
            }
        };

        var activationBlobSize = Marshal.SizeOf<AudioClientActivationParams>();
        var activationBlobPointer = Marshal.AllocCoTaskMem(activationBlobSize);
        Marshal.StructureToPtr(activationParams, activationBlobPointer, false);

        var propVariant = new PropVariant
        {
            vt = VtBlob,
            blob = new Blob
            {
                cbSize = activationBlobSize,
                pBlobData = activationBlobPointer
            }
        };

        IAudioClient? audioClient = null;
        IAudioCaptureClient? captureClient = null;

        try
        {
            var completionHandler = new ActivateAudioInterfaceCompletionHandler();
            var hr = ActivateAudioInterfaceAsync(
                VirtualDeviceProcessLoopback,
                typeof(IAudioClient).GUID,
                ref propVariant,
                completionHandler,
                out _);

            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }

            audioClient = await completionHandler.WaitForResultAsync(cancellationToken);

            hr = audioClient.GetMixFormat(out var mixFormatPointer);
            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }

            WaveFormat inputFormat;
            try
            {
                inputFormat = WaveFormat.MarshalFromPtr(mixFormatPointer);

                hr = audioClient.Initialize(
                    AudioClientShareMode.Shared,
                    AudclntStreamFlagsLoopback,
                    0,
                    0,
                    mixFormatPointer,
                    IntPtr.Zero);

                if (hr < 0)
                {
                    Marshal.ThrowExceptionForHR(hr);
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(mixFormatPointer);
            }

            hr = audioClient.GetService(typeof(IAudioCaptureClient).GUID, out var captureClientObject);
            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }

            captureClient = (IAudioCaptureClient)captureClientObject;

            hr = audioClient.Start();
            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }

            logger.Info($"Per-process loopback started for PID {processId}. Input format: {inputFormat}.");

            while (!cancellationToken.IsCancellationRequested)
            {
                hr = captureClient.GetNextPacketSize(out var packetLength);
                if (hr < 0)
                {
                    Marshal.ThrowExceptionForHR(hr);
                }

                while (packetLength > 0)
                {
                    hr = captureClient.GetBuffer(
                        out var dataPointer,
                        out var frames,
                        out var flags,
                        out _,
                        out _);

                    if (hr < 0)
                    {
                        Marshal.ThrowExceptionForHR(hr);
                    }

                    try
                    {
                        var bytesAvailable = frames * inputFormat.BlockAlign;
                        var buffer = new byte[bytesAvailable];

                        if ((flags & AudioClientBufferFlags.Silent) == AudioClientBufferFlags.Silent)
                        {
                            Array.Clear(buffer);
                        }
                        else if (bytesAvailable > 0)
                        {
                            Marshal.Copy(dataPointer, buffer, 0, bytesAvailable);
                        }

                        if (bytesAvailable > 0)
                        {
                            await onRawAudio(buffer, inputFormat);
                        }
                    }
                    finally
                    {
                        _ = captureClient.ReleaseBuffer(frames);
                    }

                    hr = captureClient.GetNextPacketSize(out packetLength);
                    if (hr < 0)
                    {
                        Marshal.ThrowExceptionForHR(hr);
                    }
                }

                await Task.Delay(5, cancellationToken);
            }

            _ = audioClient.Stop();
        }
        finally
        {
            _ = PropVariantClear(ref propVariant);

            if (captureClient is not null)
            {
                _ = Marshal.ReleaseComObject(captureClient);
            }

            if (audioClient is not null)
            {
                _ = Marshal.ReleaseComObject(audioClient);
            }
        }
    }

    [ComImport]
    [Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
    }

    [ComImport]
    [Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        int GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        int Initialize(
            AudioClientShareMode shareMode,
            int streamFlags,
            long hnsBufferDuration,
            long hnsPeriodicity,
            IntPtr pFormat,
            IntPtr audioSessionGuid);

        int GetBufferSize(out int bufferSize);

        int GetStreamLatency(out long phnsLatency);

        int GetCurrentPadding(out int currentPadding);

        int IsFormatSupported(
            AudioClientShareMode shareMode,
            IntPtr pFormat,
            out IntPtr closestMatchFormat);

        int GetMixFormat(out IntPtr deviceFormatPointer);

        int GetDevicePeriod(out long defaultDevicePeriod, out long minimumDevicePeriod);

        int Start();

        int Stop();

        int Reset();

        int SetEventHandle(IntPtr eventHandle);

        int GetService([MarshalAs(UnmanagedType.LPStruct)] Guid interfaceId, [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        int GetBuffer(
            out IntPtr dataPointer,
            out int numFramesToRead,
            out AudioClientBufferFlags flags,
            out long devicePosition,
            out long qpcPosition);

        int ReleaseBuffer(int numFramesRead);

        int GetNextPacketSize(out int numFramesInNextPacket);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientProcessLoopbackParams
    {
        public uint TargetProcessId;
        public ProcessLoopbackMode ProcessLoopbackMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientActivationParams
    {
        public AudioClientActivationType ActivationType;
        public AudioClientProcessLoopbackParams ProcessLoopbackParams;
    }

    private enum AudioClientActivationType
    {
        Default = 0,
        ProcessLoopback = 1
    }

    private enum ProcessLoopbackMode
    {
        IncludeTargetProcessTree = 0,
        ExcludeTargetProcessTree = 1
    }

    private enum AudioClientShareMode
    {
        Shared = 0,
        Exclusive = 1
    }

    [Flags]
    private enum AudioClientBufferFlags
    {
        None = 0,
        DataDiscontinuity = 0x1,
        Silent = 0x2,
        TimestampError = 0x4
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public int cbSize;
        public IntPtr pBlobData;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public Blob blob;
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class ActivateAudioInterfaceCompletionHandler : IActivateAudioInterfaceCompletionHandler
    {
        private readonly TaskCompletionSource<IAudioClient> _taskSource =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
        {
            try
            {
                var hr = operation.GetActivateResult(out var result, out var activatedInterface);
                if (hr < 0)
                {
                    Marshal.ThrowExceptionForHR(hr);
                }

                if (result < 0)
                {
                    Marshal.ThrowExceptionForHR(result);
                }

                if (activatedInterface is not IAudioClient audioClient)
                {
                    throw new InvalidCastException("Activation did not return IAudioClient.");
                }

                _taskSource.TrySetResult(audioClient);
            }
            catch (Exception exception)
            {
                _taskSource.TrySetException(exception);
            }
        }

        public async Task<IAudioClient> WaitForResultAsync(CancellationToken cancellationToken)
        {
            using var registration = cancellationToken.Register(
                static state => ((TaskCompletionSource<IAudioClient>)state!).TrySetCanceled(),
                _taskSource);

            return await _taskSource.Task.ConfigureAwait(false);
        }
    }
}

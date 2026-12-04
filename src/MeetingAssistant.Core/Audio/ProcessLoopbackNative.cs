using System.Runtime.InteropServices;

namespace MeetingAssistant.Core.Audio;

/// <summary>
/// Verified Win32 COM definitions for Windows 11 / Win10 Build 20348+ Application Process Loopback
/// (mmdevapi.dll ActivateAudioInterfaceAsync + AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS).
/// </summary>
internal static class ProcessLoopbackNative
{
    public const string VirtualAudioDeviceProcessLoopback = @"VAD\Process_Loopback";

    public const uint AudclntStreamFlagsLoopback = 0x00020000;
    public const uint AudclntStreamFlagsEventCallback = 0x00040000;
    public const uint AudclntStreamFlagsAutoConvertPcm = 0x80000000;
    public const uint AudclntStreamFlagsSrcDefaultQuality = 0x08000000;
    public const uint AudclntBufferFlagsSilent = 0x00000002;
    public const uint AudclntBufferFlagsTimestampError = 0x00000004;
    public const int AudclntShareModeShared = 0;
    public const int AudclntEDeviceInvalidated = unchecked((int)0x88890004);
    public const ushort VtBlob = 65;

    public static readonly Guid IidIAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    public static readonly Guid IidIAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");

    public enum AudioClientActivationType : uint
    {
        Default = 0,
        ProcessLoopback = 1
    }

    public enum ProcessLoopbackMode : uint
    {
        IncludeTargetProcessTree = 0,
        ExcludeTargetProcessTree = 1
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioClientProcessLoopbackParams
    {
        public uint TargetProcessId;
        public ProcessLoopbackMode ProcessLoopbackMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioClientActivationParams
    {
        public AudioClientActivationType ActivationType;
        public AudioClientProcessLoopbackParams ProcessLoopbackParams;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Blob
    {
        public uint CbSize;
        public IntPtr PBlobData;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct PropVariant
    {
        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(2)] public ushort Reserved1;
        [FieldOffset(4)] public ushort Reserved2;
        [FieldOffset(6)] public ushort Reserved3;
        [FieldOffset(8)] public Blob BlobVal;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    public struct WaveFormatEx
    {
        public ushort WFormatTag;
        public ushort NChannels;
        public uint NSamplesPerSec;
        public uint NAvgBytesPerSec;
        public ushort NBlockAlign;
        public ushort WBitsPerSample;
        public ushort CbSize;

        public static WaveFormatEx CreatePcm(int sampleRate, int bitsPerSample, int channels)
        {
            ushort blockAlign = (ushort)(channels * (bitsPerSample / 8));
            return new WaveFormatEx
            {
                WFormatTag = 1, // WAVE_FORMAT_PCM
                NChannels = (ushort)channels,
                NSamplesPerSec = (uint)sampleRate,
                NAvgBytesPerSec = (uint)(sampleRate * blockAlign),
                NBlockAlign = blockAlign,
                WBitsPerSample = (ushort)bitsPerSample,
                CbSize = 0
            };
        }
    }

    [ComImport]
    [Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAgileObject
    {
    }

    [ComImport]
    [Guid("72a22d78-cde4-431d-b8cc-843a71199b6d")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivateAudioInterfaceAsyncOperation
    {
        [PreserveSig]
        int GetActivateResult(
            out int activateResult,
            [MarshalAs(UnmanagedType.IUnknown)] out object? activatedInterface);
    }

    [ComImport]
    [Guid("41d949ab-9862-444a-80f6-c261334da5eb")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivateAudioInterfaceCompletionHandler
    {
        [PreserveSig]
        int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioClientCom
    {
        [PreserveSig]
        int Initialize(
            int shareMode,
            uint streamFlags,
            long hnsBufferDuration,
            long hnsPeriodicity,
            IntPtr pFormat,
            IntPtr audioSessionGuid);

        [PreserveSig]
        int GetBufferSize(out uint numBufferFrames);

        [PreserveSig]
        int GetStreamLatency(out long phnsLatency);

        [PreserveSig]
        int GetCurrentPadding(out uint numPaddingFrames);

        [PreserveSig]
        int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);

        [PreserveSig]
        int GetMixFormat(out IntPtr ppDeviceFormat);

        [PreserveSig]
        int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);

        [PreserveSig]
        int Start();

        [PreserveSig]
        int Stop();

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int SetEventHandle(IntPtr eventHandle);

        [PreserveSig]
        int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioCaptureClientCom
    {
        [PreserveSig]
        int GetBuffer(
            out IntPtr ppData,
            out uint numFramesToRead,
            out uint pdwFlags,
            out ulong pu64DevicePosition,
            out ulong pu64QpcPosition);

        [PreserveSig]
        int ReleaseBuffer(uint numFramesRead);

        [PreserveSig]
        int GetNextPacketSize(out uint numFramesInNextPacket);
    }

    [DllImport("mmdevapi.dll", ExactSpelling = true, PreserveSig = true)]
    public static extern int ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation activationOperation);

    [ComVisible(true)]
    public sealed class CompletionHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        private readonly TaskCompletionSource<IAudioClientCom> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IAudioClientCom> Task => _tcs.Task;

        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
        {
            try
            {
                int hrOp = activateOperation.GetActivateResult(out int activateHr, out object? activatedObj);
                if (hrOp < 0)
                {
                    _tcs.TrySetException(Marshal.GetExceptionForHR(hrOp) ?? new COMException("GetActivateResult failed", hrOp));
                    return 0;
                }

                if (activateHr < 0)
                {
                    _tcs.TrySetException(Marshal.GetExceptionForHR(activateHr) ?? new COMException("Process loopback activation failed", activateHr));
                    return 0;
                }

                if (activatedObj is not IAudioClientCom client)
                {
                    _tcs.TrySetException(new InvalidOperationException("ActivateAudioInterfaceAsync did not return IAudioClient."));
                    return 0;
                }

                _tcs.TrySetResult(client);
            }
            catch (Exception ex)
            {
                _tcs.TrySetException(ex);
            }
            finally
            {
                Marshal.ReleaseComObject(activateOperation);
            }
            return 0;
        }
    }
}

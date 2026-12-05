using System.Diagnostics;
using System.Runtime.InteropServices;
using MeetingAssistant.Core.Models;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MeetingAssistant.Core.Audio;

/// <summary>
/// Normalized 16kHz 16-bit mono PCM audio chunk produced by any capture source.
/// </summary>
public sealed record AudioChunk(
    AudioChannelKind Channel,
    byte[] Pcm16kMonoBytes,
    long QpcTimestamp,
    long SampleOffset,
    float RmsLevel);

public interface IAudioTrackCapturer : IAsyncDisposable
{
    AudioChannelKind Channel { get; }
    bool IsCapturing { get; }

    event EventHandler<AudioChunk>? ChunkCaptured;
    event EventHandler<Exception>? CaptureFaulted;

    Task StartAsync(long sessionStartQpc, CancellationToken ct = default);
    Task StopAsync();
}

internal static class AudioLevelHelper
{
    public static float ComputeRmsPcm16(ReadOnlySpan<byte> pcm16)
    {
        int samples = pcm16.Length / 2;
        if (samples == 0)
            return 0f;

        double sumSq = 0;
        for (int i = 0; i < samples; i++)
        {
            short s = (short)(pcm16[i * 2] | (pcm16[i * 2 + 1] << 8));
            double norm = s / 32768.0;
            sumSq += norm * norm;
        }
        return (float)Math.Clamp(Math.Sqrt(sumSq / samples), 0.0, 1.0);
    }

    public static byte[] ConvertTo16kMonoPcm16(byte[] input, int bytesRecorded, WaveFormat sourceFormat)
    {
        if (bytesRecorded <= 0)
            return Array.Empty<byte>();

        if (sourceFormat.Encoding == WaveFormatEncoding.Pcm &&
            sourceFormat.SampleRate == 16000 &&
            sourceFormat.BitsPerSample == 16 &&
            sourceFormat.Channels == 1)
        {
            var copy = new byte[bytesRecorded];
            Buffer.BlockCopy(input, 0, copy, 0, bytesRecorded);
            return copy;
        }

        using var ms = new MemoryStream(input, 0, bytesRecorded, writable: false);
        using var raw = new RawSourceWaveStream(ms, sourceFormat);
        ISampleProvider provider = raw.ToSampleProvider();

        if (provider.WaveFormat.Channels > 1)
            provider = new StereoToMonoSampleProvider(provider) { LeftVolume = 0.5f, RightVolume = 0.5f };

        if (provider.WaveFormat.SampleRate != 16000)
            provider = new WdlResamplingSampleProvider(provider, 16000);

        var pcm16Provider = new SampleToWaveProvider16(provider);
        using var outMs = new MemoryStream();
        var buf = new byte[4096];
        int read;
        while ((read = pcm16Provider.Read(buf, 0, buf.Length)) > 0)
            outMs.Write(buf, 0, read);

        return outMs.ToArray();
    }
}

/// <summary>
/// Captures audio rendered exclusively by the target process ID and its child process tree
/// on Windows 11 / Win10 Build 20348+. Specifies format explicitly (never calls GetMixFormat).
/// </summary>
public sealed class ProcessLoopbackTrackCapturer : IAudioTrackCapturer
{
    private const int TargetSampleRate = 16000;
    private const int TargetBits = 16;
    private const int TargetChannels = 1;

    private readonly uint _targetProcessId;
    private ProcessLoopbackNative.IAudioClientCom? _audioClient;
    private ProcessLoopbackNative.IAudioCaptureClientCom? _captureClient;
    private AutoResetEvent? _sampleReadyEvent;
    private CancellationTokenSource? _cts;
    private Task? _captureTask;
    private long _samplesCaptured;

    public AudioChannelKind Channel => AudioChannelKind.RemoteLoopback;
    public bool IsCapturing { get; private set; }

    public event EventHandler<AudioChunk>? ChunkCaptured;
    public event EventHandler<Exception>? CaptureFaulted;

    public ProcessLoopbackTrackCapturer(int targetProcessId)
    {
        if (!AppProcessEnumerator.IsProcessLoopbackSupportedOnCurrentOs())
        {
            throw new PlatformNotSupportedException(
                AppText.Format("Message008", (AppProcessEnumerator.MinimumProcessLoopbackBuild), (AppProcessEnumerator.CurrentOsBuild)));
        }
        _targetProcessId = (uint)targetProcessId;
    }

    public async Task StartAsync(long sessionStartQpc, CancellationToken ct = default)
    {
        if (IsCapturing)
            return;

        _samplesCaptured = 0;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // Must activate on an MTA thread (ThreadPool).
        _audioClient = await Task.Run(() => ActivateProcessLoopbackClientAsync(_targetProcessId), ct)
            .ConfigureAwait(false);

        // Process Loopback does NOT support GetMixFormat (E_NOTIMPL); specify explicit 16kHz PCM16 mono
        // with AUTOCONVERTPCM + SRC_DEFAULT_QUALITY so Windows audio engine converts cleanly.
        var format = ProcessLoopbackNative.WaveFormatEx.CreatePcm(TargetSampleRate, TargetBits, TargetChannels);
        IntPtr pFormat = Marshal.AllocHGlobal(Marshal.SizeOf<ProcessLoopbackNative.WaveFormatEx>());
        try
        {
            Marshal.StructureToPtr(format, pFormat, false);
            const uint flags = ProcessLoopbackNative.AudclntStreamFlagsLoopback
                | ProcessLoopbackNative.AudclntStreamFlagsEventCallback
                | ProcessLoopbackNative.AudclntStreamFlagsAutoConvertPcm
                | ProcessLoopbackNative.AudclntStreamFlagsSrcDefaultQuality;

            // 100ms buffer duration in 100-nanosecond units
            const long bufferDurationHns = 1_000_000;
            int hrInit = _audioClient.Initialize(
                ProcessLoopbackNative.AudclntShareModeShared,
                flags,
                bufferDurationHns,
                0,
                pFormat,
                IntPtr.Zero);
            Marshal.ThrowExceptionForHR(hrInit);
        }
        finally
        {
            Marshal.FreeHGlobal(pFormat);
        }

        _sampleReadyEvent = new AutoResetEvent(false);
        Marshal.ThrowExceptionForHR(_audioClient.SetEventHandle(_sampleReadyEvent.SafeWaitHandle.DangerousGetHandle()));

        var captureGuid = ProcessLoopbackNative.IidIAudioCaptureClient;
        Marshal.ThrowExceptionForHR(_audioClient.GetService(ref captureGuid, out object captureObj));
        _captureClient = (ProcessLoopbackNative.IAudioCaptureClientCom)captureObj;

        Marshal.ThrowExceptionForHR(_audioClient.Start());
        IsCapturing = true;

        _captureTask = Task.Run(() => CaptureLoop(_cts.Token), CancellationToken.None);
    }

    private void CaptureLoop(CancellationToken ct)
    {
        const int bytesPerFrame = TargetChannels * (TargetBits / 8);

        try
        {
            while (!ct.IsCancellationRequested && _captureClient is not null && _sampleReadyEvent is not null)
            {
                _sampleReadyEvent.WaitOne(100);
                if (ct.IsCancellationRequested)
                    break;

                while (true)
                {
                    int hrNext = _captureClient.GetNextPacketSize(out uint packetFrames);
                    if (hrNext == ProcessLoopbackNative.AudclntEDeviceInvalidated)
                        throw new COMException(AppText.Get("Message009"), hrNext);
                    if (hrNext < 0)
                        Marshal.ThrowExceptionForHR(hrNext);
                    if (packetFrames == 0)
                        break;

                    int hrBuf = _captureClient.GetBuffer(
                        out IntPtr pData,
                        out uint framesRead,
                        out uint flags,
                        out _,
                        out ulong packetTime);
                    if (hrBuf < 0)
                        Marshal.ThrowExceptionForHR(hrBuf);

                    try
                    {
                        int byteCount = (int)(framesRead * bytesPerFrame);
                        if (byteCount > 0)
                        {
                            var pcm = new byte[byteCount];
                            bool isSilent = (flags & ProcessLoopbackNative.AudclntBufferFlagsSilent) != 0;
                            if (!isSilent && pData != IntPtr.Zero)
                                Marshal.Copy(pData, pcm, 0, byteCount);

                            long offset = _samplesCaptured;
                            _samplesCaptured += framesRead;
                            float rms = isSilent ? 0f : AudioLevelHelper.ComputeRmsPcm16(pcm);
                            long chunkEndQpc = packetTime > 0 && (flags & ProcessLoopbackNative.AudclntBufferFlagsTimestampError) == 0
                                ? (long)(packetTime * (Stopwatch.Frequency / 10_000_000.0)
                                    + framesRead * (Stopwatch.Frequency / (double)TargetSampleRate))
                                : Stopwatch.GetTimestamp();

                            ChunkCaptured?.Invoke(this, new AudioChunk(
                                AudioChannelKind.RemoteLoopback,
                                pcm,
                                chunkEndQpc,
                                offset,
                                rms));
                        }
                    }
                    finally
                    {
                        _captureClient.ReleaseBuffer(framesRead);
                    }
                }
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            CaptureFaulted?.Invoke(this, ex);
        }
    }

    private static async Task<ProcessLoopbackNative.IAudioClientCom> ActivateProcessLoopbackClientAsync(uint targetPid)
    {
        var actParams = new ProcessLoopbackNative.AudioClientActivationParams
        {
            ActivationType = ProcessLoopbackNative.AudioClientActivationType.ProcessLoopback,
            ProcessLoopbackParams = new ProcessLoopbackNative.AudioClientProcessLoopbackParams
            {
                TargetProcessId = targetPid,
                ProcessLoopbackMode = ProcessLoopbackNative.ProcessLoopbackMode.IncludeTargetProcessTree
            }
        };

        int paramsSize = Marshal.SizeOf<ProcessLoopbackNative.AudioClientActivationParams>();
        IntPtr pParams = Marshal.AllocHGlobal(paramsSize);
        IntPtr pPropVar = Marshal.AllocHGlobal(Marshal.SizeOf<ProcessLoopbackNative.PropVariant>());

        try
        {
            Marshal.StructureToPtr(actParams, pParams, false);
            var propVar = new ProcessLoopbackNative.PropVariant
            {
                Vt = ProcessLoopbackNative.VtBlob,
                BlobVal = new ProcessLoopbackNative.Blob
                {
                    CbSize = (uint)paramsSize,
                    PBlobData = pParams
                }
            };
            Marshal.StructureToPtr(propVar, pPropVar, false);

            var handler = new ProcessLoopbackNative.CompletionHandler();
            int hr = ProcessLoopbackNative.ActivateAudioInterfaceAsync(
                ProcessLoopbackNative.VirtualAudioDeviceProcessLoopback,
                ProcessLoopbackNative.IidIAudioClient,
                pPropVar,
                handler,
                out _);
            Marshal.ThrowExceptionForHR(hr);

            return await handler.Task.ConfigureAwait(false);
        }
        finally
        {
            Marshal.FreeHGlobal(pPropVar);
            Marshal.FreeHGlobal(pParams);
        }
    }

    public async Task StopAsync()
    {
        // Initialization may allocate COM resources before IsCapturing becomes true.
        IsCapturing = false;
        _cts?.Cancel();
        _sampleReadyEvent?.Set();

        if (_captureTask is not null)
        {
            try { await _captureTask.ConfigureAwait(false); } catch { }
        }

        if (_audioClient is not null)
        {
            try { _audioClient.Stop(); } catch { }
            Marshal.ReleaseComObject(_audioClient);
            _audioClient = null;
        }

        if (_captureClient is not null)
        {
            Marshal.ReleaseComObject(_captureClient);
            _captureClient = null;
        }

        _sampleReadyEvent?.Dispose();
        _sampleReadyEvent = null;
        _cts?.Dispose();
        _cts = null;
    }

    public ValueTask DisposeAsync() => new(StopAsync());
}

/// <summary>
/// Captures default (or chosen) microphone using NAudio.Wasapi and resamples to 16kHz PCM16 mono.
/// </summary>
public sealed class MicrophoneTrackCapturer : IAudioTrackCapturer
{
    private readonly string? _deviceId;
    private WasapiCapture? _capture;
    private MMDevice? _device;
    private long _samplesCaptured;

    public AudioChannelKind Channel { get; }
    public bool IsCapturing { get; private set; }

    public event EventHandler<AudioChunk>? ChunkCaptured;
    public event EventHandler<Exception>? CaptureFaulted;

    public MicrophoneTrackCapturer(AudioChannelKind channel = AudioChannelKind.LocalMic, string? deviceId = null)
    {
        Channel = channel;
        _deviceId = deviceId;
    }

    public Task StartAsync(long sessionStartQpc, CancellationToken ct = default)
    {
        if (IsCapturing)
            return Task.CompletedTask;

        ct.ThrowIfCancellationRequested();
        _samplesCaptured = 0;
        MMDevice device;
        using (var enumerator = new MMDeviceEnumerator())
        {
            device = string.IsNullOrWhiteSpace(_deviceId)
                ? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
                : enumerator.GetDevice(_deviceId);
        }

        _device = device;
        _capture = new WasapiCapture(device);
        _capture.DataAvailable += OnDataAvailable;
        _capture.RecordingStopped += OnRecordingStopped;
        _capture.StartRecording();
        IsCapturing = true;
        return Task.CompletedTask;
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (_capture is null || e.BytesRecorded <= 0)
            return;

        long chunkEndQpc = Stopwatch.GetTimestamp();
        var pcm16 = AudioLevelHelper.ConvertTo16kMonoPcm16(e.Buffer, e.BytesRecorded, _capture.WaveFormat);
        if (pcm16.Length == 0)
            return;

        long offset = _samplesCaptured;
        _samplesCaptured += pcm16.Length / 2;
        float rms = AudioLevelHelper.ComputeRmsPcm16(pcm16);

        ChunkCaptured?.Invoke(this, new AudioChunk(
            Channel,
            pcm16,
            chunkEndQpc,
            offset,
            rms));
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        IsCapturing = false;
        if (e.Exception is not null)
            CaptureFaulted?.Invoke(this, e.Exception);
    }

    public Task StopAsync()
    {
        if (_capture is not null)
        {
            _capture.DataAvailable -= OnDataAvailable;
            _capture.RecordingStopped -= OnRecordingStopped;
            try { _capture.StopRecording(); } catch { }
            _capture.Dispose();
            _capture = null;
        }
        _device?.Dispose();
        _device = null;
        IsCapturing = false;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => new(StopAsync());
}

/// <summary>
/// Fallback endpoint loopback capture using NAudio WasapiLoopbackCapture for older Windows 10 builds.
/// </summary>
public sealed class SystemLoopbackTrackCapturer : IAudioTrackCapturer
{
    private WasapiLoopbackCapture? _capture;
    private long _samplesCaptured;

    public AudioChannelKind Channel => AudioChannelKind.RemoteLoopback;
    public bool IsCapturing { get; private set; }

    public event EventHandler<AudioChunk>? ChunkCaptured;
    public event EventHandler<Exception>? CaptureFaulted;

    public Task StartAsync(long sessionStartQpc, CancellationToken ct = default)
    {
        if (IsCapturing)
            return Task.CompletedTask;

        ct.ThrowIfCancellationRequested();
        _samplesCaptured = 0;
        _capture = new WasapiLoopbackCapture();
        _capture.DataAvailable += OnDataAvailable;
        _capture.RecordingStopped += OnRecordingStopped;
        _capture.StartRecording();
        IsCapturing = true;
        return Task.CompletedTask;
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (_capture is null || e.BytesRecorded <= 0)
            return;

        long chunkEndQpc = Stopwatch.GetTimestamp();
        var pcm16 = AudioLevelHelper.ConvertTo16kMonoPcm16(e.Buffer, e.BytesRecorded, _capture.WaveFormat);
        if (pcm16.Length == 0)
            return;

        long offset = _samplesCaptured;
        _samplesCaptured += pcm16.Length / 2;
        float rms = AudioLevelHelper.ComputeRmsPcm16(pcm16);

        ChunkCaptured?.Invoke(this, new AudioChunk(
            Channel,
            pcm16,
            chunkEndQpc,
            offset,
            rms));
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        IsCapturing = false;
        if (e.Exception is not null)
            CaptureFaulted?.Invoke(this, e.Exception);
    }

    public Task StopAsync()
    {
        if (_capture is not null)
        {
            _capture.DataAvailable -= OnDataAvailable;
            _capture.RecordingStopped -= OnRecordingStopped;
            try { _capture.StopRecording(); } catch { }
            _capture.Dispose();
            _capture = null;
        }
        IsCapturing = false;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => new(StopAsync());
}

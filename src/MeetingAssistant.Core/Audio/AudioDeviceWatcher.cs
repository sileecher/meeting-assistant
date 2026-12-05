using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace MeetingAssistant.Core.Audio;

public sealed record AudioDeviceChangeEvent(string Reason, string? DeviceId, DataFlow? Flow, Role? Role);

public sealed record AudioInputDeviceInfo(string DeviceId, string FriendlyName, bool IsDefault)
{
    public string Label => IsDefault ? AppText.Format("Message006", (FriendlyName)) : FriendlyName;
}

/// <summary>
/// Watches Windows Core Audio device changes (e.g., Bluetooth HFP profile switch,
/// headset unplugged, or default mic change) via IMMNotificationClient.
/// </summary>
public sealed class AudioDeviceWatcher : IMMNotificationClient, IDisposable
{
    private readonly MMDeviceEnumerator _enumerator;
    private bool _disposed;

    public event EventHandler<AudioDeviceChangeEvent>? DeviceChanged;

    public AudioDeviceWatcher()
    {
        _enumerator = new MMDeviceEnumerator();
        _enumerator.RegisterEndpointNotificationCallback(this);
    }

    public IReadOnlyList<AudioInputDeviceInfo> GetCaptureDevices()
    {
        var list = new List<AudioInputDeviceInfo>();
        string? defaultId = null;
        try
        {
            using var def = _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            defaultId = def.ID;
        }
        catch { }

        try
        {
            foreach (var dev in _enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (dev)
                {
                    list.Add(new AudioInputDeviceInfo(dev.ID, dev.FriendlyName, dev.ID == defaultId));
                }
            }
        }
        catch { }

        return list.OrderByDescending(d => d.IsDefault).ThenBy(d => d.FriendlyName).ToList();
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState)
        => DeviceChanged?.Invoke(this, new AudioDeviceChangeEvent($"DeviceStateChanged:{newState}", deviceId, null, null));

    public void OnDeviceAdded(string pwstrDeviceId)
        => DeviceChanged?.Invoke(this, new AudioDeviceChangeEvent("DeviceAdded", pwstrDeviceId, null, null));

    public void OnDeviceRemoved(string deviceId)
        => DeviceChanged?.Invoke(this, new AudioDeviceChangeEvent("DeviceRemoved", deviceId, null, null));

    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        => DeviceChanged?.Invoke(this, new AudioDeviceChangeEvent("DefaultDeviceChanged", defaultDeviceId, flow, role));

    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        => DeviceChanged?.Invoke(this, new AudioDeviceChangeEvent("PropertyValueChanged", pwstrDeviceId, null, null));

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            _enumerator.UnregisterEndpointNotificationCallback(this);
        }
        catch { }
        _enumerator.Dispose();
    }
}

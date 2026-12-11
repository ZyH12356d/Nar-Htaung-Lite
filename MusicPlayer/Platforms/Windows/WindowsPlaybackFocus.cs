using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using MusicPlayer.Services;

namespace MusicPlayer.Platforms.Windows;

internal sealed class WindowsPlaybackFocus : IPlaybackFocus, IDisposable
{
    private const uint Active = 1;
    private const int DeviceNotFound = unchecked((int)0x80070490);
    private IAudioDeviceEnumerator? _devices;
    private EndpointNotifications? _notifications;
    private string? _outputId;

    public event Action<PlaybackInterruption>? Interrupted;

    public bool TryAcquire()
    {
        if (_notifications is not null || DispatcherQueue.GetForCurrentThread() is not { } dispatcher) return true;
        try
        {
            _devices = (IAudioDeviceEnumerator)new AudioDeviceEnumerator();
            var notifications = new EndpointNotifications(dispatcher, OutputLost, DefaultChanged);
            Marshal.ThrowExceptionForHR(_devices.RegisterEndpointNotificationCallback(notifications));
            _notifications = notifications;
            _outputId = GetDefaultOutput(_devices);
        }
        catch (COMException ex)
        {
            Debug.WriteLine($"Could not watch Windows audio outputs: {ex.Message}");
            Release();
        }
        return true;
    }

    private static string? GetDefaultOutput(IAudioDeviceEnumerator devices)
    {
        if (devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var device) < 0 || device is null)
            return null;
        try { return device.GetId(out var id) >= 0 ? id : null; }
        finally { Marshal.ReleaseComObject(device); }
    }

    private void DefaultChanged(EndpointNotifications sender, string? next)
    {
        if (_notifications != sender || _devices is not { } devices || _outputId == next) return;
        var previous = _outputId;
        // A normal default switch can happen while both outputs are still connected.
        // When a headset goes away, Windows can report the replacement before reporting the removal.
        if (previous is not null && IsDisconnected(devices, previous)) OutputLost(sender, previous);
        else _outputId = next;
    }

    private static bool IsDisconnected(IAudioDeviceEnumerator devices, string id)
    {
        var result = devices.GetDevice(id, out var device);
        if (result < 0 || device is null) return result == DeviceNotFound;
        try { return device.GetState(out var state) >= 0 && (state & Active) == 0; }
        finally { Marshal.ReleaseComObject(device); }
    }

    private void OutputLost(EndpointNotifications sender, string id)
    {
        if (_notifications != sender || id != _outputId) return;
        _outputId = null;
        Interrupted?.Invoke(PlaybackInterruption.OutputDisconnected);
    }

    public void Release()
    {
        var devices = _devices;
        var notifications = _notifications;
        _devices = null;
        _notifications = null;
        _outputId = null;
        if (devices is null) return;
        if (notifications is not null) devices.UnregisterEndpointNotificationCallback(notifications);
        Marshal.ReleaseComObject(devices);
    }

    public void Dispose() => Release();

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class EndpointNotifications(DispatcherQueue dispatcher,
        Action<EndpointNotifications, string> lost, Action<EndpointNotifications, string?> changed) : IEndpointNotifications
    {
        public int OnDeviceStateChanged(string id, uint state)
        {
            if ((state & Active) == 0) dispatcher.TryEnqueue(() => lost(this, id));
            return 0;
        }

        public int OnDeviceAdded(string id) => 0;

        public int OnDeviceRemoved(string id)
        {
            dispatcher.TryEnqueue(() => lost(this, id));
            return 0;
        }

        public int OnDefaultDeviceChanged(DataFlow flow, Role role, string? id)
        {
            if (flow == DataFlow.Render && role == Role.Multimedia)
                dispatcher.TryEnqueue(() => changed(this, id));
            return 0;
        }

        public int OnPropertyValueChanged(string id, PropertyKey key) => 0;
    }

    private enum DataFlow { Render, Capture, All }
    private enum Role { Console, Multimedia, Communications }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid FormatId; public uint PropertyId; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class AudioDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(DataFlow flow, uint stateMask, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(DataFlow flow, Role role, out IAudioDevice? device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IAudioDevice? device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IEndpointNotifications notifications);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IEndpointNotifications notifications);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioDevice
    {
        [PreserveSig] int Activate(in Guid iid, uint classContext, nint parameters, out nint result);
        [PreserveSig] int OpenPropertyStore(uint access, out nint properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpointNotifications
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, uint state);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDefaultDeviceChanged(DataFlow flow, Role role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropertyKey key);
    }
}

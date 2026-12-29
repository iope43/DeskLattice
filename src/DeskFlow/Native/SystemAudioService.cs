using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;

namespace DeskFlow.Native;

internal sealed record AudioVolumeSnapshot(
    bool IsAvailable,
    float VolumeScalar,
    bool IsMuted,
    long DeviceGeneration)
{
    internal static readonly AudioVolumeSnapshot Unavailable = new(false, 0f, false, 0);
}

internal interface ISystemAudioBackend : IDisposable
{
    event Action<AudioVolumeSnapshot>? VolumeChanged;
    Task<AudioVolumeSnapshot> InitializeAsync(CancellationToken ct);
    Task<bool> SetVolumeAsync(float scalar, long expectedGeneration, CancellationToken ct);
    Task<bool> SetMuteAsync(bool muted, long expectedGeneration, CancellationToken ct);
}

/// <summary>
/// Manages default Windows audio output volume & mute state with strict P0-1 device-generation gating.
/// Discards stale notifications from previous endpoints and rejects writes targeting an outdated device generation.
/// </summary>
internal sealed class SystemAudioService : IDisposable
{
    private readonly ISystemAudioBackend backend;
    private readonly object sync = new();
    private AudioVolumeSnapshot current = AudioVolumeSnapshot.Unavailable;
    private bool started;
    private bool disposed;

    internal event Action<AudioVolumeSnapshot>? VolumeChanged;
    internal AudioVolumeSnapshot Current { get { lock (sync) return current; } }

    internal SystemAudioService(ISystemAudioBackend? customBackend = null)
    {
        backend = customBackend ?? new CoreAudioBackend();
        backend.VolumeChanged += OnBackendVolumeChanged;
    }

    internal async Task<AudioVolumeSnapshot> StartAsync(CancellationToken ct = default)
    {
        lock (sync)
        {
            if (disposed || started) return current;
            started = true;
        }
        var snap = await backend.InitializeAsync(ct);
        OnBackendVolumeChanged(snap);
        return Current;
    }

    internal Task<bool> SetVolumeAsync(float scalar, long? expectedGeneration = null)
    {
        AudioVolumeSnapshot snap;
        lock (sync)
        {
            if (disposed) return Task.FromResult(false);
            snap = current;
        }
        if (!snap.IsAvailable) return Task.FromResult(false);
        long gen = expectedGeneration ?? snap.DeviceGeneration;
        if (gen != snap.DeviceGeneration) return Task.FromResult(false);
        return backend.SetVolumeAsync(Math.Clamp(scalar, 0f, 1f), gen, CancellationToken.None);
    }

    internal Task<bool> SetMuteAsync(bool muted, long? expectedGeneration = null)
    {
        AudioVolumeSnapshot snap;
        lock (sync)
        {
            if (disposed) return Task.FromResult(false);
            snap = current;
        }
        if (!snap.IsAvailable) return Task.FromResult(false);
        long gen = expectedGeneration ?? snap.DeviceGeneration;
        if (gen != snap.DeviceGeneration) return Task.FromResult(false);
        return backend.SetMuteAsync(muted, gen, CancellationToken.None);
    }

    internal Task<bool> ToggleMuteAsync()
    {
        var snap = Current;
        return !snap.IsAvailable ? Task.FromResult(false) : SetMuteAsync(!snap.IsMuted, snap.DeviceGeneration);
    }

    internal Task<bool> StepVolumeAsync(float delta)
    {
        var snap = Current;
        if (!snap.IsAvailable) return Task.FromResult(false);
        float next = Math.Clamp(snap.VolumeScalar + delta, 0f, 1f);
        if (snap.IsMuted && delta > 0)
            _ = SetMuteAsync(false, snap.DeviceGeneration);
        return SetVolumeAsync(next, snap.DeviceGeneration);
    }

    private void OnBackendVolumeChanged(AudioVolumeSnapshot next)
    {
        AudioVolumeSnapshot? published = null;
        lock (sync)
        {
            if (disposed) return;
            // P0-1: Never allow an older device generation to overwrite a newer endpoint snapshot!
            if (next.DeviceGeneration < current.DeviceGeneration) return;
            if (current == next) return;
            current = next;
            published = next;
        }
        if (published is not null)
            VolumeChanged?.Invoke(published);
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
        }
        backend.VolumeChanged -= OnBackendVolumeChanged;
        backend.Dispose();
    }
}

/// <summary>
/// Zero-dependency Windows Core Audio COM backend (IMMDeviceEnumerator + IAudioEndpointVolume).
/// Enforces Astra P0-1 invariants:
/// - Dedicated MTA worker thread owns COM lifetime & ordered Unregister before Release.
/// - Strong references pin managed COM callbacks until UnregisterControlChangeNotify / UnregisterEndpointNotificationCallback complete.
/// - Device generation gates all reads, writes, and OnNotify callbacks (4-byte Win32 BOOL read synchronously inside OnNotify).
/// - Automatic rebind on default audio output hot-plug via IMMNotificationClient.
/// </summary>
internal sealed class CoreAudioBackend : ISystemAudioBackend
{
    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidIAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly Guid DeskFlowAudioEventContext = new("8E47C2D1-65F0-4E79-B61A-3B7D912F0C44");

    private const int DataFlowRender = 0; // eRender
    private const int RoleMultimedia = 1; // eMultimedia
    private const uint ClsCtxAll = 23;
    private const uint CoInitMultithreaded = 0x0;

    private readonly BlockingCollection<Action> queue = new();
    private readonly Thread worker;
    private volatile bool disposed;
    private long deviceGeneration;

    // Strong references owned exclusively by the MTA worker thread until explicitly unregistered!
    private IMMDeviceEnumerator? enumerator;
    private IMMDevice? endpointDevice;
    private IAudioEndpointVolume? endpointVolume;
    private VolumeNotifyCallback? activeVolumeCallback;
    private DeviceNotifyClient? deviceNotificationClient;

    public event Action<AudioVolumeSnapshot>? VolumeChanged;

    internal CoreAudioBackend()
    {
        worker = new Thread(WorkerLoop) { IsBackground = true, Name = "DeskFlow.CoreAudioWorker" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
    }

    public Task<AudioVolumeSnapshot> InitializeAsync(CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<AudioVolumeSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() =>
        {
            if (disposed || ct.IsCancellationRequested)
            {
                tcs.TrySetResult(AudioVolumeSnapshot.Unavailable);
                return;
            }
            var snap = InitializeOnWorker();
            tcs.TrySetResult(snap);
        }))
        {
            tcs.TrySetResult(AudioVolumeSnapshot.Unavailable);
        }
        return tcs.Task;
    }

    public Task<bool> SetVolumeAsync(float scalar, long expectedGeneration, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        float clamped = Math.Clamp(scalar, 0f, 1f);
        if (!TryPost(() =>
        {
            try
            {
                // P0-1: Reject stale writes if the default output device switched after the UI read the snapshot!
                if (disposed || ct.IsCancellationRequested ||
                    Volatile.Read(ref deviceGeneration) != expectedGeneration ||
                    endpointVolume is null)
                {
                    tcs.TrySetResult(false);
                    return;
                }
                int hr = endpointVolume.SetMasterVolumeLevelScalar(clamped, in DeskFlowAudioEventContext);
                if (hr >= 0)
                {
                    ReadAndEmitCurrentOnWorker(expectedGeneration);
                    tcs.TrySetResult(true);
                }
                else
                {
                    tcs.TrySetResult(false);
                }
            }
            catch { tcs.TrySetResult(false); }
        }))
        {
            tcs.TrySetResult(false);
        }
        return tcs.Task;
    }

    public Task<bool> SetMuteAsync(bool muted, long expectedGeneration, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() =>
        {
            try
            {
                if (disposed || ct.IsCancellationRequested ||
                    Volatile.Read(ref deviceGeneration) != expectedGeneration ||
                    endpointVolume is null)
                {
                    tcs.TrySetResult(false);
                    return;
                }
                int hr = endpointVolume.SetMute(muted, in DeskFlowAudioEventContext);
                if (hr >= 0)
                {
                    ReadAndEmitCurrentOnWorker(expectedGeneration);
                    tcs.TrySetResult(true);
                }
                else
                {
                    tcs.TrySetResult(false);
                }
            }
            catch { tcs.TrySetResult(false); }
        }))
        {
            tcs.TrySetResult(false);
        }
        return tcs.Task;
    }

    private void WorkerLoop()
    {
        bool comInit = CoInitializeEx(0, CoInitMultithreaded) >= 0;
        try
        {
            foreach (var job in queue.GetConsumingEnumerable())
            {
                try { job(); }
                catch { }
            }
        }
        finally
        {
            DetachEndpointOnWorker();
            DetachEnumeratorOnWorker();
            if (comInit) CoUninitialize();
            queue.Dispose();
        }
    }

    private AudioVolumeSnapshot InitializeOnWorker()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
            if (type is null) return AudioVolumeSnapshot.Unavailable;
            if (Activator.CreateInstance(type) is not IMMDeviceEnumerator enumObj)
                return AudioVolumeSnapshot.Unavailable;

            enumerator = enumObj;
            deviceNotificationClient = new DeviceNotifyClient(this);
            int hrReg = enumerator.RegisterEndpointNotificationCallback(deviceNotificationClient);
            if (hrReg < 0)
                deviceNotificationClient = null;

            return RebindEndpointOnWorker();
        }
        catch
        {
            DetachEndpointOnWorker();
            DetachEnumeratorOnWorker();
            return AudioVolumeSnapshot.Unavailable;
        }
    }

    private AudioVolumeSnapshot RebindEndpointOnWorker()
    {
        DetachEndpointOnWorker();
        long gen = Volatile.Read(ref deviceGeneration);
        if (disposed || enumerator is null)
        {
            var unavail = AudioVolumeSnapshot.Unavailable with { DeviceGeneration = gen };
            VolumeChanged?.Invoke(unavail);
            return unavail;
        }

        try
        {
            int hrDev = enumerator.GetDefaultAudioEndpoint(DataFlowRender, RoleMultimedia, out var dev);
            if (hrDev < 0 || dev is null)
            {
                var unavail = AudioVolumeSnapshot.Unavailable with { DeviceGeneration = gen };
                VolumeChanged?.Invoke(unavail);
                return unavail;
            }

            endpointDevice = dev;
            int hrAct = dev.Activate(in IidIAudioEndpointVolume, ClsCtxAll, 0, out var volObj);
            if (hrAct < 0 || volObj is not IAudioEndpointVolume vol)
            {
                DetachEndpointOnWorker();
                var unavail = AudioVolumeSnapshot.Unavailable with { DeviceGeneration = Volatile.Read(ref deviceGeneration) };
                VolumeChanged?.Invoke(unavail);
                return unavail;
            }

            endpointVolume = vol;
            var cb = new VolumeNotifyCallback(this, gen);
            int hrNotify = vol.RegisterControlChangeNotify(cb);
            if (hrNotify >= 0)
                activeVolumeCallback = cb;

            return ReadAndEmitCurrentOnWorker(gen);
        }
        catch
        {
            DetachEndpointOnWorker();
            var unavail = AudioVolumeSnapshot.Unavailable with { DeviceGeneration = Volatile.Read(ref deviceGeneration) };
            VolumeChanged?.Invoke(unavail);
            return unavail;
        }
    }

    private AudioVolumeSnapshot ReadAndEmitCurrentOnWorker(long expectedGen)
    {
        if (disposed || Volatile.Read(ref deviceGeneration) != expectedGen || endpointVolume is null)
            return AudioVolumeSnapshot.Unavailable with { DeviceGeneration = Volatile.Read(ref deviceGeneration) };

        int hrVol = endpointVolume.GetMasterVolumeLevelScalar(out float level);
        int hrMute = endpointVolume.GetMute(out bool muted);
        var snap = hrVol >= 0 && hrMute >= 0
            ? new AudioVolumeSnapshot(true, Math.Clamp(level, 0f, 1f), muted, expectedGen)
            : AudioVolumeSnapshot.Unavailable with { DeviceGeneration = expectedGen };
        VolumeChanged?.Invoke(snap);
        return snap;
    }

    private void OnEndpointNotifyFromRpc(long boundGen, float masterVolume, bool isMuted)
    {
        // P0-1: Drop any late notification from a superseded endpoint generation!
        if (disposed || Volatile.Read(ref deviceGeneration) != boundGen) return;
        VolumeChanged?.Invoke(new AudioVolumeSnapshot(true, Math.Clamp(masterVolume, 0f, 1f), isMuted, boundGen));
    }

    private void OnDefaultDeviceChangedFromRpc(int dataFlow, int role)
    {
        if (disposed || dataFlow != DataFlowRender || role != RoleMultimedia) return;
        TryPost(() => RebindEndpointOnWorker());
    }

    private void DetachEndpointOnWorker()
    {
        // Increment generation FIRST so any concurrent RPC callback from the old endpoint is immediately rejected
        Interlocked.Increment(ref deviceGeneration);

        if (endpointVolume is not null)
        {
            if (activeVolumeCallback is not null)
            {
                try { endpointVolume.UnregisterControlChangeNotify(activeVolumeCallback); } catch { }
                activeVolumeCallback = null;
            }
            try { Marshal.ReleaseComObject(endpointVolume); } catch { }
            endpointVolume = null;
        }

        if (endpointDevice is not null)
        {
            try { Marshal.ReleaseComObject(endpointDevice); } catch { }
            endpointDevice = null;
        }
    }

    private void DetachEnumeratorOnWorker()
    {
        if (enumerator is null) return;
        if (deviceNotificationClient is not null)
        {
            try { enumerator.UnregisterEndpointNotificationCallback(deviceNotificationClient); } catch { }
            deviceNotificationClient = null;
        }
        try { Marshal.ReleaseComObject(enumerator); } catch { }
        enumerator = null;
    }

    private bool TryPost(Action action)
    {
        if (disposed) return false;
        try { queue.Add(action); return true; }
        catch { return false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Interlocked.Increment(ref deviceGeneration);
        try { queue.CompleteAdding(); } catch { }
        if (Thread.CurrentThread != worker)
            worker.Join(TimeSpan.FromSeconds(1.5));
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint coInit);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(in Guid iid, uint clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
        [PreserveSig] int GetChannelCount(out uint channelCount);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, in Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, in Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, in Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, in Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, in Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(nint pNotify);
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, uint newState);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? defaultDeviceId);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, PropertyKey key);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    /// <summary>
    /// Reads AUDIO_VOLUME_NOTIFICATION_DATA synchronously during OnNotify:
    ///   offset  0: GUID  guidEventContext (16 bytes)
    ///   offset 16: BOOL  bMuted           (4-byte Win32 BOOL, != 0)
    ///   offset 20: float fMasterVolume    (4-byte IEEE-754 float)
    ///   offset 24: UINT  nChannels        (4 bytes)
    /// </summary>
    private sealed class VolumeNotifyCallback(CoreAudioBackend owner, long boundGeneration) : IAudioEndpointVolumeCallback
    {
        public int OnNotify(nint pNotify)
        {
            if (pNotify == 0) return 0;
            try
            {
                bool muted = Marshal.ReadInt32(pNotify, 16) != 0;
                float masterVol = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(pNotify, 20));
                owner.OnEndpointNotifyFromRpc(boundGeneration, masterVol, muted);
            }
            catch { }
            return 0;
        }
    }

    private sealed class DeviceNotifyClient(CoreAudioBackend owner) : IMMNotificationClient
    {
        public int OnDeviceStateChanged(string deviceId, uint newState) => 0;
        public int OnDeviceAdded(string deviceId) => 0;
        public int OnDeviceRemoved(string deviceId) => 0;
        public int OnDefaultDeviceChanged(int flow, int role, string? defaultDeviceId)
        {
            owner.OnDefaultDeviceChangedFromRpc(flow, role);
            return 0;
        }
        public int OnPropertyValueChanged(string deviceId, PropertyKey key) => 0;
    }
}

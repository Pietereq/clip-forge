using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace ClipForge.Core;

public sealed class AudioAppItem
{
    public uint pid { get; set; }
    public string process { get; set; } = "";
    public string name { get; set; } = "";
    public string title { get; set; } = "";
    public bool active { get; set; }
}

public sealed class MicrophoneItem
{
    public string id { get; set; } = "";
    public string name { get; set; } = "";
    public bool is_default { get; set; }
}

public sealed class WasapiPipeSession : IDisposable
{
    public string PipeName { get; }
    public string PipePath => $@"\\.\pipe\{PipeName}";
    public string TrackLabel { get; private set; }
    /// <summary>False for a reserve track that no program uses yet.</summary>
    public bool IsAssigned { get; private set; } = true;
    private uint _pendingPid;
    private readonly CancellationTokenSource _cts = new();
    private readonly ManualResetEventSlim _pipeReady = new(false);
    private readonly Thread _thread;
    public string? Error { get; private set; }

    public WasapiPipeSession(string pipeName, string trackLabel, Action<string, ManualResetEventSlim, CancellationToken> runner)
    {
        PipeName = pipeName;
        TrackLabel = trackLabel;
        _thread = new Thread(() =>
        {
            try
            {
                runner(pipeName, _pipeReady, _cts.Token);
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException) ReportError(ex.Message);
                _pipeReady.Set();
            }
        })
        {
            IsBackground = true
        };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    internal static WasapiPipeSession CreateSpare(string pipeName, Func<WasapiPipeSession, Action<string, ManualResetEventSlim, CancellationToken>> runner)
    {
        WasapiPipeSession? self = null;
        var ready = new ManualResetEventSlim(false);
        self = new WasapiPipeSession(pipeName, "", (pipe, r, ct) =>
        {
            ready.Wait(ct);
            runner(self!)(pipe, r, ct);
        }) { IsAssigned = false };
        ready.Set();
        return self;
    }

    /// <summary>Points a reserve track at a program that started making sound after recording began.</summary>
    public void Assign(uint pid, string label)
    {
        TrackLabel = label;
        IsAssigned = true;
        Volatile.Write(ref _pendingPid, pid);
    }

    internal uint TakePendingPid() => Interlocked.Exchange(ref _pendingPid, 0);

    internal void ReportError(string message)
    {
        Error = message;
        Log.Warn("dźwięk", $"Ścieżka „{TrackLabel}”: {message}");
    }

    public bool WaitPipeReady(int ms = 3000) => _pipeReady.Wait(ms) && Error == null;

    public void Dispose()
    {
        _cts.Cancel();
        try { _thread.Join(1200); } catch (Exception ignored) { Log.Ignored(ignored); }
        _pipeReady.Dispose();
        _cts.Dispose();
    }
}

public static class WasapiEngine
{
    private const string VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK = "VAD\\Process_Loopback";
    private const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    private const uint AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM = 0x80000000;
    private const uint AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY = 0x08000000;

    private static readonly HashSet<string> NoiseProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "svchost", "audiodg", "shellhost", "shellexperiencehost", "startmenuexperiencehost",
        "searchhost", "runtimebroker", "textinputhost", "applicationframehost", "systemsettings",
        "wallpaper64", "wallpaper32", "steamwebhelper", "steam", "epicwebhelper", "riotclientux",
        "steelseriessonar", "steelseriesgg", "steelseriesggclient", "msedgewebview2",
        "nvcontainer", "nvidia share", "clipforge", "system", "idle"
    };

    private static T RunMta<T>(Func<T> func)
    {
        T? result = default;
        Exception? err = null;
        var t = new Thread(() =>
        {
            try { result = func(); } catch (Exception ex) { err = ex; }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
        t.Join();
        if (err != null) throw err;
        return result!;
    }

    public static List<AudioAppItem> ListAudioApps(bool excludeSystemNoise = false)
    {
        return RunMta(() =>
        {
            var byProc = new Dictionary<string, AudioAppItem>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(0, 1, out var device));

                Guid iid = typeof(IAudioSessionManager2).GUID;
                Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23, IntPtr.Zero, out var mgrObj));
                var mgr = (IAudioSessionManager2)mgrObj;
                Marshal.ThrowExceptionForHR(mgr.GetSessionEnumerator(out var sessionEnum));
                Marshal.ThrowExceptionForHR(sessionEnum.GetCount(out int count));

                for (int i = 0; i < count; i++)
                {
                    if (sessionEnum.GetSession(i, out var ctrl) != 0 || ctrl == null) continue;
                    if (ctrl is not IAudioSessionControl2 ctrl2) continue;
                    if (ctrl2.GetProcessId(out uint pid) != 0 || pid == 0) continue;
                    ctrl.GetState(out int state);
                    if (state == 2) continue; // Expired

                    try
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        string pname = proc.ProcessName;
                        if (string.IsNullOrEmpty(pname)) continue;
                        if (excludeSystemNoise && NoiseProcesses.Contains(pname)) continue;

                        string title = "";
                        try { title = proc.MainWindowTitle ?? ""; } catch (Exception ignored) { Log.Ignored(ignored); }
                        string friendly = FriendlyAppName(pname, title);

                        if (!byProc.TryGetValue(pname, out var existing) || state == 1)
                        {
                            byProc[pname] = new AudioAppItem
                            {
                                pid = pid,
                                process = pname + ".exe",
                                name = friendly,
                                title = title,
                                active = state == 1
                            };
                        }
                    }
                    catch (Exception ignored) { Log.Ignored(ignored); }
                }
            }
            catch (Exception ignored) { Log.Ignored(ignored); }

            return byProc.Values
                .OrderByDescending(x => x.active)
                .ThenBy(x => x.name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        });
    }

    public static List<MicrophoneItem> ListMicrophones()
    {
        return RunMta(() =>
        {
            var list = new List<MicrophoneItem>();
            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(1, 1, out var coll));
                string defaultId = "";
                try
                {
                    if (enumerator.GetDefaultAudioEndpoint(1, 1, out var defDev) == 0 && defDev != null)
                        defDev.GetId(out defaultId);
                }
                catch (Exception ignored) { Log.Ignored(ignored); }

                Marshal.ThrowExceptionForHR(coll.GetCount(out uint count));
                for (uint i = 0; i < count; i++)
                {
                    if (coll.Item(i, out var dev) != 0 || dev == null) continue;
                    dev.GetId(out string id);
                    string name = GetDeviceFriendlyName(dev) ?? $"Mikrofon {i + 1}";
                    list.Add(new MicrophoneItem
                    {
                        id = id,
                        name = name,
                        is_default = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase)
                    });
                }
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
            return list;
        });
    }

    public static WasapiPipeSession StartProcessLoopback(uint pid, string pipeName, string label)
    {
        return new WasapiPipeSession(pipeName, label, (pipe, ready, ct) =>
        {
            RunCaptureLoop(ActivateProcessClient(pid), AUDCLNT_STREAMFLAGS_LOOPBACK, pipe, ready, ct);
        });
    }

    /// <summary>
    /// A reserve track: silence until a program is assigned, then that program's sound.
    /// Thanks to it Discord opened mid-game is recorded without restarting the capture and losing the buffer.
    /// </summary>
    public static WasapiPipeSession StartSpare(string pipeName) =>
        WasapiPipeSession.CreateSpare(pipeName, session => (pipe, ready, ct) => RunSpareLoop(session, pipe, ready, ct));

    private static IAudioClient ActivateProcessClient(uint pid)
    {
        var actParams = new AUDIOCLIENT_ACTIVATION_PARAMS
        {
            ActivationType = 1,
            TargetProcessId = pid,
            ProcessLoopbackMode = 0
        };
        int size = Marshal.SizeOf<AUDIOCLIENT_ACTIVATION_PARAMS>();
        IntPtr pParams = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(actParams, pParams, false);
            var prop = new PROPVARIANT_BLOB { vt = 65, cbSize = (uint)size, pBlobData = pParams };
            var handler = new ActivateCompletionHandler();
            Guid iidAudioClient = typeof(IAudioClient).GUID;
            Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync(
                VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, ref iidAudioClient, ref prop, handler, out _));
            if (!handler.Wait(4000)) throw new TimeoutException("Process loopback activation timeout");
            Marshal.ThrowExceptionForHR(handler.ActivateResult);
            return (IAudioClient)handler.ActivatedInterface;
        }
        finally
        {
            Marshal.FreeHGlobal(pParams);
        }
    }

    private static void RunSpareLoop(WasapiPipeSession session, string pipeName, ManualResetEventSlim ready, CancellationToken ct)
    {
        using var server = new NamedPipeServerStream(
            pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 48000 * FrameSize);
        ready.Set();
        try { server.WaitForConnectionAsync(ct).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException) { return; }

        var writer = new PipeAudioWriter(server);
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        try
        {
            while (!ct.IsCancellationRequested && server.IsConnected)
            {
                uint pid = session.TakePendingPid();
                if (pid != 0)
                {
                    try { client?.Stop(); } catch (COMException) { }
                    capture = null;
                    try
                    {
                        client = ActivateProcessClient(pid);
                        capture = OpenCapture(client, AUDCLNT_STREAMFLAGS_LOOPBACK);
                        Marshal.ThrowExceptionForHR(client.Start());
                    }
                    catch (Exception ex)
                    {
                        client = null;
                        capture = null;
                        session.ReportError(ex.Message);
                    }
                }

                bool gotData = capture != null && writer.Drain(capture);
                if (!gotData)
                {
                    writer.FillSilence();
                    Thread.Sleep(capture == null ? 20 : 5);
                }
            }
        }
        catch (IOException) { /* ffmpeg closed its end */ }
        finally
        {
            try { client?.Stop(); } catch (COMException) { }
        }
    }

    public static WasapiPipeSession StartSystemLoopback(string pipeName, string label)
    {
        return new WasapiPipeSession(pipeName, label, (pipe, ready, ct) =>
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(0, 1, out var device));
            Guid iid = typeof(IAudioClient).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23, IntPtr.Zero, out var obj));
            var client = (IAudioClient)obj;
            uint flags = AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
            RunCaptureLoop(client, flags, pipe, ready, ct);
        });
    }

    public static WasapiPipeSession StartMicrophone(string deviceId, string pipeName, string label)
    {
        return new WasapiPipeSession(pipeName, label, (pipe, ready, ct) =>
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            IMMDevice device;
            if (string.IsNullOrEmpty(deviceId) || deviceId == "default")
                Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(1, 1, out device));
            else
                Marshal.ThrowExceptionForHR(enumerator.GetDevice(deviceId, out device));

            Guid iid = typeof(IAudioClient).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23, IntPtr.Zero, out var obj));
            var client = (IAudioClient)obj;
            uint flags = AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
            RunCaptureLoop(client, flags, pipe, ready, ct);
        });
    }

    private const int FrameSize = 4; // 16-bit stereo

    private static IAudioCaptureClient OpenCapture(IAudioClient client, uint streamFlags)
    {
        var fmt = new WAVEFORMATEX
        {
            wFormatTag = 1,
            nChannels = 2,
            nSamplesPerSec = 48000,
            wBitsPerSample = 16,
            nBlockAlign = FrameSize,
            nAvgBytesPerSec = 48000 * FrameSize,
            cbSize = 0
        };
        IntPtr pFmt = Marshal.AllocHGlobal(Marshal.SizeOf<WAVEFORMATEX>());
        try
        {
            Marshal.StructureToPtr(fmt, pFmt, false);
            Marshal.ThrowExceptionForHR(client.Initialize(0, streamFlags, 2_000_000, 0, pFmt, Guid.Empty));
        }
        finally
        {
            Marshal.FreeHGlobal(pFmt);
        }

        Guid iidCap = typeof(IAudioCaptureClient).GUID;
        Marshal.ThrowExceptionForHR(client.GetService(ref iidCap, out var capObj));
        return (IAudioCaptureClient)capObj;
    }

    /// <summary>Feeds one pipe and pads gaps with silence, so every track stays in step with the clock.</summary>
    private sealed class PipeAudioWriter
    {
        private readonly NamedPipeServerStream _pipe;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly byte[] _silence = new byte[4800 * FrameSize];
        private byte[] _buf = new byte[48000 * FrameSize];
        private long _frames;

        public PipeAudioWriter(NamedPipeServerStream pipe) => _pipe = pipe;

        public bool Drain(IAudioCaptureClient capture)
        {
            if (capture.GetNextPacketSize(out uint packetFrames) != 0) return false;
            bool any = false;
            while (packetFrames > 0)
            {
                if (capture.GetBuffer(out IntPtr ptr, out uint numFrames, out uint flags, out _, out _) != 0) break;
                int bytes = (int)numFrames * FrameSize;
                if (bytes > 0)
                {
                    any = true;
                    if (bytes > _buf.Length) _buf = new byte[bytes];
                    if ((flags & 0x2) != 0 || ptr == IntPtr.Zero) Array.Clear(_buf, 0, bytes);
                    else Marshal.Copy(ptr, _buf, 0, bytes);
                }
                capture.ReleaseBuffer(numFrames);
                if (bytes > 0)
                {
                    _pipe.Write(_buf, 0, bytes);
                    _frames += numFrames;
                }
                if (capture.GetNextPacketSize(out packetFrames) != 0) break;
            }
            return any;
        }

        public void FillSilence()
        {
            long deficit = _clock.ElapsedMilliseconds * 48L - _frames;
            if (deficit < 480) return;
            long n = Math.Min(deficit, _silence.Length / FrameSize);
            _pipe.Write(_silence, 0, (int)n * FrameSize);
            _frames += n;
        }
    }

    private static void RunCaptureLoop(IAudioClient client, uint streamFlags, string pipeName, ManualResetEventSlim ready, CancellationToken ct)
    {
        var capture = OpenCapture(client, streamFlags);
        using var server = new NamedPipeServerStream(
            pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 48000 * FrameSize);
        ready.Set();

        try { server.WaitForConnectionAsync(ct).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException) { return; }

        Marshal.ThrowExceptionForHR(client.Start());
        var writer = new PipeAudioWriter(server);
        try
        {
            while (!ct.IsCancellationRequested && server.IsConnected)
            {
                if (writer.Drain(capture)) continue;
                writer.FillSilence();
                Thread.Sleep(5);
            }
        }
        catch (IOException) { /* ffmpeg closed its end */ }
        finally
        {
            try { client.Stop(); } catch (COMException) { }
        }
    }

    private static string FriendlyAppName(string procName, string title)
    {
        string low = procName.ToLowerInvariant();
        if (low is "discord" or "discordptb" or "discordcanary") return "Discord";
        if (low == "spotify") return "Spotify";
        if (low == "chrome") return "Chrome";
        if (low == "msedge") return "Edge";
        if (low == "firefox") return "Firefox";
        if (low == "zen") return "Zen Browser";
        if (low is "opera" or "opera_gx") return "Opera";
        if (low == "cs2") return "Counter-Strike 2";
        if (low.Contains("marvel")) return "Marvel Rivals";
        if (low.Contains("valorant")) return "VALORANT";
        if (low.Contains("league")) return "League of Legends";
        if (low == "robloxplayerbeta") return "Roblox";
        if (low == "project8" || low.Contains("deadlock")) return "Deadlock";
        if (!string.IsNullOrWhiteSpace(title) && title.Length <= 32) return title;
        return procName;
    }

    private static string? GetDeviceFriendlyName(IMMDevice dev)
    {
        if (dev.OpenPropertyStore(0, out var store) != 0 || store == null) return null;
        var key = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
        if (store.GetValue(ref key, out var val) != 0) return null;
        try
        {
            if (val.vt == 31 && val.pwszVal != IntPtr.Zero) return Marshal.PtrToStringUni(val.pwszVal);
        }
        finally { PropVariantClear(ref val); }
        return null;
    }

    [DllImport("mmdevapi.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        ref Guid riid,
        ref PROPVARIANT_BLOB activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation activationOperation);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag, nChannels;
        public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Explicit)]
    private struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr pwszVal; [FieldOffset(16)] public IntPtr reserved; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PROPVARIANT_BLOB { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public uint cbSize; [FieldOffset(16)] public IntPtr pBlobData; }

    [StructLayout(LayoutKind.Sequential)]
    private struct AUDIOCLIENT_ACTIVATION_PARAMS { public int ActivationType; public uint TargetProcessId; public int ProcessLoopbackMode; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection { int GetCount(out uint pcDevices); int Item(uint nDevice, out IMMDevice ppDevice); }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore { int GetCount(out uint cProps); int GetAt(uint iProp, out PROPERTYKEY pkey); int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv); }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IAudioSessionControl SessionControl);
        int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr AudioVolume);
        int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator { int GetCount(out int SessionCount); int GetSession(int SessionCount, out IAudioSessionControl Session); }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl { int GetState(out int pRetVal); int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal); }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        int GetState(out int pRetVal);
        int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        int GetGroupingParam(out Guid pRetVal);
        int SetGroupingParam(ref Guid Override, ref Guid EventContext);
        int RegisterAudioSessionNotification(IntPtr NewNotifications);
        int UnregisterAudioSessionNotification(IntPtr NewNotifications);
        int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        int GetProcessId(out uint pRetVal);
        int IsSystemSoundsSession();
        int SetDuckingPreference(bool optOut);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        int Initialize(int ShareMode, uint StreamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, Guid AudioSessionGuid);
        int GetBufferSize(out uint pNumBufferFrames);
        int GetStreamLatency(out long phnsLatency);
        int GetCurrentPadding(out uint pNumPaddingFrames);
        int IsFormatSupported(int ShareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        int GetMixFormat(out IntPtr ppDeviceFormat);
        int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        int Start(); int Stop(); int Reset();
        int SetEventHandle(IntPtr eventHandle);
        int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
        int ReleaseBuffer(uint NumFramesRead);
        int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        int GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        void ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
    }

    [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgileObject { }

    [ComVisible(true)]
    private sealed class ActivateCompletionHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        private readonly ManualResetEventSlim _done = new(false);
        public int ActivateResult;
        public object ActivatedInterface = null!;
        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation op) { op.GetActivateResult(out ActivateResult, out ActivatedInterface); _done.Set(); }
        public bool Wait(int ms) => _done.Wait(ms);
    }
}

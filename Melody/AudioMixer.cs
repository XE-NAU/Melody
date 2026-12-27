using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Melody;

// One app in the mixer. Every sound session of the same app shares a row, and Key names that row between refreshes.
// Icon is where its picture can be found: a program file, or a shell:AppsFolder name for a Store app.
internal sealed record MixerApp(string Key, string Name, string? Icon, bool Active, double Volume, bool Muted);

// What the mixer shows: the default output device and the apps playing through it. Volumes run from 0 to 100.
internal sealed record MixerState(bool Available, string Device, double Volume, bool Muted, IReadOnlyList<MixerApp> Apps)
{
    public static readonly MixerState None = new(false, "", 0, false, []);
}

// The Windows volume mixer, through Core Audio. Nothing stays open between calls, so the next call simply
// finds whichever device is the default by then. Safe to call from any thread at any time; nothing here throws.
internal static class AudioMixer
{
    public const string SystemSounds = "system";

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, (string Name, string? Icon)> Known = new(StringComparer.OrdinalIgnoreCase);
    private static string deviceId = "", deviceName = "";

    public static MixerState Snapshot() => Use(MixerState.None, Read);

    public static bool SetMasterVolume(double percent) =>
        ChangeMaster(endpoint => endpoint.SetMasterVolumeLevelScalar(Scalar(percent), Guid.Empty));

    public static bool SetMasterMuted(bool muted) => ChangeMaster(endpoint => endpoint.SetMute(muted, Guid.Empty));

    public static bool SetAppVolume(string key, double percent) =>
        ChangeApp(key, volume => volume.SetMasterVolume(Scalar(percent), Guid.Empty));

    public static bool SetAppMuted(string key, bool muted) => ChangeApp(key, volume => volume.SetMute(muted, Guid.Empty));

    // Every public member goes through here: one caller at a time, the default output device opened and
    // released again, and any failure turned into the fallback answer.
    private static T Use<T>(T fallback, Func<IMMDevice, T> work)
    {
        lock (Gate)
        {
            IMMDeviceEnumerator? devices = null;
            IMMDevice? device = null;
            try
            {
                devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                bool found = devices.GetDefaultAudioEndpoint(Render, Multimedia, out device) == 0 && device != null;
                return found ? work(device!) : fallback;
            }
            // COM interop can fail in many ways (no audio service, a device unplugged halfway through a call),
            // and none of them may reach the caller.
            catch (Exception)
            {
                return fallback;
            }
            finally
            {
                Release(device);
                Release(devices);
            }
        }
    }

    private static MixerState Read(IMMDevice device)
    {
        var endpoint = Activate<IAudioEndpointVolume>(device);
        if (endpoint == null) return MixerState.None;
        float level;
        bool muted;
        try
        {
            endpoint.GetMasterVolumeLevelScalar(out level);
            endpoint.GetMute(out muted);
        }
        finally
        {
            Release(endpoint);
        }

        var apps = new Dictionary<string, MixerApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in Sessions(device))
        {
            // An app with several sessions is shown by the one that is playing.
            if (apps.TryGetValue(session.Key, out var seen) && (seen.Active || !session.Active)) continue;
            session.Volume.GetMasterVolume(out float share);
            session.Volume.GetMute(out bool silent);
            var (name, icon) = Present(session);
            apps[session.Key] = new MixerApp(session.Key, name, icon, session.Active, share * 100d, silent);
        }
        var sorted = apps.Values.OrderByDescending(app => app.Active)
            .ThenBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(app => app.Key, StringComparer.OrdinalIgnoreCase).ToList();
        return new MixerState(true, DeviceName(device), level * 100d, muted, sorted);
    }

    // Success here includes "it was already like that", which Windows reports as a positive result.
    private static bool ChangeMaster(Func<IAudioEndpointVolume, int> change) => Use(false, device =>
    {
        var endpoint = Activate<IAudioEndpointVolume>(device);
        if (endpoint == null) return false;
        try
        {
            return change(endpoint) >= 0;
        }
        finally
        {
            Release(endpoint);
        }
    });

    private static bool ChangeApp(string key, Func<ISimpleAudioVolume, int> change) => Use(false, device =>
    {
        bool changed = false;
        foreach (var session in Sessions(device))
        {
            if (string.Equals(session.Key, key, StringComparison.OrdinalIgnoreCase)) changed |= change(session.Volume) >= 0;
        }
        return changed;
    });

    private static float Scalar(double percent) => (float)(Math.Clamp(percent, 0, 100) / 100);

    // A session that is still alive, and the app it belongs to. Volume is the same COM object as the session itself.
    private sealed record Session(string Key, Owner Owner, int ProcessId, bool Active, string Label, ISimpleAudioVolume Volume);

    // What Windows tells us about a running program: its file and, for a Store app, the id it is installed under.
    // Both are missing for a process we are not allowed to look at.
    private sealed record Owner(string? Path, string? StoreId);

    // Walks the sessions of a device. Each one is released as soon as the caller moves on to the next.
    private static IEnumerable<Session> Sessions(IMMDevice device)
    {
        var manager = Activate<IAudioSessionManager2>(device);
        IAudioSessionEnumerator? list = null;
        try
        {
            if (manager == null || manager.GetSessionEnumerator(out list) != 0 || list == null) yield break;
            list.GetCount(out int count);
            for (int index = 0; index < count; index++)
            {
                if (list.GetSession(index, out var control) != 0 || control == null) continue;
                try
                {
                    if (Describe(control) is { } session) yield return session;
                }
                finally
                {
                    Release(control);
                }
            }
        }
        finally
        {
            Release(list);
            Release(manager);
        }
    }

    private static Session? Describe(IAudioSessionControl control)
    {
        if (control is not IAudioSessionControl2 details || control is not ISimpleAudioVolume volume) return null;
        if (control.GetState(out int state) != 0 || state == Expired) return null;
        bool active = state == Playing;
        if (details.IsSystemSoundsSession() == 0) return new Session(SystemSounds, new Owner(null, null), 0, active, "", volume);

        details.GetProcessId(out uint id);
        if (Running((int)id) is not { } owner) return null;
        control.GetDisplayName(out string? label);
        // A Store app is one app however many programs it runs; anything else is told apart by its program file.
        return new Session(owner.StoreId ?? owner.Path ?? $"pid:{id}", owner, (int)id, active, label ?? "", volume);
    }

    // The name and the picture source an app is shown with, worked out once per app.
    private static (string Name, string? Icon) Present(Session session)
    {
        if (session.Key == SystemSounds) return ("System sounds", null);
        if (session.Owner.Path is not { } path)
        {
            // All we have is what the session calls itself (names starting with @ point into a resource file
            // instead of being a name) or the bare process name.
            bool labelled = session.Label.Length > 0 && session.Label[0] != '@';
            return (labelled ? session.Label : ProcessName(session.ProcessId) ?? "Unknown app", null);
        }
        if (Known.TryGetValue(session.Key, out var known)) return known;

        // A Store app keeps its name and picture in its package ("WhatsApp", not "WhatsApp.Root");
        // an ordinary program keeps them in its own file.
        string? name = session.Owner.StoreId is { } id ? StoreName(id) : null;
        string icon = name == null ? path : @"shell:AppsFolder\" + session.Owner.StoreId;
        if (Known.Count > 500) Known.Clear();
        return Known[session.Key] = (name ?? Description(path), icon);
    }

    private static string? StoreName(string id)
    {
        try
        {
            string name = Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(id).DisplayInfo.DisplayName;
            return name.Length > 0 ? name : null;
        }
        // Helper processes of a Store app carry an id that is not an app ("element not found"), and
        // Windows reports that and its other failures as assorted exception types.
        catch (Exception)
        {
            return null;
        }
    }

    // The program's own description ("Google Chrome"), or its file name when it has none.
    private static string Description(string path)
    {
        try
        {
            if (FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() is { Length: > 0 } name) return name;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
        return Path.GetFileNameWithoutExtension(path);
    }

    private static string? ProcessName(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.ProcessName;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    // Null means the process is gone, and so its session is on its way out too.
    private static Owner? Running(int id)
    {
        IntPtr process = OpenProcess(QueryLimitedInformation, false, id);
        // Refused: the process is there but protected (a service, or a program of another user).
        if (process == IntPtr.Zero) return Marshal.GetLastWin32Error() == AccessDenied ? new Owner(null, null) : null;
        try
        {
            var text = new char[1024];
            int length = text.Length;
            if (!QueryFullProcessImageName(process, 0, text, ref length)) return null;
            string path = new(text, 0, length);
            // Only Store apps have an id; its length counts the closing zero.
            length = text.Length;
            bool store = GetApplicationUserModelId(process, ref length, text) == 0 && length > 1;
            return new Owner(path, store ? new string(text, 0, length - 1) : null);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    // "Speakers (Realtek Audio)". Looked up once per device, because it means opening the device's property store.
    private static string DeviceName(IMMDevice device)
    {
        if (device.GetId(out string? id) != 0 || id == null) return "";
        if (id == deviceId) return deviceName;

        string name = "";
        if (device.OpenPropertyStore(0, out var properties) == 0 && properties != null)
        {
            // The value comes back as a PROPVARIANT: its type in the first two bytes, the string pointer at byte 8.
            IntPtr value = Marshal.AllocCoTaskMem(24);
            try
            {
                var key = new PropertyKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };
                if (properties.GetValue(key, value) == 0)
                {
                    if (Marshal.ReadInt16(value) == WideString) name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(value, 8)) ?? "";
                    PropVariantClear(value);
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(value);
                Release(properties);
            }
        }
        (deviceId, deviceName) = (id, name);
        return name;
    }

    private static T? Activate<T>(IMMDevice device) where T : class
    {
        device.Activate(typeof(T).GUID, AllContexts, IntPtr.Zero, out object? instance);
        if (instance is T wanted) return wanted;
        Release(instance);
        return null;
    }

    private static void Release(object? com)
    {
        if (com != null) Marshal.ReleaseComObject(com);
    }

    private const int Render = 0, Multimedia = 1, AllContexts = 23;
    private const int Playing = 1, Expired = 2;
    private const int QueryLimitedInformation = 0x1000, AccessDenied = 5;
    private const short WideString = 31;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, [Out] char[] text, ref int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref int length, [Out] char[] id);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(IntPtr value);

    // The Core Audio interfaces below list their methods in the order Windows defines them, because that
    // order is how a call finds its method. Methods Melody never calls are kept only to hold their place.

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Format;
        public int Id;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator
    {
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice? device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(in Guid type, int context, IntPtr options, [MarshalAs(UnmanagedType.IUnknown)] out object? instance);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore? properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? id);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key, IntPtr value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr listener);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr listener);
        [PreserveSig] int GetChannelCount(out int count);
        [PreserveSig] int SetMasterVolumeLevel(float decibels, in Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, in Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float decibels);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(int channel, float decibels, in Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, in Guid context);
        [PreserveSig] int GetChannelVolumeLevel(int channel, out float decibels);
        [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, in Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr session, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr session, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator? sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl? session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string? name);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string? name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, in Guid context);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string? path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, in Guid context);
        [PreserveSig] int GetGroupingParam(out Guid group);
        [PreserveSig] int SetGroupingParam(in Guid group, in Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr listener);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr listener);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string? id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string? id);
        [PreserveSig] int GetProcessId(out uint id);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, in Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, in Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}

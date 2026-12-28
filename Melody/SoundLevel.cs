using System.Runtime.InteropServices;

namespace Melody;

// How loud the PC's sound is at this moment, so the sound bars can move with the music instead of at random.
// Only the level meter of the speakers is read; no sound is recorded.
internal static class SoundLevel
{
    private static IMeter? meter;
    private static DateTime opened, read;
    private static double level = .55, loudest;

    // Between 0 and 1, compared with the loudest moment heard lately, so quiet and loud volumes both move the bars.
    // When nothing can be heard (muted, or the meter is not available) a steady middle value is returned.
    internal static double Now()
    {
        var now = DateTime.UtcNow;
        if ((now - read).TotalMilliseconds < 25) return level;
        read = now;
        float peak = 0;
        try
        {
            // The meter is fetched again every few seconds, so it follows a change of speakers or headphones.
            if (meter == null || (now - opened).TotalSeconds > 5)
            {
                Release(meter);
                meter = null;
                opened = now;
                meter = Open();
            }
            if (meter == null || meter.GetPeakValue(out peak) != 0) peak = 0;
        }
        catch (Exception error) when (error is COMException or InvalidCastException or UnauthorizedAccessException or InvalidOperationException)
        {
            meter = null;
        }
        loudest = Math.Max(peak, loudest * .995);
        double heard = loudest < .002 ? .55 : Math.Clamp(peak / loudest, 0, 1);
        level += (heard - level) * (heard > level ? .65 : .22);
        return level;
    }

    private static IMeter? Open()
    {
        var devices = (IDevices)new Devices();
        try
        {
            // The speakers or headphones that music plays through.
            if (devices.GetDefaultAudioEndpoint(0, 1, out var device) != 0 || device == null) return null;
            try
            {
                return device.Activate(typeof(IMeter).GUID, 23, 0, out object? found) == 0 ? found as IMeter : null;
            }
            finally
            {
                Release(device);
            }
        }
        finally
        {
            Release(devices);
        }
    }

    private static void Release(object? com)
    {
        if (com != null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class Devices
    {
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevices
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int state, out nint list);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, [MarshalAs(UnmanagedType.Interface)] out IDevice? device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(in Guid type, int context, nint options, [MarshalAs(UnmanagedType.IUnknown)] out object? instance);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMeter
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }
}

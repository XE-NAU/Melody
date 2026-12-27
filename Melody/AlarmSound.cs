using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Melody;

// The timer alarm. The tone is generated here, so it needs no sound file and ignores the Windows sound scheme.
internal static class AlarmSound
{
    private const int SampleRate = 44100;
    private const double Level = 0.5;
    private const uint Async = 0x1, NoDefault = 0x2, Memory = 0x4, Loop = 0x8;
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);
    private static byte[]? _wave;
    private static DispatcherTimer? _limit;

    // Start and Stop belong to the UI thread. Neither waits for the sound.
    internal static void Start()
    {
        Stop();
        _wave ??= CreateWave();
        if (!PlaySound(_wave, IntPtr.Zero, Memory | Async | Loop | NoDefault)) return;

        _limit = new DispatcherTimer { Interval = Limit };
        _limit.Tick += (_, _) => Stop();
        _limit.Start();
    }

    internal static void Stop()
    {
        if (_limit == null) return;
        _limit.Stop();
        _limit = null;
        PlaySound(null, IntPtr.Zero, 0);
    }

    // A 16-bit mono PCM WAV: four short beeps alternating between two notes, then a pause before the loop repeats.
    internal static byte[] CreateWave()
    {
        const double beep = 0.16, slot = 0.22, length = 1.6;
        double[] notes = [880, 1174.66, 880, 1174.66];
        int samples = (int)(SampleRate * length), bytes = samples * 2;

        // Windows plays the buffer in the background, so it lives on the pinned heap where it never moves.
        var wave = GC.AllocateArray<byte>(44 + bytes, pinned: true);
        using var writer = new BinaryWriter(new MemoryStream(wave));
        writer.Write("RIFF"u8);
        writer.Write(36 + bytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(SampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(bytes);

        for (int i = 0; i < samples; i++)
        {
            double time = (double)i / SampleRate;
            int note = (int)(time / slot);
            double elapsed = time - note * slot, sample = 0;
            if (note < notes.Length && elapsed < beep)
            {
                // Fading in and out keeps each beep from clicking.
                double fade = Math.Min(1, Math.Min(elapsed / 0.01, (beep - elapsed) / 0.04));
                sample = Level * fade * Math.Sin(2 * Math.PI * notes[note] * elapsed);
            }
            writer.Write((short)(sample * short.MaxValue));
        }
        return wave;
    }

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(byte[]? sound, IntPtr module, uint flags);
}

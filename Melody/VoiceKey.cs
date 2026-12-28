using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Melody;

// Keeps the ElevenLabs key on this PC, encrypted by Windows for the signed-in user. It lives in its own file,
// never in settings.json, so the key cannot leave the PC with the settings. A missing, damaged or foreign file
// simply means there is no key.
internal static class VoiceKey
{
    private static readonly byte[] Purpose = "Melody.VoiceKey"u8.ToArray();
    private static readonly object Gate = new();
    private static string path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Melody", "voice.key");
    private static string? known;
    private static bool read;

    internal static event Action? Changed;

    // Where the key is kept. The checks point this at a temporary folder.
    internal static string FilePath
    {
        get => path;
        set
        {
            lock (Gate)
            {
                path = value;
                read = false;
            }
        }
    }

    internal static bool Has => Read() is not null;

    // The last four characters, the only part of the key that is ever shown.
    internal static string? Ending => Read() is { } key ? key[^4..] : null;

    // What a key may look like: letters, digits, "_" and "-". Anything else could not be sent as a request header.
    internal static bool Valid(string? key) => key is { Length: >= 20 and <= 200 } &&
        key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    internal static string? Read()
    {
        lock (Gate)
        {
            if (read) return known;
            read = true;
            known = null;
            try
            {
                if (!File.Exists(path)) return null;
                string key = Encoding.UTF8.GetString(
                    ProtectedData.Unprotect(File.ReadAllBytes(path), Purpose, DataProtectionScope.CurrentUser));
                if (Valid(key)) known = key;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException
                or NotSupportedException or ArgumentException)
            {
            }
            return known;
        }
    }

    // Throws when the key is not one, or when the file cannot be written.
    internal static void Save(string key)
    {
        key = key.Trim();
        if (!Valid(key)) throw new ArgumentException("That does not look like an ElevenLabs key.", nameof(key));
        lock (Gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path + ".tmp",
                ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Purpose, DataProtectionScope.CurrentUser));
            File.Move(path + ".tmp", path, true);
            known = key;
            read = true;
        }
        Changed?.Invoke();
    }

    // Throws when the file cannot be removed. The app stops using the key either way.
    internal static void Clear()
    {
        try
        {
            lock (Gate)
            {
                known = null;
                read = true;
                foreach (string file in new[] { path + ".tmp", path })
                    if (File.Exists(file)) File.Delete(file);
            }
        }
        finally
        {
            Changed?.Invoke();
        }
    }
}

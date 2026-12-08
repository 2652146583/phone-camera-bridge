using System.Security.Cryptography;

namespace PhoneCameraBridge;

internal static class PersistentSettings
{
    public static string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PhoneCameraBridge");

    public static string GetOrCreateToken()
    {
        Directory.CreateDirectory(DataFolder);
        var path = Path.Combine(DataFolder, "pairing-token.txt");
        if (File.Exists(path))
        {
            var existing = File.ReadAllText(path).Trim();
            if (IsValidToken(existing)) return existing;
        }

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        File.WriteAllText(path, token);
        return token;
    }

    public static string? ReadPreferredIp()
    {
        try
        {
            var path = Path.Combine(DataFolder, "preferred-ip.txt");
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static void SavePreferredIp(string ip)
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(Path.Combine(DataFolder, "preferred-ip.txt"), ip);
    }

    private static bool IsValidToken(string value) => value.Length is >= 24 and <= 128
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

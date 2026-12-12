using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PotatoLauncher.Core.Models;

namespace PotatoLauncher.Core.Services;

public sealed class OfflineAccountService
{
    private static readonly Regex ValidName = new("^[A-Za-z0-9_]{3,16}$", RegexOptions.Compiled);

    public bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && ValidName.IsMatch(name);

    public OfflineAccount Create(string name, DateTimeOffset? now = null)
    {
        if (!IsValidName(name))
            throw new ArgumentException("Ник должен содержать 3–16 символов: A–Z, a–z, 0–9 или _.", nameof(name));

        var timestamp = now ?? DateTimeOffset.UtcNow;
        return new OfflineAccount(Guid.NewGuid(), name, CreateJavaOfflineUuid(name), timestamp, timestamp);
    }

    public static string CreateJavaOfflineUuid(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var bytes = MD5.HashData(Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x30);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);

        var hex = Convert.ToHexString(bytes).ToLowerInvariant();
        return hex[..8] + "-" + hex[8..12] + "-" + hex[12..16] + "-" +
               hex[16..20] + "-" + hex[20..32];
    }
}

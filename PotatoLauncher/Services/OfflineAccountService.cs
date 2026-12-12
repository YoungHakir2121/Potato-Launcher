using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PotatoLauncher.Services
{
    public sealed class OfflineSession
    {
        public string Username { get; private set; }
        public string Uuid { get; private set; }
        public string AccessToken { get { return "0"; } }
        public string UserType { get { return "legacy"; } }

        internal OfflineSession(string username, string uuid)
        {
            Username = username;
            Uuid = uuid;
        }

        // Arguments expected by many Minecraft client versions for an offline profile.
        // These do not bypass authentication on online-mode servers.
        public string[] BuildGameArguments()
        {
            return new[] { "--username", Username, "--uuid", Uuid,
                "--accessToken", AccessToken, "--userType", UserType };
        }
    }

    public static class OfflineAccountService
    {
        public static bool IsValidUsername(string username)
        {
            return !string.IsNullOrWhiteSpace(username) &&
                Regex.IsMatch(username, "^[A-Za-z0-9_]{3,16}$");
        }

        // Matches Java UUID.nameUUIDFromBytes("OfflinePlayer:" + name), including
        // RFC-4122 version-3 and variant bits.
        public static OfflineSession Create(string username)
        {
            if (!IsValidUsername(username))
                throw new ArgumentException("Ник должен содержать 3–16 символов: A–Z, a–z, 0–9 или _.", "username");

            byte[] input = Encoding.UTF8.GetBytes("OfflinePlayer:" + username);
            byte[] hash;
            using (MD5 md5 = MD5.Create()) hash = md5.ComputeHash(input);

            hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
            hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
            string hex = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            string uuid = hex.Substring(0, 8) + "-" + hex.Substring(8, 4) + "-" +
                hex.Substring(12, 4) + "-" + hex.Substring(16, 4) + "-" + hex.Substring(20, 12);
            return new OfflineSession(username, uuid);
        }
    }
}

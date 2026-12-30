using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PlayniteDeckyExtension.Services
{
    /// <summary>
    /// What the Deck and this PC both compute while they get to know each other. It covers the server's certificate, so it
    /// comes out different if someone in between uses another one. The Deck has the same formulas.
    /// </summary>
    internal static class Handshake
    {
        /// <param name="fingerprint">SHA-256 of the server certificate, or empty over plain HTTP.</param>
        public static string GetCode(string requestId, string deckNonce, string pcNonce, string fingerprint)
        {
            var hash = Hash(Encoding.UTF8.GetBytes($"playnite-decky:pair:1\n{requestId}\n{deckNonce}\n{pcNonce}\n{fingerprint}"));
            var number = (uint)hash[0] << 24 | (uint)hash[1] << 16 | (uint)hash[2] << 8 | hash[3];
            return (number % 10000).ToString("D4");
        }

        /// <summary>Shows that this PC knows the token, without giving it away.</summary>
        public static string GetProof(string token, string nonce, string hostId, string fingerprint)
        {
            using (var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(token)))
                return ToHex(hmac.ComputeHash(Encoding.UTF8.GetBytes($"playnite-decky:identify:1\n{nonce}\n{hostId}\n{fingerprint}")));
        }

        public static string GetCommitment(string nonce) => GetFingerprint(Encoding.UTF8.GetBytes(nonce));

        public static string GetFingerprint(byte[] data) => ToHex(Hash(data));

        public static string CreateNonce()
        {
            var bytes = new byte[32];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return ToHex(bytes);
        }

        /// <summary>Takes as long for a near miss as for any other, so the time says nothing about the secret.</summary>
        public static bool IsEqual(string a, string b)
        {
            var left = Hash(Encoding.UTF8.GetBytes(a));
            var right = Hash(Encoding.UTF8.GetBytes(b));
            var difference = 0;
            for (var index = 0; index < left.Length; index++) difference |= left[index] ^ right[index];
            return difference == 0;
        }

        public static bool IsHex(string? text, int shortest, int longest) =>
            text != null && text.Length >= shortest && text.Length <= longest &&
            text.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'));

        private static byte[] Hash(byte[] data)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(data);
        }

        private static string ToHex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", string.Empty).ToLowerInvariant();
    }
}

using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PlayniteDeckyExtension.Services
{
    internal sealed class PairedDecks
    {
        private sealed class Deck
        {
            public string Id { get; set; } = string.Empty;
            public string Name { get; set; } = string.Empty;
            public string ProtectedToken { get; set; } = string.Empty;
        }

        private readonly object _sync = new object();
        private readonly string _path;
        private List<Deck> _decks;

        internal PairedDecks(string dataDirectory)
        {
            _path = Path.Combine(dataDirectory, "paired-decks.json");
            _decks = File.Exists(_path)
                ? JsonConvert.DeserializeObject<List<Deck>>(File.ReadAllText(_path)) ?? new List<Deck>()
                : new List<Deck>();
        }

        internal event Action? Changed;

        internal (string Id, string Name)[] List()
        {
            lock (_sync) return _decks.Select(deck => (deck.Id, deck.Name)).ToArray();
        }

        internal (string Id, string Token) Register(string name)
        {
            var token = Handshake.CreateNonce();
            var deck = new Deck
            {
                Id = Guid.NewGuid().ToString("D"),
                Name = name,
                ProtectedToken = Convert.ToBase64String(ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser))
            };
            lock (_sync) Save(new List<Deck>(_decks) { deck });
            Changed?.Invoke();
            return (deck.Id, token);
        }

        internal bool Revoke(string id)
        {
            lock (_sync)
            {
                var remaining = _decks.Where(deck => deck.Id != id).ToList();
                if (remaining.Count == _decks.Count) return false;
                Save(remaining);
            }
            Changed?.Invoke();
            return true;
        }

        internal bool IsAuthorized(string? id, string token)
        {
            lock (_sync)
                return GetToken(id) is string knownToken && Handshake.IsEqual(token, knownToken);
        }

        internal string? GetProof(string? id, string nonce, string hostId, string fingerprint)
        {
            lock (_sync)
                return GetToken(id) is string token ? Handshake.GetProof(token, id!, nonce, hostId, fingerprint) : null;
        }

        private string? GetToken(string? id)
        {
            if (!Guid.TryParseExact(id, "D", out var deckId)) return null;
            var deck = _decks.Find(candidate => candidate.Id == deckId.ToString("D"));
            if (deck == null) return null;
            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(deck.ProtectedToken), null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) when (ex is CryptographicException || ex is FormatException)
            {
                return null;
            }
        }

        // Only publish the new list after it has been written. The settings editor has its own save and cancel lifecycle.
        private void Save(List<Deck> decks)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            var temporary = _path + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonConvert.SerializeObject(decks));
                if (File.Exists(_path)) File.Replace(temporary, _path, null);
                else File.Move(temporary, _path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            _decks = decks;
        }
    }
}

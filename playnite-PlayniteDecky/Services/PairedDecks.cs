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
        private bool _unreadable;
        internal string? Problem { get; private set; }

        internal PairedDecks(string dataDirectory)
        {
            _path = Path.Combine(dataDirectory, "paired-decks.json");
            _decks = Load();
        }

        private List<Deck> Load()
        {
            try
            {
                var stored = JsonInput.Deserialize<List<Deck?>>(File.ReadAllText(_path))
                    ?? throw new JsonSerializationException("Expected a list of paired Decks.");
                var valid = new List<Deck>();
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var deck in stored)
                {
                    if (deck == null || !Guid.TryParseExact(deck.Id, "D", out var id) || id == Guid.Empty ||
                        string.IsNullOrWhiteSpace(deck.Name) || string.IsNullOrEmpty(deck.ProtectedToken) || !ids.Add(deck.Id)) continue;
                    deck.Id = id.ToString("D");
                    valid.Add(deck);
                }
                if (valid.Count != stored.Count) Problem = "Some invalid or duplicate paired Deck entries were ignored.";
                return valid;
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException) { }
            catch (JsonException)
            {
                try
                {
                    File.Move(_path, $"{_path}.corrupt-{Guid.NewGuid():N}");
                    Problem = "The damaged paired Deck list was backed up. Pair your Decks again.";
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    MarkUnreadable();
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                MarkUnreadable();
            }
            return new List<Deck>();
        }

        private void MarkUnreadable()
        {
            _unreadable = true;
            Problem = "The paired Deck list could not be read. Restore access to paired-decks.json and restart Playnite before pairing again.";
        }

        internal event Action? Changed;

        internal (string Id, string Name)[] List()
        {
            lock (_sync) return _decks.Select(deck => (deck.Id, deck.Name)).ToArray();
        }

        internal (string Id, string Token) Register(Guid id, string name)
        {
            var token = Handshake.CreateNonce();
            var deck = new Deck
            {
                Id = id.ToString("D"),
                Name = name,
                ProtectedToken = Convert.ToBase64String(ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser))
            };
            lock (_sync)
            {
                var updated = _decks.Where(existing => existing.Id != deck.Id).ToList();
                updated.Add(deck);
                Save(updated);
            }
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
            if (_unreadable) throw new IOException(Problem);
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

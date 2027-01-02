using System;
using System.Threading;

namespace PlayniteDeckyExtension.Services
{
    public enum PairingState { Pending, Approved, Denied, Expired }

    public class PairingSession
    {
        public string RequestId { get; set; } = string.Empty;
        /// <summary>What the Deck promised to send. It cannot pick a nonce anymore that suits this PC's.</summary>
        public string Commitment { get; set; } = string.Empty;
        public string Nonce { get; set; } = string.Empty;
        /// <summary>Empty until the Deck has confirmed.</summary>
        public string Code { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public Guid DeckId { get; internal set; }
        public DateTime ExpiresAt { get; set; }
        public PairingState State { get; set; } = PairingState.Pending;

        // Raised once the session no longer needs an answer, so the PC prompt can close.
        public event Action? Closed;
        private int _isClosed;
        internal bool IsClosed => Volatile.Read(ref _isClosed) == 1;
        internal void Close()
        {
            // A full fence: the prompt subscribes first and looks at this second.
            if (Interlocked.Exchange(ref _isClosed, 1) == 0) Closed?.Invoke();
        }
    }

    /// <summary>
    /// One pairing attempt at a time: the Deck asks, both sides compute a number from what they have exchanged, and the person
    /// at the PC approves if the numbers match.
    /// </summary>
    public class PairingManager
    {
        public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
        internal static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(30);
        // The Deck does this by itself. One that has gone away should not keep others waiting.
        private static readonly TimeSpan ConfirmTime = TimeSpan.FromSeconds(20);
        private readonly object _sync = new object();
        private readonly Func<DateTime> _utcNow;
        private PairingSession? _session;
        private DateTime _canStartAt;

        public PairingManager() : this(() => DateTime.UtcNow) { }

        internal PairingManager(Func<DateTime> utcNow) => _utcNow = utcNow;

        public PairingSession? TryStart(string deviceName, string commitment)
        {
            lock (_sync)
            {
                var now = _utcNow();
                Expire(now);
                if (now < _canStartAt || (_session != null && _session.State != PairingState.Denied)) return null;

                _session = new PairingSession
                {
                    RequestId = Handshake.CreateNonce().Substring(0, 32),
                    Commitment = commitment,
                    Nonce = Handshake.CreateNonce(),
                    DeviceName = deviceName,
                    ExpiresAt = now + ConfirmTime
                };
                return _session;
            }
        }

        /// <summary>
        /// Gives the session its number. Null if there is nothing to confirm (anymore). A wrong nonce ends the attempt, so that
        /// nobody can try several.
        /// </summary>
        public PairingSession? Confirm(string requestId, string deckNonce, string fingerprint, Guid deckId)
        {
            lock (_sync)
            {
                var now = _utcNow();
                Expire(now);
                if (_session == null || _session.RequestId != requestId || _session.State != PairingState.Pending ||
                    _session.Code.Length > 0) return null;
                if (!Handshake.IsEqual(Handshake.GetCommitment(deckNonce), _session.Commitment))
                {
                    End(now);
                    return null;
                }
                _session.Code = Handshake.GetCode(requestId, deckNonce, _session.Nonce, fingerprint);
                _session.DeckId = deckId;
                _session.ExpiresAt = now + Lifetime;
                return _session;
            }
        }

        public bool IsWaiting(PairingSession session)
        {
            lock (_sync)
            {
                Expire(_utcNow());
                return session == _session && session.State == PairingState.Pending;
            }
        }

        public void Answer(PairingSession session, bool approved)
        {
            lock (_sync)
            {
                var now = _utcNow();
                Expire(now);
                if (session != _session || session.State != PairingState.Pending) return;
                session.State = approved ? PairingState.Approved : PairingState.Denied;
                if (!approved) _canStartAt = now + Cooldown;
            }
        }

        /// <summary>Returns the state. A finished session is forgotten, so approval is collected only once.</summary>
        public PairingState Collect(string requestId, out PairingSession? approved)
        {
            lock (_sync)
            {
                approved = null;
                Expire(_utcNow());
                if (_session == null || _session.RequestId != requestId) return PairingState.Expired;

                var state = _session.State;
                if (state == PairingState.Approved) approved = _session;
                if (state != PairingState.Pending) _session = null;
                return state;
            }
        }

        public void Cancel(string requestId)
        {
            lock (_sync)
            {
                var now = _utcNow();
                Expire(now);
                if (_session?.RequestId == requestId) End(now);
            }
        }

        private void Expire(DateTime now)
        {
            if (_session != null && now >= _session.ExpiresAt) End(_session.ExpiresAt);
        }

        private void End(DateTime endedAt)
        {
            var ended = _session!;
            _session = null;
            if (ended.State != PairingState.Denied) _canStartAt = endedAt + Cooldown;
            ended.Close();
        }
    }
}

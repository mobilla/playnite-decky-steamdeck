using System;
using System.Security.Cryptography;

namespace PlayniteDeckyExtension.Services
{
    public enum PairingState { Pending, Approved, Denied, Expired }

    public class PairingSession
    {
        public string RequestId { get; set; } = string.Empty;
        public string Code { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public DateTime ExpiresAt { get; set; }
        public PairingState State { get; set; } = PairingState.Pending;

        // Raised once the session no longer needs an answer, so the PC prompt can close.
        public event Action? Closed;
        internal void Close() => Closed?.Invoke();
    }

    /// <summary>One pairing attempt at a time: the Deck asks, the person at the PC approves.</summary>
    public class PairingManager
    {
        public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
        private readonly object _sync = new object();
        private PairingSession? _session;

        public PairingSession? TryStart(string deviceName)
        {
            lock (_sync)
            {
                Expire();
                if (_session != null && _session.State == PairingState.Pending) return null;

                _session = new PairingSession
                {
                    RequestId = BitConverter.ToString(RandomBytes(16)).Replace("-", string.Empty),
                    Code = (BitConverter.ToUInt32(RandomBytes(4), 0) % 10000).ToString("D4"),
                    DeviceName = deviceName,
                    ExpiresAt = DateTime.UtcNow + Lifetime
                };
                return _session;
            }
        }

        public void Answer(PairingSession session, bool approved)
        {
            lock (_sync)
            {
                Expire();
                if (session != _session || session.State != PairingState.Pending) return;
                session.State = approved ? PairingState.Approved : PairingState.Denied;
            }
        }

        /// <summary>Returns the state. A finished session is forgotten, so approval is collected only once.</summary>
        public PairingState Collect(string requestId)
        {
            lock (_sync)
            {
                Expire();
                if (_session == null || _session.RequestId != requestId) return PairingState.Expired;

                var state = _session.State;
                if (state != PairingState.Pending) _session = null;
                return state;
            }
        }

        public void Cancel(string requestId)
        {
            PairingSession? cancelled = null;
            lock (_sync)
            {
                if (_session?.RequestId == requestId)
                {
                    cancelled = _session;
                    _session = null;
                }
            }
            cancelled?.Close();
        }

        private void Expire()
        {
            if (_session != null && DateTime.UtcNow >= _session.ExpiresAt) _session = null;
        }

        private static byte[] RandomBytes(int count)
        {
            var bytes = new byte[count];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return bytes;
        }
    }
}

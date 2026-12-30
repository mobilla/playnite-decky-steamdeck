using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace PlayniteDeckyExtension.Services
{
    /// <summary>
    /// Keeps the PC from sleeping for a while after each request. Windows goes back to sleep two minutes after it was woken
    /// over the network, because nobody touches the PC itself.
    /// </summary>
    internal class KeepAwake : IDisposable
    {
        private static readonly TimeSpan Duration = TimeSpan.FromMinutes(10);
        private const int SystemRequired = 1;
        private readonly object _sync = new object();
        private readonly Timer _timer;
        private IntPtr _request = new IntPtr(-1);
        private bool _isSet;

        public KeepAwake() => _timer = new Timer(_ => Clear());

        public void Touch()
        {
            lock (_sync)
            {
                if (_request == new IntPtr(-1))
                {
                    // The reason shows up in "powercfg /requests".
                    var reason = new Reason { Flags = 1, Text = "A Steam Deck is using Playnite Decky" };
                    _request = PowerCreateRequest(ref reason);
                    if (_request == new IntPtr(-1)) return;
                }
                // Anew each time: Windows drops the request without a word when the user puts the PC to sleep.
                Clear();
                _isSet = PowerSetRequest(_request, SystemRequired);
                _timer.Change(Duration, Timeout.InfiniteTimeSpan);
            }
        }

        private void Clear()
        {
            lock (_sync)
            {
                if (_isSet) PowerClearRequest(_request, SystemRequired);
                _isSet = false;
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                Clear();
                _timer.Change(Timeout.Infinite, Timeout.Infinite);
                if (_request != new IntPtr(-1)) CloseHandle(_request);
                _request = new IntPtr(-1);
            }
        }

        /// <summary>REASON_CONTEXT with its simple string. The other member of the union is larger, hence the padding.</summary>
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Reason
        {
            public uint Version, Flags;
            [MarshalAs(UnmanagedType.LPWStr)] public string Text;
            private readonly IntPtr _padding1, _padding2, _padding3;
        }

        [DllImport("kernel32.dll")] private static extern IntPtr PowerCreateRequest(ref Reason reason);
        [DllImport("kernel32.dll")] private static extern bool PowerSetRequest(IntPtr request, int type);
        [DllImport("kernel32.dll")] private static extern bool PowerClearRequest(IntPtr request, int type);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    }
}

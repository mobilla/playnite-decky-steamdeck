using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace PlayniteDeckyExtension.Services
{
    /// <summary>
    /// Brings a game to the front. Nobody clicked anything on the PC, so Windows opens the game behind other windows, where
    /// the stream does not show it and it may ignore the controller.
    /// </summary>
    internal class GameFocus
    {
        private const int Attempts = 5;
        private static readonly ILogger Logger = LogManager.GetLogger();
        private static readonly TimeSpan AttemptInterval = TimeSpan.FromMilliseconds(200);

        /// <summary>Each window gets one turn, so that the user can still switch to something else.</summary>
        public HashSet<IntPtr> Seen { get; } = new HashSet<IntPtr>();

        public async Task BringToFront(IntPtr window, CancellationToken cancellation)
        {
            if (window == IntPtr.Zero || !Seen.Add(window)) return;
            if (GetForegroundWindow() == window) return;
            for (var attempt = 0; attempt < Attempts; attempt++)
            {
                cancellation.ThrowIfCancellationRequested();
                const int restore = 9;
                // Does not wait for the game, which may be busy loading.
                if (IsIconic(window)) ShowWindowAsync(window, restore);
                // Windows only lets the program with the latest input do this. An empty mouse event counts as input.
                SendInput(1, new Input[1], Marshal.SizeOf(typeof(Input)));
                SetForegroundWindow(window);
                await Task.Delay(AttemptInterval, cancellation);
                if (GetForegroundWindow() == window)
                {
                    Logger.Info("Brought the game to the front");
                    Diagnostics.Note("Brought a window to the front");
                    return;
                }
            }
            Logger.Warn("Could not bring the game to the front");
            Diagnostics.Note("Could not bring a window to the front");
        }

        /// <summary>INPUT with its mouse member, which is the largest one. All zeros is a mouse event that does nothing.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            public IntPtr Type; // Four bytes, padded to the alignment of the union.
            public int X, Y, Data;
            public uint Flags, Time;
            public IntPtr ExtraInfo;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    }
}

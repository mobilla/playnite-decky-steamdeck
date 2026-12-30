using System;
using System.Collections.Generic;
using System.Linq;

namespace PlayniteDeckyExtension.Services
{
    /// <summary>Notices a display that was not there before, such as the one that Apollo adds for a stream.</summary>
    internal class NewDisplay
    {
        // Apollo sets the mode after it has added the display, and Windows then rearranges the others.
        private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(3);
        private readonly HashSet<string> _old;
        private string _layout = string.Empty;
        private DateTime _since;

        public bool IsThere { get; private set; }

        public NewDisplay(List<DisplayMonitor> monitors) : this(GetIds(monitors)) { }

        internal NewDisplay(string[] ids) => _old = new HashSet<string>(ids);

        /// <summary>Returns true once there is a new one and nothing has changed for a while.</summary>
        public bool Update(List<DisplayMonitor> monitors, DateTime now) =>
            Update(GetIds(monitors), string.Join(" ", monitors.Select(m => $"{m.DeviceName} {m.SunshineId} {m.Width}x{m.Height} {m.IsPrimary}")), now);

        internal bool Update(string[] ids, string layout, DateTime now)
        {
            // Windows can list none for a moment while it rearranges them.
            if (ids.Length == 0) return false;
            // The display of the last stream can still be on its way out, and the next one can have the same ID.
            _old.IntersectWith(ids);
            IsThere = ids.Any(id => !_old.Contains(id));
            if (layout != _layout)
            {
                _layout = layout;
                _since = now;
            }
            return IsThere && now - _since >= SettleTime;
        }

        private static string[] GetIds(List<DisplayMonitor> monitors) => monitors.Select(m => m.SunshineId ?? m.DeviceName).ToArray();
    }
}

using Microsoft.Win32.SafeHandles;
using PlayniteDeckyExtension.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PlayniteDeckyExtension.Services
{
    /// <summary>An active monitor, with the ID that Sunshine (libdisplaydevice) uses for it.</summary>
    internal class DisplayMonitor
    {
        /// <summary>For example \\.\DISPLAY1. Windows can renumber these.</summary>
        public string DeviceName { get; private set; } = string.Empty;
        public string FriendlyName { get; private set; } = string.Empty;
        /// <summary>Null if Windows did not give enough information.</summary>
        public string? SunshineId { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        public bool IsPrimary { get; private set; }

        public MonitorDto ToDto() => new MonitorDto
        {
            Name = FriendlyName,
            DisplayName = DeviceName,
            Width = Width,
            Height = Height,
            IsPrimary = IsPrimary
        };

        public static DisplayMonitor? Find(string deviceName) =>
            GetActive().FirstOrDefault(monitor => monitor.DeviceName.Equals(deviceName, StringComparison.OrdinalIgnoreCase));

        public static List<DisplayMonitor> GetActive()
        {
            var monitors = new List<DisplayMonitor>();
            foreach (var path in QueryActivePaths())
            {
                var source = new SourceDeviceName { Header = CreateHeader<SourceDeviceName>(1, path.SourceAdapter, path.SourceId) };
                var target = new TargetDeviceName { Header = CreateHeader<TargetDeviceName>(2, path.TargetAdapter, path.TargetId) };
                // With mirrored monitors one source has several targets. Sunshine captures the source, so any target will do.
                if (DisplayConfigGetDeviceInfo(ref source) != 0 || monitors.Any(m => m.DeviceName == source.GdiDeviceName)) continue;
                var hasTarget = DisplayConfigGetDeviceInfo(ref target) == 0;

                // The mode has physical pixels. Monitor rectangles can be scaled by DPI virtualization.
                var mode = new DevMode { Size = (ushort)Marshal.SizeOf(typeof(DevMode)) };
                EnumDisplaySettings(source.GdiDeviceName, -1, ref mode);
                monitors.Add(new DisplayMonitor
                {
                    DeviceName = source.GdiDeviceName,
                    FriendlyName = hasTarget && !string.IsNullOrEmpty(target.FriendlyName)
                        ? target.FriendlyName
                        : source.GdiDeviceName.Replace(@"\\.\DISPLAY", "Display "),
                    SunshineId = hasTarget ? GetSunshineId(target.DevicePath) : null,
                    Width = (int)mode.PelsWidth,
                    Height = (int)mode.PelsHeight,
                    IsPrimary = mode.PositionX == 0 && mode.PositionY == 0
                });
            }
            return monitors;
        }

        // Same steps as WinApiLayer::getDeviceId in libdisplaydevice. Every byte counts.
        private static string? GetSunshineId(string devicePath)
        {
            if (string.IsNullOrEmpty(devicePath)) return null;
            var data = TryGetInstance(devicePath, out var instanceId, out var edid) ? GetStableData(instanceId, edid) : null;
            return CreateNameUuid(data ?? Encoding.Unicode.GetBytes(devicePath));
        }

        /// <summary>EDID plus the instance ID without its third part, which changes with driver installs.</summary>
        internal static byte[]? GetStableData(string instanceId, byte[] edid)
        {
            var first = instanceId.IndexOf('&');
            var unstable = first < 0 ? -1 : instanceId.IndexOf('&', first + 1);
            var semiStable = unstable < 0 ? -1 : instanceId.IndexOf('&', unstable + 1);
            if (semiStable < 0) return null;
            // libdisplaydevice includes the terminating null character.
            var stable = instanceId.Substring(0, unstable) + instanceId.Substring(semiStable) + "\0";
            return edid.Concat(Encoding.Unicode.GetBytes(stable)).ToArray();
        }

        /// <summary>RFC 4122 version 5 UUID in the null namespace.</summary>
        internal static string CreateNameUuid(byte[] name)
        {
            byte[] hash;
            using (var sha1 = SHA1.Create()) hash = sha1.ComputeHash(new byte[16].Concat(name).ToArray());
            hash[6] = (byte)((hash[6] & 0x0f) | 0x50);
            hash[8] = (byte)((hash[8] & 0x3f) | 0x80);
            var hex = BitConverter.ToString(hash, 0, 16).Replace("-", string.Empty).ToLowerInvariant();
            return $"{{{hex.Substring(0, 8)}-{hex.Substring(8, 4)}-{hex.Substring(12, 4)}-{hex.Substring(16, 4)}-{hex.Substring(20)}}}";
        }

        private static PathInfo[] QueryActivePaths()
        {
            const uint activePathsVirtualModeAware = 0x02 | 0x10;
            const int insufficientBuffer = 122;
            int result;
            do
            {
                if (GetDisplayConfigBufferSizes(activePathsVirtualModeAware, out var pathCount, out var modeCount) != 0) break;
                var paths = new PathInfo[pathCount];
                var modes = new byte[modeCount * 64];
                result = QueryDisplayConfig(activePathsVirtualModeAware, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
                if (result == 0) return paths.Take((int)pathCount).ToArray();
            }
            while (result == insufficientBuffer);
            return Array.Empty<PathInfo>();
        }

        private static bool TryGetInstance(string devicePath, out string instanceId, out byte[] edid)
        {
            instanceId = string.Empty;
            edid = Array.Empty<byte>();
            var monitorInterface = new Guid("e6f07b5f-ee97-4a90-b076-33f57bf4eaa7");
            var devices = SetupDiGetClassDevs(ref monitorInterface, IntPtr.Zero, IntPtr.Zero, 0x10);
            if (devices == new IntPtr(-1)) return false;
            try
            {
                var item = new DeviceInterfaceData { Size = Marshal.SizeOf(typeof(DeviceInterfaceData)) };
                for (var index = 0; SetupDiEnumDeviceInterfaces(devices, IntPtr.Zero, ref monitorInterface, index, ref item); index++)
                {
                    var device = new DeviceInfoData { Size = Marshal.SizeOf(typeof(DeviceInfoData)) };
                    if (!string.Equals(GetInterfacePath(devices, ref item, ref device), devicePath, StringComparison.OrdinalIgnoreCase)) continue;

                    var id = new StringBuilder(512);
                    if (!SetupDiGetDeviceInstanceId(devices, ref device, id, id.Capacity, out _)) return false;
                    instanceId = id.ToString();
                    return TryReadEdid(devices, ref device, out edid);
                }
                return false;
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(devices);
            }
        }

        private static string? GetInterfacePath(IntPtr devices, ref DeviceInterfaceData item, ref DeviceInfoData device)
        {
            SetupDiGetDeviceInterfaceDetail(devices, ref item, IntPtr.Zero, 0, out var size, IntPtr.Zero);
            if (size <= 0) return null;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                // The size of the native struct, whose packing depends on the process.
                Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
                return SetupDiGetDeviceInterfaceDetail(devices, ref item, buffer, size, out _, ref device)
                    ? Marshal.PtrToStringUni(buffer + 4)
                    : null;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static bool TryReadEdid(IntPtr devices, ref DeviceInfoData device, out byte[] edid)
        {
            edid = Array.Empty<byte>();
            const int hardwareKey = 1, keyRead = 0x20019;
            using (var handle = SetupDiOpenDevRegKey(devices, ref device, 1, 0, hardwareKey, keyRead))
            {
                if (handle.IsInvalid) return false;
                using (var key = Microsoft.Win32.RegistryKey.FromHandle(handle))
                    edid = key.GetValue("EDID") as byte[] ?? edid;
            }
            return edid.Length > 0;
        }

        private static DeviceInfoHeader CreateHeader<T>(int type, long adapter, uint id) => new DeviceInfoHeader
        {
            Type = type,
            Size = Marshal.SizeOf(typeof(T)),
            Adapter = adapter,
            Id = id
        };

        // LUIDs are kept as one number, which needs the packing of 4 that the native structs have.
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PathInfo
        {
            public long SourceAdapter;
            public uint SourceId, SourceMode, SourceStatus;
            public long TargetAdapter;
            public uint TargetId, TargetMode, OutputTechnology, Rotation, Scaling, RefreshNumerator, RefreshDenominator;
            public uint ScanLineOrdering, TargetAvailable, TargetStatus, Flags;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct DeviceInfoHeader
        {
            public int Type, Size;
            public long Adapter;
            public uint Id;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
        private struct SourceDeviceName
        {
            public DeviceInfoHeader Header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string GdiDeviceName;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
        private struct TargetDeviceName
        {
            public DeviceInfoHeader Header;
            public uint Flags, OutputTechnology;
            public ushort EdidManufacturer, EdidProduct;
            public uint ConnectorInstance;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string FriendlyName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceInterfaceData
        {
            public int Size;
            public Guid InterfaceClass;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceInfoData
        {
            public int Size;
            public Guid Class;
            public int Instance;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct DevMode
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public ushort SpecVersion, DriverVersion, Size, DriverExtra;
            public uint Fields;
            public int PositionX, PositionY;
            public uint DisplayOrientation, DisplayFixedOutput;
            public short Color, Duplex, YResolution, TTOption, Collate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
            public ushort LogPixels;
            public uint BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
            public uint IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
        }

        [DllImport("user32.dll")]
        private static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

        [DllImport("user32.dll")]
        private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] PathInfo[] paths, ref uint modeCount, [Out] byte[] modes, IntPtr topology);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref SourceDeviceName info);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref TargetDeviceName info);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")]
        internal static extern bool EnumDisplaySettings(string deviceName, int modeIndex, ref DevMode mode);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetClassDevsW")]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid interfaceClass, IntPtr enumerator, IntPtr parent, int flags);

        [DllImport("setupapi.dll")]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr devices, IntPtr device, ref Guid interfaceClass, int index, ref DeviceInterfaceData data);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devices, ref DeviceInterfaceData data, IntPtr detail, int size, out int requiredSize, IntPtr device);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devices, ref DeviceInterfaceData data, IntPtr detail, int size, out int requiredSize, ref DeviceInfoData device);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDeviceInstanceIdW")]
        private static extern bool SetupDiGetDeviceInstanceId(IntPtr devices, ref DeviceInfoData device, StringBuilder id, int size, out int requiredSize);

        [DllImport("setupapi.dll")]
        private static extern SafeRegistryHandle SetupDiOpenDevRegKey(IntPtr devices, ref DeviceInfoData device, int scope, int profile, int keyType, int access);

        [DllImport("setupapi.dll")]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devices);
    }
}

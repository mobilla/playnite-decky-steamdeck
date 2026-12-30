using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PlayniteDeckyExtension.Services
{
    public class WakeTarget
    {
        public string Mac { get; set; } = string.Empty;
        public string Broadcast { get; set; } = string.Empty;
    }

    public static class HostInfo
    {
        public static string Name => Environment.MachineName;

        /// <summary>IPv4 addresses of adapters that have a gateway, which leaves out virtual switches.</summary>
        public static string[] Addresses() => Adapters().SelectMany(Ipv4).Select(address => address.Address.ToString()).Distinct().ToArray();

        /// <summary>Where the Deck sends a Wake on LAN packet once this PC sleeps.</summary>
        public static WakeTarget[] WakeTargets() => Adapters()
            .Where(adapter => adapter.GetPhysicalAddress().GetAddressBytes().Length == 6)
            .SelectMany(adapter => Ipv4(adapter).Select(address => new WakeTarget
            {
                Mac = BitConverter.ToString(adapter.GetPhysicalAddress().GetAddressBytes()).Replace('-', ':'),
                Broadcast = GetBroadcast(address)
            }))
            .Take(8)
            .ToArray();

        private static IEnumerable<NetworkInterface> Adapters() => NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up &&
                adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                adapter.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork));

        private static IEnumerable<UnicastIPAddressInformation> Ipv4(NetworkInterface adapter) => adapter.GetIPProperties().UnicastAddresses
            .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork && address.IPv4Mask != null);

        private static string GetBroadcast(UnicastIPAddressInformation address)
        {
            var mask = address.IPv4Mask.GetAddressBytes();
            return new IPAddress(address.Address.GetAddressBytes().Select((part, index) => (byte)(part | ~mask[index])).ToArray()).ToString();
        }
    }
}

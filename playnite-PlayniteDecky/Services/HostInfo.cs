using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PlayniteDeckyExtension.Services
{
    public static class HostInfo
    {
        public static string Name => Environment.MachineName;

        /// <summary>IPv4 addresses of adapters that have a gateway, which leaves out virtual switches.</summary>
        public static string[] Addresses() => NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up &&
                adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(adapter => adapter.GetIPProperties())
            .Where(properties => properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
            .SelectMany(properties => properties.UnicastAddresses)
            .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(address => address.Address.ToString())
            .Distinct()
            .ToArray();
    }
}

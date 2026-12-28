using System;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace PlayniteDeckyExtension.Services
{
    /// <summary>
    /// Answers the Deck's UDP broadcast so it can find this PC. Only senders on one of this PC's own
    /// subnets get a reply, and the reply holds nothing secret.
    /// </summary>
    public class DiscoveryResponder : IDisposable
    {
        // Fixed, so a PC with a custom API port is still found.
        public const int Port = 19821;
        private const string Probe = "playnite-decky:discover:1";
        private readonly PluginSettings _settings;
        private UdpClient? _client;

        public DiscoveryResponder(PluginSettings settings) => _settings = settings;

        public void Start()
        {
            if (_client != null) return;
            var client = new UdpClient(new IPEndPoint(IPAddress.Any, Port));
            _client = client;
            _ = Task.Run(() => Listen(client));
        }

        private async Task Listen(UdpClient client)
        {
            while (true)
            {
                try
                {
                    var received = await client.ReceiveAsync();
                    if (Encoding.UTF8.GetString(received.Buffer) != Probe || !IsOnLocalSubnet(received.RemoteEndPoint.Address))
                        continue;

                    var reply = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new
                    {
                        service = "playnite-decky",
                        name = HostInfo.Name,
                        port = _settings.ApiPort,
                        useSsl = _settings.UseSsl
                    }));
                    await client.SendAsync(reply, reply.Length, received.RemoteEndPoint);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException)
                {
                    // Windows reports a sender that has already gone away as a receive error.
                    if (_client != client) return;
                }
            }
        }

        private static bool IsOnLocalSubnet(IPAddress sender)
        {
            var bytes = sender.GetAddressBytes();
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
                .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
                .Where(local => local.Address.AddressFamily == AddressFamily.InterNetwork && local.IPv4Mask != null)
                .Any(local =>
                {
                    var address = local.Address.GetAddressBytes();
                    var mask = local.IPv4Mask.GetAddressBytes();
                    return mask.Any(part => part != 0) &&
                        Enumerable.Range(0, 4).All(i => (address[i] & mask[i]) == (bytes[i] & mask[i]));
                });
        }

        public void Dispose()
        {
            var client = _client;
            _client = null;
            client?.Close();
        }
    }
}

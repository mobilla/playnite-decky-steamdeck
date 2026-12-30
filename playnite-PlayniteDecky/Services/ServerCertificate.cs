using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PlayniteDeckyExtension.Services
{
    /// <summary>
    /// Reads which certificate Windows (HTTP.sys) uses for a port. Setting one takes administrator rights, reading does not.
    /// </summary>
    internal static class ServerCertificate
    {
        private const int NotFound = 2, InsufficientBuffer = 122, NoMoreItems = 259;

        /// <summary>
        /// SHA-256 of the certificate in lowercase hex, or empty if the port has none. It need not be the one from the setup script.
        /// </summary>
        /// <exception cref="InvalidOperationException">There is one, but nobody could connect with it.</exception>
        public static string GetFingerprint(int port)
        {
            if (!TryGetBinding(port, out var thumbprint, out var storeName)) return string.Empty;
            try
            {
                using (var store = new X509Store(storeName, StoreLocation.LocalMachine))
                {
                    store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                    var found = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
                    if (found.Count > 0) return Handshake.GetFingerprint(found[0].RawData);
                }
            }
            catch (CryptographicException)
            {
                // No such store.
            }
            throw new InvalidOperationException($"The certificate that Windows uses for port {port} is missing. Select Set up Windows in the extension's settings.");
        }

        /// <summary>
        /// The binding for all IPv4 addresses, which is how the Deck connects. Without one, a binding that was made by hand for
        /// a single address counts, or one for IPv6.
        /// </summary>
        private static bool TryGetBinding(int port, out string thumbprint, out string storeName)
        {
            const int useConfig = 2;
            thumbprint = storeName = string.Empty;
            Check(HttpInitialize(new ApiVersion { Major = 1 }, useConfig, IntPtr.Zero));
            try
            {
                var best = 0;
                for (uint index = 0; TryReadBinding(index, out var address, out var hash, out var store); index++)
                {
                    // A sockaddr_in or sockaddr_in6. The port is big-endian.
                    if ((address[2] << 8 | address[3]) != port) continue;
                    var found = string.Concat(hash.Select(part => part.ToString("X2")));
                    // Which one the Deck gets would depend on the address, and the number on both sides would differ.
                    if (best > 0 && found != thumbprint)
                        throw new InvalidOperationException($"Windows has different certificates for port {port}, depending on the address. Choose another port.");
                    var isIpv4 = address[0] == 2;
                    var rank = !isIpv4 ? 1 : address.Skip(4).Take(4).Any(part => part != 0) ? 2 : 3;
                    if (rank <= best) continue;
                    best = rank;
                    thumbprint = found;
                    storeName = string.IsNullOrEmpty(store) ? "MY" : store!;
                }
                return best > 0;
            }
            finally
            {
                HttpTerminate(useConfig, IntPtr.Zero);
            }
        }

        /// <summary>One of all bindings of this PC, by its place in the list. False after the last.</summary>
        private static bool TryReadBinding(uint index, out byte[] address, out byte[] hash, out string? store)
        {
            const int sslCertificate = 1, next = 1;
            address = new byte[8];
            hash = new byte[0];
            store = null;
            var query = new Query { Type = next, Token = index };
            var result = IntPtr.Zero;
            try
            {
                var error = HttpQueryServiceConfiguration(
                    IntPtr.Zero, sslCertificate, ref query, Marshal.SizeOf(typeof(Query)), IntPtr.Zero, 0, out var size, IntPtr.Zero);
                if (error == NoMoreItems || error == NotFound) return false;
                if (error != InsufficientBuffer) Check(error);

                result = Marshal.AllocHGlobal(size);
                error = HttpQueryServiceConfiguration(
                    IntPtr.Zero, sslCertificate, ref query, Marshal.SizeOf(typeof(Query)), result, size, out size, IntPtr.Zero);
                if (error == NoMoreItems || error == NotFound) return false;
                Check(error);

                var binding = (Binding)Marshal.PtrToStructure(result, typeof(Binding));
                Marshal.Copy(binding.Address, address, 0, address.Length);
                hash = new byte[binding.HashLength];
                Marshal.Copy(binding.Hash, hash, 0, hash.Length);
                store = Marshal.PtrToStringUni(binding.StoreName);
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(result);
            }
        }

        private static void Check(int error)
        {
            if (error != 0) throw new Win32Exception(error);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ApiVersion
        {
            public ushort Major, Minor;
        }

        /// <summary>HTTP_SERVICE_CONFIG_SSL_QUERY. Type 1 asks for the entry that the token counts to.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct Query
        {
            public int Type;
            public IntPtr Address;
            public uint Token;
        }

        /// <summary>The start of HTTP_SERVICE_CONFIG_SSL_SET.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct Binding
        {
            public IntPtr Address;
            public int HashLength;
            public IntPtr Hash;
            public Guid AppId;
            public IntPtr StoreName;
        }

        [DllImport("httpapi.dll")]
        private static extern int HttpInitialize(ApiVersion version, int flags, IntPtr reserved);

        [DllImport("httpapi.dll")]
        private static extern int HttpTerminate(int flags, IntPtr reserved);

        [DllImport("httpapi.dll")]
        private static extern int HttpQueryServiceConfiguration(
            IntPtr service, int type, ref Query query, int querySize, IntPtr result, int resultSize, out int neededSize, IntPtr overlapped);
    }
}

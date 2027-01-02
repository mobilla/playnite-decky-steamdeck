using System;
using System.IO;
using System.Threading.Tasks;

namespace PlayniteDeckyExtension.Services
{
    internal sealed class RequestBodyTooLargeException : Exception
    {
        internal RequestBodyTooLargeException(int limit) : base($"The request body cannot exceed {limit} bytes.") { }
    }

    internal static class RequestBody
    {
        internal const int PublicLimit = 1024;
        internal const int AuthenticatedLimit = 64 * 1024;

        internal static async Task<byte[]> Read(Stream stream, long contentLength, int limit)
        {
            if (contentLength > limit) throw new RequestBodyTooLargeException(limit);
            using var body = new MemoryStream();
            var buffer = new byte[Math.Min(limit + 1, 4096)];
            while (true)
            {
                var read = await stream.ReadAsync(buffer, 0, Math.Min(buffer.Length, limit - (int)body.Length + 1));
                if (read == 0) return body.ToArray();
                if (body.Length + read > limit) throw new RequestBodyTooLargeException(limit);
                body.Write(buffer, 0, read);
            }
        }
    }
}

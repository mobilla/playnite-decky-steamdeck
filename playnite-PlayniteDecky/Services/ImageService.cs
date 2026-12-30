using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PlayniteDeckyExtension.Services
{
    /// <summary>Makes small JPEGs of covers and backgrounds, and keeps the last ones in memory.</summary>
    internal class ImageService
    {
        public const int MaxWidth = 1280;
        // Playnite is a 32-bit process, so both limits are low.
        private const int CacheBytes = 24 * 1024 * 1024;
        private readonly SemaphoreSlim _decoders = new SemaphoreSlim(2, 2);
        private readonly object _sync = new object();
        private readonly Dictionary<string, LinkedListNode<KeyValuePair<string, byte[]>>> _cache =
            new Dictionary<string, LinkedListNode<KeyValuePair<string, byte[]>>>();
        private readonly LinkedList<KeyValuePair<string, byte[]>> _recent = new LinkedList<KeyValuePair<string, byte[]>>();
        private int _cachedBytes;

        /// <summary>Returns null if the file is missing or is not an image that Windows can read.</summary>
        public async Task<byte[]?> GetJpeg(string path, int width)
        {
            var file = new FileInfo(path);
            if (!file.Exists) return null;
            var key = $"{width}|{file.LastWriteTimeUtc.Ticks}|{path}";
            if (TryGetCached(key, out var cached)) return cached;

            await _decoders.WaitAsync();
            try
            {
                if (TryGetCached(key, out cached)) return cached;
                var jpeg = Encode(path, width);
                AddToCache(key, jpeg);
                return jpeg;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException ||
                ex is FileFormatException || ex is ArgumentException || ex is OverflowException || ex is COMException)
            {
                return null;
            }
            finally
            {
                _decoders.Release();
            }
        }

        internal static byte[] Encode(string path, int width)
        {
            using (var file = File.OpenRead(path))
            {
                const BitmapCreateOptions options = BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation;
                var originalWidth = BitmapDecoder.Create(file, options, BitmapCacheOption.None).Frames[0].PixelWidth;

                file.Position = 0;
                var image = new BitmapImage();
                image.BeginInit();
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = file;
                image.DecodePixelWidth = Math.Min(width, originalWidth);
                image.EndInit();
                image.Freeze();

                // JPEG has no transparency. Premultiplied pixels without their alpha are the image on black.
                var premultiplied = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
                var stride = premultiplied.PixelWidth * 4;
                var pixels = new byte[stride * premultiplied.PixelHeight];
                premultiplied.CopyPixels(new Int32Rect(0, 0, premultiplied.PixelWidth, premultiplied.PixelHeight), pixels, stride, 0);
                var opaque = BitmapSource.Create(premultiplied.PixelWidth, premultiplied.PixelHeight, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
                opaque.Freeze();

                var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
                encoder.Frames.Add(BitmapFrame.Create(opaque));
                using (var output = new MemoryStream())
                {
                    encoder.Save(output);
                    return output.ToArray();
                }
            }
        }

        private bool TryGetCached(string key, out byte[]? jpeg)
        {
            lock (_sync)
            {
                jpeg = null;
                if (!_cache.TryGetValue(key, out var node)) return false;
                _recent.Remove(node);
                _recent.AddFirst(node);
                jpeg = node.Value.Value;
                return true;
            }
        }

        private void AddToCache(string key, byte[] jpeg)
        {
            lock (_sync)
            {
                if (_cache.ContainsKey(key)) return;
                _cache[key] = _recent.AddFirst(new KeyValuePair<string, byte[]>(key, jpeg));
                _cachedBytes += jpeg.Length;
                while (_cachedBytes > CacheBytes)
                {
                    var oldest = _recent.Last;
                    _recent.RemoveLast();
                    _cache.Remove(oldest.Value.Key);
                    _cachedBytes -= oldest.Value.Value.Length;
                }
            }
        }
    }
}

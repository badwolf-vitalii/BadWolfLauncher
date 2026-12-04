using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BadWolfLauncher.Services;

// Disposable display data, independent of the shortcut database and archives.
internal sealed class WebsiteFaviconService : IDisposable
{
    internal const int MaxIconBytes = 512 * 1024;
    private const int MaxHtmlBytes = 128 * 1024, MaxCacheEntries = 512;
    private static readonly TimeSpan Freshness = TimeSpan.FromDays(7);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(30);
    private static readonly Regex LinkPattern = new("""<link\b(?:"[^"]*"|'[^']*'|[^'">])*>""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));
    private static readonly Regex AttributePattern = new("""(?<name>[^\s=<>/"']+)\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)'|(?<value>[^\s"'=<>]+))""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));
    private static readonly Regex NonMarkupPattern = new(@"<!--[\s\S]*?(?:-->|$)|<(script|style|template)\b[^>]*>[\s\S]*?(?:</\1\s*>|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));

    private readonly string _directory;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _lifetime;
    private readonly SemaphoreSlim _slots = new(4);
    private readonly object _gate = new(), _diskGate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private bool _disposed;

    private sealed class Entry
    {
        internal Task<BitmapSource?> Work = null!;
        internal DateTimeOffset Expires = DateTimeOffset.MaxValue;
    }

    internal WebsiteFaviconService(string directory, HttpMessageHandler? handler = null)
    {
        _directory = directory;
        _lifetime = _stop.Token;
        _http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseDefaultCredentials = false,
            Credentials = null,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        }) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("BadWolfLauncher-Favicon/1.0");
    }

    // Never use the shortcut's saved page path, query, credentials or fragment.
    internal static Uri? Origin(string? target)
    {
        if (!Uri.TryCreate(target, UriKind.Absolute, out var url) || !Allowed(url))
            return null;
        return new Uri(url.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) + "/");
    }

    private static bool Allowed(Uri uri) => uri.IsAbsoluteUri &&
        (uri.Scheme is "http" or "https") && !string.IsNullOrEmpty(uri.Host) &&
        string.IsNullOrEmpty(uri.UserInfo);

    // All disk access, HTTP work, decoding and encoding happen off the UI
    // thread. Duplicate origins share an in-flight task and frozen image.
    internal Task<BitmapSource?> GetAsync(Uri origin)
    {
        var key = origin.AbsoluteUri;
        lock (_gate)
        {
            if (_disposed) return Task.FromResult<BitmapSource?>(null);
            if (_entries.TryGetValue(key, out var existing) && existing.Expires > DateTimeOffset.UtcNow)
                return existing.Work;

            foreach (var old in _entries.Where(pair => pair.Value.Work.IsCompleted)
                .OrderBy(pair => pair.Value.Expires).Take(Math.Max(0, _entries.Count - MaxCacheEntries + 1)).ToArray())
                _entries.Remove(old.Key);

            var entry = new Entry();
            entry.Work = Task.Run(async () =>
            {
                BitmapSource? image = null;
                var lifetime = RetryDelay;
                try { (image, lifetime) = await LoadAsync(origin, _lifetime).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
                finally
                {
                    lock (_gate) entry.Expires = DateTimeOffset.UtcNow + lifetime;
                }
                return image;
            });
            _entries[key] = entry;
            return entry.Work;
        }
    }

    internal string CachePath(Uri origin) => Path.Combine(_directory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(origin.AbsoluteUri))) + ".png");

    private async Task<(BitmapSource?, TimeSpan)> LoadAsync(Uri origin, CancellationToken token)
    {
        var path = CachePath(origin);
        BitmapSource? stale = null;
        try
        {
            var file = new FileInfo(path);
            if (file.Exists && file.Length <= MaxIconBytes)
            {
                stale = Decode(await File.ReadAllBytesAsync(path, token).ConfigureAwait(false));
                var age = DateTime.UtcNow - file.LastWriteTimeUtc;
                if (stale is not null && age >= TimeSpan.Zero && age < Freshness)
                    return (stale, Freshness - age);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }

        await _slots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var image = await DiscoverAsync(origin, timeout.Token).ConfigureAwait(false);
            if (image is null) return (stale, RetryDelay);
            Save(path, image);
            return (image, Freshness);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return (stale, RetryDelay); }
        finally { _slots.Release(); }
    }

    private async Task<BitmapSource?> DiscoverAsync(Uri origin, CancellationToken token)
    {
        var page = await DownloadAsync(origin, MaxHtmlBytes, prefix: true, token).ConfigureAwait(false);
        var pageUri = page?.Address ?? origin;
        var declared = page is null ? Array.Empty<Uri>() : FindDeclaredIcons(pageUri,
            Encoding.UTF8.GetString(page.Bytes)).ToArray();
        var candidates = declared.Take(4)
            .Concat(new[] { new Uri(pageUri, "/favicon.ico"), new Uri(origin, "/favicon.ico") }).Distinct();
        foreach (var icon in candidates)
        {
            token.ThrowIfCancellationRequested();
            var response = await DownloadAsync(icon, MaxIconBytes, prefix: false, token).ConfigureAwait(false);
            if (response is not null && Decode(response.Bytes) is BitmapSource image)
                return image;
        }
        return null;
    }

    internal static IReadOnlyList<Uri> FindDeclaredIcons(Uri page, string html)
    {
        try
        {
            html = NonMarkupPattern.Replace(html, "");
            var result = new List<(int Rank, Uri Address)>();
            foreach (Match tag in LinkPattern.Matches(html))
            {
                var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match attribute in AttributePattern.Matches(tag.Value))
                    attributes.TryAdd(attribute.Groups["name"].Value, WebUtility.HtmlDecode(attribute.Groups["value"].Value));
                if (!attributes.TryGetValue("rel", out var rel) ||
                    !attributes.TryGetValue("href", out var href) || string.IsNullOrWhiteSpace(href)) continue;
                var tokens = rel.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var rank = tokens.Contains("icon", StringComparer.OrdinalIgnoreCase) ? 0 :
                    tokens.Any(x => x.Equals("apple-touch-icon", StringComparison.OrdinalIgnoreCase) ||
                        x.Equals("apple-touch-icon-precomposed", StringComparison.OrdinalIgnoreCase)) ? 1 : -1;
                if (rank < 0 || !Uri.TryCreate(page, href.Trim(), out var uri) || !Allowed(uri) ||
                    (page.Scheme == "https" && uri.Scheme != "https")) continue;
                // WPF's raster codecs do not render SVG. Try other declared
                // raster icons and favicon.ico instead.
                if (uri.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ||
                    (attributes.TryGetValue("type", out var type) &&
                     type.Contains("svg", StringComparison.OrdinalIgnoreCase))) continue;
                uri = new UriBuilder(uri) { Fragment = "" }.Uri;
                result.Add((rank, uri));
            }
            return result.OrderBy(x => x.Rank).Select(x => x.Address).Distinct().Take(8).ToArray();
        }
        catch (RegexMatchTimeoutException) { return Array.Empty<Uri>(); }
    }

    private sealed record Download(Uri Address, byte[] Bytes);

    private async Task<Download?> DownloadAsync(Uri address, int limit, bool prefix, CancellationToken token)
    {
        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        requestTimeout.CancelAfter(TimeSpan.FromSeconds(4));
        var requestToken = requestTimeout.Token;
        try
        {
            for (var redirects = 0; redirects <= 4; redirects++)
            {
                if (!Allowed(address)) return null;
                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken).ConfigureAwait(false);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    var location = response.Headers.Location;
                    if (location is null || !Uri.TryCreate(address, location, out var next) || !Allowed(next) ||
                        (address.Scheme == "https" && next.Scheme != "https")) return null;
                    address = next;
                    continue;
                }
                if (!response.IsSuccessStatusCode) return null;
                if (!prefix && response.Content.Headers.ContentLength > limit) return null;
                using var input = await response.Content.ReadAsStreamAsync(requestToken).ConfigureAwait(false);
                using var output = new MemoryStream();
                var buffer = new byte[8192];
                while (output.Length <= limit)
                {
                    var count = await input.ReadAsync(buffer.AsMemory(0,
                        (int)Math.Min(buffer.Length, limit + 1 - output.Length)), requestToken).ConfigureAwait(false);
                    if (count == 0) break;
                    output.Write(buffer, 0, count);
                    if (output.Length >= limit && prefix) break;
                }
                if (!prefix && output.Length > limit) return null;
                var bytes = output.ToArray();
                if (bytes.Length > limit) Array.Resize(ref bytes, limit);
                return new Download(address, bytes);
            }
        }
        catch (HttpRequestException) { }
        catch (IOException) { }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        return null;
    }

    internal static BitmapSource? Decode(byte[] bytes)
    {
        if (bytes.Length < 8 || bytes.Length > MaxIconBytes) return null;
        var span = bytes.AsSpan();
        var known = span.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            span.StartsWith(new byte[] { 0, 0, 1, 0 }) ||
            span.StartsWith(new byte[] { 255, 216, 255 }) ||
            span.StartsWith("GIF8"u8) || span.StartsWith("BM"u8) ||
            (bytes.Length >= 12 && span.StartsWith("RIFF"u8) && span.Slice(8, 4).SequenceEqual("WEBP"u8));
        if (!known) return null;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.DelayCreation,
                BitmapCacheOption.OnDemand);
            var frame = decoder.Frames.Take(64)
                .Where(x => x.PixelWidth is > 0 and <= 1024 && x.PixelHeight is > 0 and <= 1024)
                .OrderBy(x => Math.Abs(Math.Max(x.PixelWidth, x.PixelHeight) - 128))
                .ThenByDescending(x => Math.Max(x.PixelWidth, x.PixelHeight)).FirstOrDefault();
            if (frame is null) return null;
            var scale = Math.Min(1.0, 128.0 / Math.Max(frame.PixelWidth, frame.PixelHeight));
            BitmapSource source = scale < 1 ? new TransformedBitmap(frame, new ScaleTransform(scale, scale)) : frame;
            var converted = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
            var stride = checked(converted.PixelWidth * 4);
            var pixels = new byte[checked(stride * converted.PixelHeight)];
            converted.CopyPixels(pixels, stride, 0);
            // Copy pixels away from the decoder/stream, then freeze for WPF.
            var result = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96,
                PixelFormats.Pbgra32, null, pixels, stride);
            result.Freeze();
            return result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private void Save(string path, BitmapSource image)
    {
        lock (_diskGate)
        {
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(_directory);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using (var stream = File.Create(temporary)) encoder.Save(stream);
                File.Move(temporary, path, overwrite: true);
                var files = new DirectoryInfo(_directory).EnumerateFiles("*.png")
                    .OrderByDescending(x => x.LastWriteTimeUtc).ToArray();
                foreach (var excess in files.Skip(MaxCacheEntries))
                    try { excess.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            finally
            {
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _entries.Clear();
        }
        _stop.Cancel();
        _http.Dispose();
        // Workers may still be releasing a slot or checking cancellation.
    }
}

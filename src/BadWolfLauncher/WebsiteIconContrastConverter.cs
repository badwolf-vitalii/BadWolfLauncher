using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BadWolfLauncher;

// Only the presentation is theme-dependent. Never change the downloaded
// image or disk cache. Weak keys let discarded favicon images be collected.
public sealed class WebsiteIconContrastConverter : IMultiValueConverter
{
    private readonly ConditionalWeakTable<BitmapSource, Dictionary<Color, BitmapSource>> _variants = new();

    public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not BitmapSource source)
            return null;
        if (values[1] is not Color backdrop || backdrop.A == 0)
            return source;

        var variants = _variants.GetOrCreateValue(source);
        if (!variants.TryGetValue(backdrop, out var result))
        {
            result = WebsiteIconContrast.Create(source, backdrop);
            variants[backdrop] = result;
        }
        return result;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        targetTypes.Select(_ => Binding.DoNothing).ToArray();
}

internal static class WebsiteIconContrast
{
    private readonly record struct PixelPoint(int X, int Y);

    internal static BitmapSource Create(BitmapSource source, Color backdrop)
    {
        if (backdrop.A == 0) return source;
        var width = source.PixelWidth;
        var height = source.PixelHeight;
        // WebsiteFaviconService normalizes images to at most 128 pixels.
        if (width is < 2 or > 128 || height is < 2 or > 128) return source;

        var bitmap = source.Format == PixelFormats.Pbgra32
            ? source : new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        var stride = width * 4;
        var pixels = new byte[stride * height];
        bitmap.CopyPixels(pixels, stride, 0);

        var points = new List<PixelPoint>(height * 2);
        var darkWeight = 0;
        var foregroundWeight = 0;
        var hasTransparency = false;
        var minX = width;
        var minY = height;
        var maxX = -1;
        var maxY = -1;
        for (var y = 0; y < height; y++)
        {
            var left = width;
            var right = -1;
            for (var x = 0; x < width; x++)
            {
                var i = y * stride + x * 4;
                var alpha = pixels[i + 3];
                hasTransparency |= alpha < 250;
                if (alpha > 0)
                {
                    minX = Math.Min(minX, x);
                    minY = Math.Min(minY, y);
                    maxX = Math.Max(maxX, x);
                    maxY = Math.Max(maxY, y);
                }
                if (alpha < 128) continue;
                left = Math.Min(left, x);
                right = x;

                // Pbgra32 channels are premultiplied. Compare the original
                // color, not an artificially dark antialiased edge.
                var luminance = (54 * pixels[i + 2] + 183 * pixels[i + 1] + 19 * pixels[i]) / 256.0;
                foregroundWeight += alpha;
                if (luminance / alpha < 0.46) darkWeight += alpha;
            }
            if (right < 0) continue;
            points.Add(new PixelPoint(left, y));
            if (right != left) points.Add(new PixelPoint(right, y));
        }

        // Do not fill the negative spaces of bright, already-readable logos
        // or modify an opaque favicon. A mixed dark/bright logo needs its
        // existing palette; require a clear majority of dark foreground.
        if (!hasTransparency || foregroundWeight == 0 ||
            darkWeight * 100L < foregroundWeight * 65L) return source;

        var hull = ConvexHull(points);
        if (hull.Count < 3) return source;

        // A tight silhouette envelope also covers internal cut-outs that
        // touch the outside, as in the circular GitHub mark. Add only a
        // narrow, antialiased rim (roughly one display pixel), rather than
        // making the entire bitmap rectangle opaque.
        var margin = 0.5 + Math.Max(0.5, Math.Max(width, height) / 48.0);

        // A downloaded favicon can use every pixel up to its original
        // bitmap boundary. The light rim is wider than that bitmap, so
        // drawing it in place used to cut off its top/bottom/side arcs.
        // Reserve enough room for both the original antialiased pixels
        // and the entire expanded hull, including a fully transparent
        // outer pixel. Grow symmetrically to preserve the icon's center
        // and aspect ratio as closely as possible in the existing card.
        var requiredInset = (int)Math.Ceiling(margin + 0.5) + 1;
        var existingInset = Math.Min(Math.Min(minX, width - 1 - maxX),
            Math.Min(minY, height - 1 - maxY));
        var padding = Math.Max(0, requiredInset - existingInset);
        if (padding > 0)
        {
            var paddedWidth = width + padding * 2;
            var paddedHeight = height + padding * 2;
            var paddedStride = paddedWidth * 4;
            var padded = new byte[paddedStride * paddedHeight];
            for (var y = 0; y < height; y++)
                Buffer.BlockCopy(pixels, y * stride, padded,
                    (y + padding) * paddedStride + padding * 4, stride);

            for (var i = 0; i < hull.Count; i++)
                hull[i] = new PixelPoint(hull[i].X + padding, hull[i].Y + padding);

            width = paddedWidth;
            height = paddedHeight;
            stride = paddedStride;
            pixels = padded;
        }

        var edges = hull.Select((p, index) =>
        {
            var q = hull[(index + 1) % hull.Count];
            var dx = q.X - p.X;
            var dy = q.Y - p.Y;
            var lengthSquared = (double)(dx * dx + dy * dy);
            return (Point: p, Dx: dx, Dy: dy, Length: Math.Sqrt(lengthSquared), LengthSquared: lengthSquared);
        }).ToArray();

        var changed = false;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var i = y * stride + x * 4;
            var alpha = pixels[i + 3];
            if (alpha == 255) continue; // preserve all opaque brand colors

            var inside = true;
            var outsideRim = false;
            foreach (var edge in edges)
            {
                var signed = (edge.Dx * (y - edge.Point.Y) -
                    edge.Dy * (x - edge.Point.X)) / edge.Length;
                if (signed < 0) inside = false;
                if (signed + margin + 0.5 <= 0)
                {
                    outsideRim = true;
                    break;
                }
            }
            if (outsideRim) continue;

            var coverage = 1.0;
            if (!inside)
            {
                // Use distance to the finite hull segments, not the
                // intersection of expanded infinite half-planes. Acute
                // corners would otherwise form long miter spikes extending
                // beyond the padding reserved for the rounded rim.
                var distanceSquared = double.PositiveInfinity;
                foreach (var edge in edges)
                {
                    var dx = x - edge.Point.X;
                    var dy = y - edge.Point.Y;
                    var along = Math.Clamp((dx * edge.Dx + dy * edge.Dy) / edge.LengthSquared, 0.0, 1.0);
                    var rx = dx - along * edge.Dx;
                    var ry = dy - along * edge.Dy;
                    distanceSquared = Math.Min(distanceSquared, rx * rx + ry * ry);
                }
                coverage = Math.Clamp(margin + 0.5 - Math.Sqrt(distanceSquared), 0.0, 1.0);
            }
            var addedAlpha = (int)Math.Round((255 - alpha) * (backdrop.A / 255.0) * coverage);
            if (addedAlpha == 0) continue;

            // Composite the original premultiplied pixels over the light
            // silhouette backing. Transparent corners stay transparent.
            pixels[i] = (byte)Math.Min(255, pixels[i] + (backdrop.B * addedAlpha + 127) / 255);
            pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] + (backdrop.G * addedAlpha + 127) / 255);
            pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] + (backdrop.R * addedAlpha + 127) / 255);
            pixels[i + 3] = (byte)(alpha + addedAlpha);
            changed = true;
        }

        if (!changed) return source;
        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    private static List<PixelPoint> ConvexHull(List<PixelPoint> points)
    {
        var sorted = points.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToArray();
        if (sorted.Length < 3) return sorted.ToList();

        static int Cross(PixelPoint a, PixelPoint b, PixelPoint c) =>
            (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

        static List<PixelPoint> Half(IEnumerable<PixelPoint> sequence)
        {
            var half = new List<PixelPoint>();
            foreach (var point in sequence)
            {
                while (half.Count >= 2 && Cross(half[^2], half[^1], point) <= 0)
                    half.RemoveAt(half.Count - 1);
                half.Add(point);
            }
            return half;
        }

        var lower = Half(sorted);
        var upper = Half(sorted.Reverse());
        lower.RemoveAt(lower.Count - 1);
        upper.RemoveAt(upper.Count - 1);
        lower.AddRange(upper);
        return lower;
    }
}

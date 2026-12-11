using System.Globalization;
using System.Text;
using QRCoder;

namespace RadioPlayer.Core.Remote;

/// <summary>QR codes for the phone link. Pure managed (QRCoder, no System.Drawing), so it also runs on macOS / Linux.</summary>
public static class RemoteQr
{
    /// <summary>The QR code as PNG bytes (black on white, with the quiet zone).</summary>
    public static byte[] QrPng(string text, int pixelsPerModule = 10)
    {
        using var data = Make(text);
        return new PngByteQRCode(data).GetGraphic(Math.Clamp(pixelsPerModule, 1, 64));
    }

    /// <summary>The QR code as an SVG document (scales to any size; black on white, with the quiet zone).</summary>
    public static string QrSvg(string text)
    {
        using var data = Make(text);
        var m = data.ModuleMatrix;                   // includes the 4-module quiet zone
        int n = m.Count;
        var path = new StringBuilder();
        for (int y = 0; y < n; y++)
        {
            int x = 0;
            while (x < n)
            {
                if (!m[y][x]) { x++; continue; }
                int start = x;
                while (x < n && m[y][x]) x++;
                path.Append(CultureInfo.InvariantCulture, $"M{start} {y}h{x - start}v1h-{x - start}z");
            }
        }
        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {n} {n}\" shape-rendering=\"crispEdges\">" +
               $"<rect width=\"{n}\" height=\"{n}\" fill=\"#fff\"/><path d=\"{path}\" fill=\"#000\"/></svg>";
    }

    private static QRCodeData Make(string text)
    {
        if (string.IsNullOrEmpty(text)) throw new ArgumentException("Nothing to encode", nameof(text));
        using var gen = new QRCodeGenerator();
        return gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
    }
}

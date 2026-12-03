using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketPC.Core.Remote.Status;

namespace PocketPC.Companion;

/// <summary>
/// Peek: one small screenshot of all the screens, as a JPEG. It uses the same screen capture as screenshots and OBS,
/// so in privacy mode it shows the real desktop (the black cover window is hidden from capture).
/// </summary>
internal sealed class WindowsPeekSource : IPeekSource
{
    private const long JpegQuality = 60;

    private readonly ILogger _logger;

    public WindowsPeekSource(ILogger? logger = null) => _logger = logger ?? NullLogger.Instance;

    public PeekImage? Capture(int maxWidth)
    {
        try
        {
            var area = SystemInformation.VirtualScreen;
            if (area.Width <= 0 || area.Height <= 0)
            {
                return null;
            }

            using var full = new Bitmap(area.Width, area.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(full))
            {
                g.CopyFromScreen(area.Location, Point.Empty, area.Size);
            }

            var width = Math.Min(maxWidth, area.Width);
            var height = Math.Max(1, (int)Math.Round(area.Height * (width / (double)area.Width)));
            using var small = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(full, 0, 0, width, height);
            }

            using var output = new MemoryStream();
            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(Encoder.Quality, JpegQuality);
            small.Save(output, codec, parameters);
            return new PeekImage(output.ToArray(), width, height);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or ExternalException or ArgumentException or InvalidOperationException)
        {
            // The secure desktop (UAC prompt, lock screen) can't be captured.
            _logger.LogWarning(e, "Peek: screen capture failed");
            return null;
        }
    }
}

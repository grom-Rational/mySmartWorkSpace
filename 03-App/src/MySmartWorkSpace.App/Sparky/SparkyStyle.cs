using System.IO;

namespace MySmartWorkSpace.App.Sparky;

/// <summary>The Sparky design used in the app (splash, start screen, chat avatar).</summary>
public static class SparkyStyle
{
    /// <summary>Chosen design; MYSMARTWORKSPACE_SPARKY=Funke|Tropfen|Bot|Blase overrides it for trying out.</summary>
    public static SparkyVariant Current { get; } =
        Enum.TryParse<SparkyVariant>(Environment.GetEnvironmentVariable("MYSMARTWORKSPACE_SPARKY"), ignoreCase: true, out var v) ? v : SparkyVariant.Bot;

    /// <summary>
    /// Writes a multi-size .ico (PNG entries) of a Sparky design. Used once via <c>--render-icon &lt;file&gt;</c>
    /// to produce <c>Sparky.ico</c>, the exe/taskbar icon.
    /// </summary>
    public static void WriteIcon(string path, SparkyVariant variant)
    {
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 256];
        var images = sizes.Select(size => (size, png: RenderPng(variant, size))).ToList();
        using var file = File.Create(path);
        using var w = new BinaryWriter(file);
        w.Write((short)0);
        w.Write((short)1);
        w.Write((short)images.Count);
        var offset = 6 + (16 * images.Count);
        foreach (var (size, png) in images)
        {
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((short)1);
            w.Write((short)32);
            w.Write(png.Length);
            w.Write(offset);
            offset += png.Length;
        }

        foreach (var (_, png) in images)
        {
            w.Write(png);
        }
    }

    /// <summary>Writes a single large PNG (e.g. for slides or docs). Used via <c>--render-png &lt;file&gt; [size]</c>.</summary>
    public static void WritePng(string path, SparkyVariant variant, int size) => File.WriteAllBytes(path, RenderPng(variant, size));

    private static byte[] RenderPng(SparkyVariant variant, int size)
    {
        var face = new SparkyFace { Variant = variant, IsAnimated = false, Width = size, Height = size };
        face.Measure(new System.Windows.Size(size, size));
        face.Arrange(new System.Windows.Rect(0, 0, size, size));
        face.UpdateLayout();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(size, size, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(face);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }
}

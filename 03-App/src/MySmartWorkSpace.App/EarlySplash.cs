using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace MySmartWorkSpace.App;

/// <summary>
/// The first thing the user sees after starting the app: a static card with Sparky, shown by plain Win32 calls on its own thread, started as
/// the first statement of <c>Main</c> (no WPF, no Velopack, no settings parsing beyond the theme). The WPF <see cref="Sparky.SplashWindow"/>
/// takes over as soon as WPF is up and closes this one (<see cref="Close"/>).
/// The picture (EarlySplash.*.bin) is rendered from the WPF splash with <c>--render-splash</c>, see <see cref="Sparky.SplashWindow.WriteNativeCard"/>.
/// Nothing here may disturb the start: every failure just means that there is no early splash.
/// </summary>
internal static class EarlySplash
{
    private static readonly TimeSpan SafetyTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Size of the card in device-independent pixels (the WPF splash window); the picture has twice as many pixels and is scaled to the screen's DPI.</summary>
    internal const int LogicalWidth = 420;
    internal const int LogicalHeight = 360;
    internal const int PictureScale = 2;
    private static volatile bool _closeRequested;
    private static IntPtr _window;
    private static TimerProc? _timeout;

    /// <summary>True once the card is on screen.</summary>
    public static bool IsVisible { get; private set; }

    /// <summary>No early splash for the Velopack hooks (install, update, uninstall) and for the tools that start without a main window.</summary>
    public static bool ShouldShow(string[] args)
    {
        foreach (var arg in args)
        {
            if (arg.StartsWith("--veloapp", StringComparison.OrdinalIgnoreCase)
                || arg is "--smoke-test" or "--render-png" or "--render-icon" or "--render-splash" or "--sparky-gallery")
            {
                return false;
            }
        }

        return true;
    }

    public static void Start() => new Thread(Run) { IsBackground = true, Name = "EarlySplash" }.Start();

    /// <summary>Removes the card (or keeps it from appearing if it is not shown yet). Callable from any thread, any number of times.</summary>
    public static void Close()
    {
        _closeRequested = true;
        var window = _window;
        if (window != IntPtr.Zero)
        {
            Native.PostMessageW(window, Native.WM_CLOSE, UIntPtr.Zero, IntPtr.Zero);
        }
    }

    private static void Run()
    {
        var screen = IntPtr.Zero;
        var memory = IntPtr.Zero;
        var bitmap = IntPtr.Zero;
        try
        {
            // Same DPI awareness as WPF's windows (system), so the card is as large and as centered as the WPF splash that takes over.
            Native.SetThreadDpiAwarenessContext(new IntPtr(-2));
            var (cardWidth, cardHeight, cardPixels) = LoadCard(ReadIsDark());
            var scale = Math.Max(96, (int)Native.GetDpiForSystem()) / 96.0;
            var width = (int)Math.Round(LogicalWidth * scale);
            var height = (int)Math.Round(LogicalHeight * scale);
            var pixels = width == cardWidth && height == cardHeight ? cardPixels : Scale(cardPixels, cardWidth, cardHeight, width, height);
            if (_closeRequested)
            {
                return;
            }

            Native.SystemParametersInfoW(Native.SPI_GETWORKAREA, 0, out var work, 0);
            var position = new Native.POINT { X = work.Left + (work.Right - work.Left - width) / 2, Y = work.Top + (work.Bottom - work.Top - height) / 2 };
            var window = Native.CreateWindowExW(Native.WS_EX_LAYERED | Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE,
                "Static", string.Empty, Native.WS_POPUP, position.X, position.Y, width, height, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (window == IntPtr.Zero)
            {
                return;
            }

            screen = Native.GetDC(IntPtr.Zero);
            memory = Native.CreateCompatibleDC(screen);
            var header = new Native.BITMAPINFOHEADER { biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
            bitmap = Native.CreateDIBSection(screen, ref header, 0, out var bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero)
            {
                Native.DestroyWindow(window);
                return;
            }

            Marshal.Copy(pixels, 0, bits, pixels.Length);
            Native.SelectObject(memory, bitmap);
            var size = new Native.SIZE { cx = width, cy = height };
            var source = new Native.POINT();
            var blend = new Native.BLENDFUNCTION { SourceConstantAlpha = 255, AlphaFormat = Native.AC_SRC_ALPHA };
            Native.UpdateLayeredWindow(window, screen, ref position, ref size, memory, ref source, 0, ref blend, Native.ULW_ALPHA);

            _window = window;
            if (_closeRequested)
            {
                Native.DestroyWindow(window);
                return;
            }

            Native.ShowWindow(window, Native.SW_SHOWNOACTIVATE);
            IsVisible = true;
            StartupTrace.Mark("Native splash shown");
            _timeout = (hwnd, _, _, _) => Native.DestroyWindow(hwnd);
            Native.SetTimer(window, new UIntPtr(1), (uint)SafetyTimeout.TotalMilliseconds, _timeout);

            while (Native.GetMessageW(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                Native.TranslateMessage(ref message);
                Native.DispatchMessageW(ref message);
                if (!Native.IsWindow(window))
                {
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            // Not even a missing picture or an exotic Windows version may stop the app from starting.
            StartupTrace.Mark("Native splash failed: " + ex.GetType().Name);
        }
        finally
        {
            IsVisible = false;
            _window = IntPtr.Zero;
            if (bitmap != IntPtr.Zero)
            {
                Native.DeleteObject(bitmap);
            }

            if (memory != IntPtr.Zero)
            {
                Native.DeleteDC(memory);
            }

            if (screen != IntPtr.Zero)
            {
                Native.ReleaseDC(IntPtr.Zero, screen);
            }
        }
    }

    /// <summary>Theme of the settings file (light, dark), otherwise the Windows setting. Read without the settings classes so that nothing else has to be loaded yet.</summary>
    private static bool ReadIsDark()
    {
        try
        {
            var root = Environment.GetEnvironmentVariable("MYSMARTWORKSPACE_DATA_DIR");
            if (string.IsNullOrWhiteSpace(root))
            {
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "mySmartWorkSpace");
            }

            var file = Path.Combine(root, "settings.json");
            if (File.Exists(file))
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(file));
                if (document.RootElement.TryGetProperty("Theme", out var theme) && theme.ValueKind == JsonValueKind.String)
                {
                    switch (theme.GetString()?.Trim().ToLowerInvariant())
                    {
                        case "dark":
                            return true;
                        case "light":
                            return false;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unreadable settings: follow Windows, as the app does later.
        }

        return ThemeManager.SystemPrefersDark();
    }

    private static (int Width, int Height, byte[] Pixels) LoadCard(bool dark)
    {
        using var stream = typeof(EarlySplash).Assembly.GetManifestResourceStream(dark ? "EarlySplash.dark.bin" : "EarlySplash.light.bin")
            ?? throw new InvalidOperationException("The picture of the early splash is missing.");
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var width = reader.ReadInt32();
        var height = reader.ReadInt32();
        var pixels = new byte[width * height * 4];
        using var deflate = new DeflateStream(stream, CompressionMode.Decompress);
        deflate.ReadExactly(pixels);
        return (width, height, pixels);
    }

    /// <summary>Bilinear scaling of premultiplied BGRA pixels (the picture is drawn for twice the 96 DPI, the screen may have less or more).</summary>
    private static byte[] Scale(byte[] source, int sourceWidth, int sourceHeight, int width, int height)
    {
        var result = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var fy = Math.Clamp(((y + 0.5) * sourceHeight / height) - 0.5, 0, sourceHeight - 1);
            var y0 = (int)fy;
            var y1 = Math.Min(y0 + 1, sourceHeight - 1);
            var ty = fy - y0;
            for (var x = 0; x < width; x++)
            {
                var fx = Math.Clamp(((x + 0.5) * sourceWidth / width) - 0.5, 0, sourceWidth - 1);
                var x0 = (int)fx;
                var x1 = Math.Min(x0 + 1, sourceWidth - 1);
                var tx = fx - x0;
                var target = ((y * width) + x) * 4;
                for (var c = 0; c < 4; c++)
                {
                    var top = (source[(((y0 * sourceWidth) + x0) * 4) + c] * (1 - tx)) + (source[(((y0 * sourceWidth) + x1) * 4) + c] * tx);
                    var bottom = (source[(((y1 * sourceWidth) + x0) * 4) + c] * (1 - tx)) + (source[(((y1 * sourceWidth) + x1) * 4) + c] * tx);
                    result[target + c] = (byte)Math.Round((top * (1 - ty)) + (bottom * ty));
                }
            }
        }

        return result;
    }

    private delegate void TimerProc(IntPtr window, uint message, UIntPtr id, uint time);

    private static class Native
    {
        public const uint WM_CLOSE = 0x0010;
        public const int WS_EX_TOPMOST = 0x00000008;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_LAYERED = 0x00080000;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const uint WS_POPUP = 0x80000000;
        public const int SW_SHOWNOACTIVATE = 4;
        public const uint SPI_GETWORKAREA = 0x0030;
        public const uint ULW_ALPHA = 2;
        public const byte AC_SRC_ALPHA = 1;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int cx, cy; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth, biHeight;
            public ushort biPlanes, biBitCount;
            public uint biCompression, biSizeImage;
            public int biXPelsPerMeter, biYPelsPerMeter;
            public uint biClrUsed, biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public UIntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
        }

        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyWindow(IntPtr window);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindow(IntPtr window);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostMessageW(IntPtr window, uint message, UIntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern int GetMessageW(out MSG message, IntPtr window, uint min, uint max);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool TranslateMessage(ref MSG message);

        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern IntPtr DispatchMessageW(ref MSG message);

        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern UIntPtr SetTimer(IntPtr window, UIntPtr id, uint milliseconds, TimerProc? callback);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SystemParametersInfoW(uint action, uint param, out RECT value, uint winIni);

        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern IntPtr GetDC(IntPtr window);

        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern int ReleaseDC(IntPtr window, IntPtr dc);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UpdateLayeredWindow(IntPtr window, IntPtr dstDc, ref POINT dstPosition, ref SIZE size, IntPtr srcDc, ref POINT srcPosition, uint colorKey, ref BLENDFUNCTION blend, uint flags);

        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        [DllImport("user32.dll", ExactSpelling = true)]
        public static extern uint GetDpiForSystem();

        [DllImport("gdi32.dll", ExactSpelling = true)]
        public static extern IntPtr CreateCompatibleDC(IntPtr dc);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        public static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER header, uint usage, out IntPtr bits, IntPtr section, uint offset);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteDC(IntPtr dc);
    }
}

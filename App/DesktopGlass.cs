using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Shengun.App;

public sealed class DesktopGlass
{
    private const int Shrink = 2;
    private const int Reach = 4;
    private const int Passes = 3;
    private const int Pad = Shrink * Reach * Passes;
    private const double Saturation = 1.5;

    private readonly FrameworkElement _element;
    private readonly Window _window;
    private readonly Action<ImageSource> _show;
    private readonly Action<bool> _brightChanged;
    private readonly ImageScaling _scaling;
    private readonly nint _owner;

    private Int32Rect _place;
    private nint _lens;
    private byte[] _raw = [];
    private byte[] _previous = [];
    private int _rawWidth, _rawHeight, _rawStride;
    private Bounds _source;
    private WriteableBitmap? _bitmap;
    private bool? _bright;
    private DispatcherTimer? _timer;

    public DesktopGlass(FrameworkElement element, Window window, Action<ImageSource> show, Action<bool> brightChanged)
    {
        _element = element;
        _window = window;
        _show = show;
        _brightChanged = brightChanged;
        _scaling = Receive;
        _owner = new WindowInteropHelper(window).Handle;
        element.LayoutUpdated += (_, _) => Measure();
        Measure();
        var thread = new Thread(Run) { IsBackground = true, Name = "Glass" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private void Measure()
    {
        if (PresentationSource.FromVisual(_element)?.CompositionTarget is not { } target || !_element.IsDescendantOf(_window))
            return;
        var area = _element.TransformToAncestor(_window).TransformBounds(new Rect(_element.RenderSize));
        area.Transform(target.TransformToDevice);
        var place = new Int32Rect((int)Math.Round(area.X), (int)Math.Round(area.Y), (int)Math.Round(area.Width), (int)Math.Round(area.Height));
        lock (_scaling)
            _place = place;
    }

    private void Run()
    {
        if (!MagInitialize())
            return;
        var host = CreateWindowEx(0x08080080, "Static", "", 0x80000000, 0, 0, 1, 1, 0, 0, 0, 0);
        _lens = CreateWindowEx(0, "Magnifier", "", 0x50000000, 0, 0, 1, 1, host, 0, 0, 0);
        if (_lens == 0 || !MagSetImageScalingCallback(_lens, _scaling))
            return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Dispatcher.Run();
    }

    private void Refresh()
    {
        Int32Rect place;
        lock (_scaling)
            place = _place;
        if (place.Width < Shrink || place.Height < Shrink || IsIconic(_owner) || !IsWindowVisible(_owner) || !GetWindowRect(_owner, out var frame))
            return;

        var left = frame.Left + place.X;
        var top = frame.Top + place.Y;
        var screenLeft = GetSystemMetrics(76);
        var screenTop = GetSystemMetrics(77);
        var source = new Bounds
        {
            Left = Math.Max(left - Pad, screenLeft),
            Top = Math.Max(top - Pad, screenTop),
            Right = Math.Min(left + place.Width + Pad, screenLeft + GetSystemMetrics(78)),
            Bottom = Math.Min(top + place.Height + Pad, screenTop + GetSystemMetrics(79))
        };
        if (source.Right - source.Left < Shrink || source.Bottom - source.Top < Shrink)
            return;

        _source = source;
        _rawWidth = 0;
        SetWindowPos(_lens, 0, 0, 0, source.Right - source.Left, source.Bottom - source.Top, 0x16);
        if (!MagSetWindowFilterList(_lens, 0, 1, [_owner]) || !MagSetWindowSource(_lens, source) || _rawWidth == 0)
            return;
        var same = _raw.AsSpan().SequenceEqual(_previous);
        _timer!.Interval = TimeSpan.FromMilliseconds(same ? 80 : 25);
        if (same)
            return;
        if (_previous.Length != _raw.Length)
            _previous = new byte[_raw.Length];
        _raw.CopyTo(_previous, 0);
        Render(left, top, place.Width, place.Height);
    }

    private bool Receive(nint window, nint data, ImageHeader header, nint output, ImageHeader outputHeader, Bounds whole, Bounds clipped, nint dirty)
    {
        var length = (int)(header.Stride * header.Height);
        if (_raw.Length != length)
            _raw = new byte[length];
        Marshal.Copy(data + (int)header.Offset, _raw, 0, length);
        _rawWidth = (int)header.Width;
        _rawHeight = (int)header.Height;
        _rawStride = (int)header.Stride;
        return true;
    }

    private void Render(int left, int top, int width, int height)
    {
        var margin = Reach * Passes;
        var outWidth = width / Shrink;
        var outHeight = height / Shrink;
        var fullWidth = outWidth + 2 * margin;
        var fullHeight = outHeight + 2 * margin;
        var pixels = new float[fullWidth * fullHeight * 3];
        for (var y = 0; y < fullHeight; y++)
        for (var x = 0; x < fullWidth; x++)
        for (var sy = 0; sy < Shrink; sy++)
        for (var sx = 0; sx < Shrink; sx++)
        {
            var px = Math.Clamp(left - Pad + x * Shrink + sx - _source.Left, 0, _rawWidth - 1);
            var py = Math.Clamp(top - Pad + y * Shrink + sy - _source.Top, 0, _rawHeight - 1);
            var from = py * _rawStride + px * 4;
            var to = (y * fullWidth + x) * 3;
            pixels[to] += _raw[from];
            pixels[to + 1] += _raw[from + 1];
            pixels[to + 2] += _raw[from + 2];
        }

        var swap = new float[pixels.Length];
        for (var pass = 0; pass < Passes; pass++)
        {
            Blur(pixels, swap, fullWidth, fullHeight, 3, fullWidth * 3);
            Blur(swap, pixels, fullHeight, fullWidth, fullWidth * 3, 3);
        }

        var result = new byte[outWidth * outHeight * 4];
        var light = 0.0;
        for (var y = 0; y < outHeight; y++)
        for (var x = 0; x < outWidth; x++)
        {
            var from = ((y + margin) * fullWidth + x + margin) * 3;
            var to = (y * outWidth + x) * 4;
            var blue = pixels[from] / (Shrink * Shrink);
            var green = pixels[from + 1] / (Shrink * Shrink);
            var red = pixels[from + 2] / (Shrink * Shrink);
            var grey = 0.0722 * blue + 0.7152 * green + 0.2126 * red;
            light += grey;
            result[to] = (byte)Math.Clamp(grey + (blue - grey) * Saturation, 0, 255);
            result[to + 1] = (byte)Math.Clamp(grey + (green - grey) * Saturation, 0, 255);
            result[to + 2] = (byte)Math.Clamp(grey + (red - grey) * Saturation, 0, 255);
            result[to + 3] = 255;
        }
        light /= outWidth * outHeight * 255.0;
        _element.Dispatcher.BeginInvoke(DispatcherPriority.Render, () => Present(result, outWidth, outHeight, light));
    }

    private static void Blur(float[] from, float[] to, int length, int lines, int step, int lineStep)
    {
        for (var line = 0; line < lines; line++)
        for (var channel = 0; channel < 3; channel++)
        {
            var start = line * lineStep + channel;
            var sum = from[start] * Reach;
            for (var i = 0; i <= Reach; i++)
                sum += from[start + Math.Min(i, length - 1) * step];
            for (var i = 0; i < length; i++)
            {
                to[start + i * step] = sum / (2 * Reach + 1);
                sum += from[start + Math.Min(i + Reach + 1, length - 1) * step] - from[start + Math.Max(i - Reach, 0) * step];
            }
        }
    }

    private void Present(byte[] pixels, int width, int height, double light)
    {
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            _show(_bitmap);
        }
        _bitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        var bright = light > (_bright == true ? 0.5 : 0.6);
        if (bright == _bright)
            return;
        _bright = bright;
        _brightChanged(bright);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ImageHeader { public uint Width, Height; public Guid Format; public uint Stride, Offset; public nuint Size; }

    private delegate bool ImageScaling(nint window, nint data, ImageHeader header, nint output, ImageHeader outputHeader, Bounds whole, Bounds clipped, nint dirty);

    [DllImport("Magnification.dll")] private static extern bool MagInitialize();
    [DllImport("Magnification.dll")] private static extern bool MagSetImageScalingCallback(nint window, ImageScaling callback);
    [DllImport("Magnification.dll")] private static extern bool MagSetWindowFilterList(nint window, uint mode, int count, nint[] windows);
    [DllImport("Magnification.dll")] private static extern bool MagSetWindowSource(nint window, Bounds source);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(uint extended, string type, string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Bounds bounds);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}

using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Shengun.App;

internal sealed class ScreenSurface(Image target)
{
    private readonly Lock _gate = new();
    private uint[] _pixels = [];
    private int _width;
    private int _height;
    private bool _pending;
    private WriteableBitmap? _bitmap;

    public event Action<double>? StatusLuminance;

    public void Push(ReadOnlySpan<byte> rgba, int width, int height)
    {
        lock (_gate)
        {
            if (_pixels.Length != width * height) _pixels = new uint[width * height];
            SwapRedAndBlue(MemoryMarshal.Cast<byte, uint>(rgba), _pixels);
            _width = width;
            _height = height;
            if (_pending) return;
            _pending = true;
        }

        target.Dispatcher.BeginInvoke(DispatcherPriority.Render, Present);
    }

    private void Present()
    {
        lock (_gate)
        {
            _pending = false;
            if (_bitmap is null || _bitmap.PixelWidth != _width || _bitmap.PixelHeight != _height)
            {
                _bitmap = new WriteableBitmap(_width, _height, 96, 96, PixelFormats.Bgr32, null);
                target.Source = _bitmap;
            }

            _bitmap.WritePixels(new Int32Rect(0, 0, _width, _height), _pixels, _width * 4, 0);
            StatusLuminance?.Invoke(MeasureStatusLuminance());
        }
    }

    private double MeasureStatusLuminance()
    {
        var total = 0.0;
        var count = 0;
        for (var y = _height / 50; y < _height / 20; y += 3)
        {
            for (var x = _width / 12; x < _width * 11 / 12; x += 3)
            {
                if (x > _width * 3 / 10 && x < _width * 7 / 10) continue;
                var pixel = _pixels[y * _width + x];
                total += 0.299 * ((pixel >> 16) & 0xFF) + 0.587 * ((pixel >> 8) & 0xFF) + 0.114 * (pixel & 0xFF);
                count++;
            }
        }

        return total / count / 255;
    }

    private static void SwapRedAndBlue(ReadOnlySpan<uint> source, Span<uint> destination)
    {
        var green = new Vector<uint>(0xFF00FF00);
        var low = new Vector<uint>(0x000000FF);
        var i = 0;
        for (; i <= source.Length - Vector<uint>.Count; i += Vector<uint>.Count)
        {
            var pixel = new Vector<uint>(source[i..]);
            var swapped = (pixel & green) | ((pixel >>> 16) & low) | ((pixel & low) << 16);
            swapped.CopyTo(destination[i..]);
        }

        for (; i < source.Length; i++)
            destination[i] = (source[i] & 0xFF00FF00) | ((source[i] >> 16) & 0xFF) | ((source[i] & 0xFF) << 16);
    }
}

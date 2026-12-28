using System.IO.MemoryMappedFiles;

namespace Shengun.Core;

public delegate void FrameHandler(ReadOnlySpan<byte> rgba, int width, int height);

internal sealed unsafe class SharedFrame : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "shengun-" + Guid.NewGuid().ToString("N") + ".frame");
    private readonly int _size;
    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte* _pointer;

    public SharedFrame(int width, int height)
    {
        _size = width * height * 4;
        var stream = new FileStream(_path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        stream.SetLength(_size);
        _file = MemoryMappedFile.CreateFromFile(stream, null, _size, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, false);
        _view = _file.CreateViewAccessor(0, _size);
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref _pointer);
    }

    public string Handle => "file:///" + _path.Replace('\\', '/');

    public ReadOnlySpan<byte> Pixels => new(_pointer, _size);

    public void Dispose()
    {
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _file.Dispose();
        try
        {
            File.Delete(_path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

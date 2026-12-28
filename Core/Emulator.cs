using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using Android.Emulation.Control;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Grpc.Net.Client;

namespace Shengun.Core;

public sealed record AccelerationStatus(bool Ready, bool FirmwareEnabled, string Detail);

public sealed class Emulator : IAsyncDisposable
{
    private readonly PhoneStore _store;
    private readonly PhoneSpec _phone;
    private readonly string[] _extraArguments;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Channel<InputEvent> _input = System.Threading.Channels.Channel.CreateUnbounded<InputEvent>(
        new UnboundedChannelOptions { SingleReader = true });

    private Process? _launcher;
    private Process? _machine;
    private GrpcChannel? _channel;
    private EmulatorController.EmulatorControllerClient? _client;
    private Metadata _headers = [];
    private string _serial = "";
    private Task _volume = Task.CompletedTask;
    private string? _volumeBefore;
    private long _volumePressed;
    private long _volumeTouched = -2501;

    public Emulator(PhoneStore store, PhoneSpec phone, params string[] extraArguments)
    {
        _store = store;
        _phone = phone;
        _extraArguments = extraArguments;
    }

    private static readonly TimeSpan BootLimit = TimeSpan.FromMinutes(6);

    public event Action? Exited;

    public static async Task<AccelerationStatus> CheckAccelerationAsync(PhoneStore store)
    {
        using var process = Process.Start(new ProcessStartInfo(EmulatorPath(store), "-accel-check")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync();
        await errors;
        await process.WaitForExitAsync();
        return new AccelerationStatus(process.ExitCode == 0, NativeMethods.IsVirtualizationEnabled(), output.Trim());
    }

    public async Task StartAsync(CancellationToken cancellation)
    {
        _store.Ensure(_phone);
        var avdDirectory = Path.GetFullPath(Path.Combine(_store.PhonesDirectory, _phone.Id + ".avd"));
        var instance = RunningInstance.Find(i => i.AvdDirectory.Equals(avdDirectory, StringComparison.OrdinalIgnoreCase));
        if (instance is null)
        {
            var port = FreePort();
            _launcher = Launch(port);
            while ((instance = RunningInstance.Find(i => i.Port == port)) is null)
            {
                if (_launcher.HasExited)
                    throw new InvalidOperationException("Le moteur Android s'est arrêté au démarrage. Détails : " + LogPath);
                await Task.Delay(200, cancellation);
            }
        }

        _serial = instance.Serial;
        _machine = Process.GetProcessById(instance.ProcessId);
        _machine.EnableRaisingEvents = true;
        _machine.Exited += (_, _) => Exited?.Invoke();

        _headers = new Metadata { { "authorization", "Bearer " + instance.Token } };
        _channel = GrpcChannel.ForAddress("http://127.0.0.1:" + instance.Port, new GrpcChannelOptions
        {
            MaxReceiveMessageSize = 64 * 1024 * 1024,
            ThrowOperationCanceledOnCancellation = true,
        });
        _client = new EmulatorController.EmulatorControllerClient(_channel);
        _ = Task.Run(PumpInputAsync);
    }

    public async Task WaitForBootAsync(CancellationToken cancellation)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < BootLimit)
        {
            try
            {
                var status = await _client!.getStatusAsync(new Empty(), _headers, DateTime.UtcNow.AddSeconds(5), cancellation);
                if (status.Booted)
                {
                    _machine!.PriorityClass = ProcessPriorityClass.AboveNormal;
                    await _client.setMicrophoneStateAsync(new MicrophoneState { RealAudioEnabled = true }, _headers, DateTime.UtcNow.AddSeconds(5), cancellation);
                    return;
                }
            }
            catch (RpcException e) when (e.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
            {
            }

            await Task.Delay(500, cancellation);
        }

        throw new TimeoutException("Android ne répond pas. Détails : " + LogPath);
    }

    public async Task PrepareScreenAsync(CancellationToken cancellation)
    {
        foreach (var command in (string[])
                 [
                     "input keyevent KEYCODE_WAKEUP",
                     "for s in window_animation transition_animation animator_duration; do settings put global ${s}_scale 0.5; done",
                     "cmd overlay enable com.android.internal.emulation.pixel_3_xl",
                     "cmd overlay enable com.android.systemui.emulation.pixel_3_xl"
                 ])
        {
            using var process = Process.Start(Shell(command))!;
            await process.WaitForExitAsync(cancellation);
        }
    }

    public async Task WatchStatusAsync(Action<PhoneStatus> onChange, CancellationToken cancellation)
    {
        var start = Shell(PhoneStatus.WatchScript);
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        using var process = Process.Start(start)!;
        try
        {
            PhoneStatus? last = null;
            var report = new StringBuilder();
            while (await process.StandardOutput.ReadLineAsync(cancellation) is { } line)
            {
                if (line != "#")
                {
                    report.Append(line).Append('\n');
                    continue;
                }

                if (report.Length == 0) continue;
                var status = PhoneStatus.Parse(report.ToString(), _phone.Width);
                report.Clear();
                if (status == last) continue;
                last = status;
                onChange(status);
            }
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    private ProcessStartInfo Shell(string command) => Adb("wait-for-device", "shell", command);

    private ProcessStartInfo Adb(params string[] arguments)
    {
        var start = new ProcessStartInfo(
            Path.Combine(_store.EngineDirectory, "platform-tools", "adb.exe"),
            ["-s", _serial, .. arguments])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.Environment["ANDROID_USER_HOME"] = Path.Combine(_store.PhonesDirectory, ".android");
        return start;
    }

    public async Task StreamScreenAsync(int width, int height, FrameHandler onFrame, CancellationToken cancellation)
    {
        using var shared = new SharedFrame(width, height);
        var request = new ImageFormat
        {
            Format = ImageFormat.Types.ImgFormat.Rgba8888,
            Width = (uint)width,
            Height = (uint)height,
            Transport = new ImageTransport
            {
                Channel = ImageTransport.Types.TransportChannel.Mmap,
                Handle = shared.Handle,
            },
        };

        using var call = _client!.streamScreenshot(request, _headers, cancellationToken: cancellation);
        await foreach (var image in call.ResponseStream.ReadAllAsync(cancellation))
        {
            var frameWidth = (int)image.Format.Width;
            var frameHeight = (int)image.Format.Height;
            if (frameWidth == 0 || frameHeight == 0) continue;
            var pixels = image.Image_.IsEmpty ? shared.Pixels : image.Image_.Span;
            onFrame(pixels[..(frameWidth * frameHeight * 4)], frameWidth, frameHeight);
        }
    }

    public void Touch(double x, double y, bool pressed)
    {
        var touch = new Touch
        {
            X = (int)Math.Clamp(x * _phone.Width, 0, _phone.Width - 1),
            Y = (int)Math.Clamp(y * _phone.Height, 0, _phone.Height - 1),
            Pressure = pressed ? 1024 : 0,
            Expiration = Android.Emulation.Control.Touch.Types.EventExpiration.NeverExpire,
        };
        _input.Writer.TryWrite(new InputEvent { TouchEvent = new TouchEvent { Touches = { touch } } });
    }

    public async Task<byte[]> CaptureAsync()
    {
        var request = new ImageFormat { Format = ImageFormat.Types.ImgFormat.Png };
        var image = await _client!.getScreenshotAsync(request, _headers, DateTime.UtcNow.AddSeconds(10));
        return image.Image_.ToByteArray();
    }

    public async Task RotateAsync(bool landscape)
    {
        using var process = Process.Start(Shell("cmd window user-rotation " + (landscape ? "lock 1" : "free")))!;
        await process.WaitForExitAsync();
    }

    public async Task<string> InstallAsync(string path)
    {
        var start = Adb("install", "-r", path);
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode == 0 ? "" : await output + await error;
    }

    public async Task<string> ToggleVpnAsync(bool restoring = false)
    {
        const string app = "com.wireguard.android";
        const string tile = app + "/.QuickTileService";
        const string up = "ip -o link | grep -q tun0";
        const string press =
            $"cmd statusbar expand-settings; sleep 1; cmd statusbar click-tile {tile}; sleep 1.5; cmd statusbar collapse; ";
        const string open = $"am start -n {app}/.activity.MainActivity >/dev/null; ";
        const string addTile =
            $"settings get secure sysui_qs_tiles | grep -qF {tile} || cmd statusbar add-tile {tile}; ";
        var start = Shell(restoring
            ? $"pm path {app} >/dev/null || exit; {up} && exit; {addTile}{open}sleep 5; " +
              $"t=0; while [ $t -lt 3 ]; do {up} || {{ {press}}}; " +
              $"n=0; while [ $n -lt 20 ] && ! {up}; do sleep 0.5; n=$((n+1)); done; " +
              $"sleep 4; {up} && break; t=$((t+1)); done; " +
              $"cmd statusbar collapse; {up} && input keyevent KEYCODE_BACK"
            : $"if ! pm path {app} >/dev/null; then am start -a android.intent.action.VIEW -d 'market://details?id={app}' >/dev/null; echo missing; exit; fi; " +
              $"{addTile}{up}; off=$?; [ $off = 0 ] || {{ {open}}}; {press}[ $off = 0 ] && exit; " +
              $"n=0; while [ $n -lt 5 ] && ! {up}; do sleep 0.5; n=$((n+1)); done; " +
              $"if {up}; then input keyevent KEYCODE_BACK; " +
              $"elif dumpsys window displays | grep mCurrentFocus | grep -qF {app}/{app}.activity.MainActivity; then echo empty; fi");
        start.RedirectStandardOutput = true;
        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return output.Trim();
    }

    public void ToggleMute() => Tap(164);

    public void Tap(int key) => Process.Start(Shell($"input keyevent {key}"))?.Dispose();

    public async Task DriveGamepadAsync(Func<GamepadState?> read, CancellationToken cancellation)
    {
        while (read() is null) await Task.Delay(2000, cancellation);

        var start = Shell("uinput -");
        start.RedirectStandardInput = true;
        using var process = Process.Start(start)!;
        try
        {
            process.StandardInput.AutoFlush = true;
            await process.StandardInput.WriteLineAsync(GamepadState.Register);
            await Task.Delay(1000, cancellation);
            var last = default(GamepadState);
            while (read() is { } state)
            {
                if (state != last) await process.StandardInput.WriteLineAsync(state.Inject(last));
                last = state;
                await Task.Delay(8, cancellation);
            }
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    public void Key(string key, bool pressed)
    {
        if (key.StartsWith("AudioVolume", StringComparison.Ordinal)) _volume = VolumeAsync(_volume, key, pressed);
        else Send(key, pressed);
    }

    private async Task VolumeAsync(Task previous, string key, bool pressed)
    {
        await previous;
        if (pressed)
        {
            _volumeBefore = System.Environment.TickCount64 - _volumeTouched > 2500 ? await ReadVolumeAsync() : null;
            _volumePressed = System.Environment.TickCount64;
        }
        Send(key, pressed);
        _volumeTouched = System.Environment.TickCount64;
        if (pressed || _volumeBefore is null || _volumeTouched - _volumePressed > 400) return;

        await Task.Delay(500);
        if (await ReadVolumeAsync() != _volumeBefore) return;
        Send(key, true);
        Send(key, false);
    }

    private async Task<string> ReadVolumeAsync()
    {
        var start = Shell("cmd media_session volume --stream 3 --get");
        start.RedirectStandardOutput = true;
        using var process = Process.Start(start)!;
        return await process.StandardOutput.ReadToEndAsync();
    }
    private void Send(string key, bool pressed) =>
        _input.Writer.TryWrite(new InputEvent
        {
            KeyEvent = new KeyboardEvent
            {
                Key = key,
                EventType = pressed
                    ? KeyboardEvent.Types.KeyEventType.Keydown
                    : KeyboardEvent.Types.KeyEventType.Keyup,
            },
        });

    public void Shortcut(string key)
    {
        Key("Control", true);
        Key(key, true);
        Key(key, false);
        Key("Control", false);
    }

    public async Task TypeAsync(string text)
    {
        var strokes = text.Select(Accents.Find).ToArray();
        if (strokes.All(found => found.Length > 0))
        {
            foreach (var stroke in strokes.SelectMany(found => found)) Press(stroke);
            return;
        }

        var kept = await ReadClipboardAsync();
        await PasteAsync(text);
        await Task.Delay(300);
        if (kept.Length > 0) await _client!.setClipboardAsync(new ClipData { Text = kept }, _headers, DateTime.UtcNow.AddSeconds(5));
    }

    public async Task PasteAsync(string text)
    {
        await _client!.setClipboardAsync(new ClipData { Text = text }, _headers, DateTime.UtcNow.AddSeconds(5));
        await Task.Delay(150);
        Shortcut("v");
    }

    public async Task<string> ReadClipboardAsync() =>
        (await _client!.getClipboardAsync(new Empty(), _headers, DateTime.UtcNow.AddSeconds(5))).Text;

    private void Press(Stroke stroke)
    {
        if (stroke.Shift) Code(42, true);
        if (stroke.Alt) Code(56, true);
        Code(stroke.Code, true);
        Code(stroke.Code, false);
        if (stroke.Alt) Code(56, false);
        if (stroke.Shift) Code(42, false);
    }

    private void Code(int code, bool pressed) =>
        _input.Writer.TryWrite(new InputEvent
        {
            KeyEvent = new KeyboardEvent
            {
                CodeType = KeyboardEvent.Types.KeyCodeType.Evdev,
                KeyCode = code,
                EventType = pressed
                    ? KeyboardEvent.Types.KeyEventType.Keydown
                    : KeyboardEvent.Types.KeyEventType.Keyup,
            },
        });

    public async ValueTask DisposeAsync()
    {
        Exited = null;
        _input.Writer.TryComplete();
        if (_client is not null && _machine is { HasExited: false })
        {
            await RestBrowserAsync();
            try
            {
                await _client.setVmStateAsync(
                    new VmRunState { State = VmRunState.Types.RunState.Shutdown },
                    _headers,
                    DateTime.UtcNow.AddSeconds(5));
            }
            catch (RpcException)
            {
            }

            await WaitForExitAsync(_machine, TimeSpan.FromSeconds(40));
        }

        await _lifetime.CancelAsync();
        if (_machine is { HasExited: false }) _machine.Kill(true);
        if (_launcher is { HasExited: false }) _launcher.Kill(true);
        _channel?.Dispose();
    }

    private async Task RestBrowserAsync()
    {
        const string app = "com.android.chrome";
        using var process = Process.Start(Shell(
            $"p=$(pidof {app}) || exit; dumpsys window displays | grep mCurrentFocus | grep -qF {app} && input keyevent KEYCODE_HOME; " +
            $"n=0; while [ $n -lt 10 ] && [ -d /proc/$p ]; do am kill {app}; sleep 0.4; n=$((n+1)); done"))!;
        await WaitForExitAsync(process, TimeSpan.FromSeconds(8));
        if (!process.HasExited) process.Kill();
    }

    private string LogPath => Path.Combine(_store.PhonesDirectory, _phone.Id + ".log");

    private static string EmulatorPath(PhoneStore store) =>
        Path.Combine(store.EngineDirectory, "emulator", "emulator.exe");

    private Process Launch(int port)
    {
        var state = Path.Combine(_store.PhonesDirectory, ".android");
        Directory.CreateDirectory(state);

        var start = new ProcessStartInfo(EmulatorPath(_store))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in (string[])
                 [
                     "-avd", _phone.Id, "-no-window", "-gpu", "host", "-no-boot-anim", "-no-metrics",
                     "-grpc", port.ToString(), "-grpc-use-token", .. _extraArguments,
                 ])
            start.ArgumentList.Add(argument);
        start.Environment["ANDROID_SDK_ROOT"] = _store.EngineDirectory;
        start.Environment["ANDROID_HOME"] = _store.EngineDirectory;
        start.Environment["ANDROID_AVD_HOME"] = _store.PhonesDirectory;
        start.Environment["ANDROID_USER_HOME"] = state;
        start.Environment["ANDROID_EMULATOR_HOME"] = state;

        var log = TextWriter.Synchronized(new StreamWriter(LogPath, false) { AutoFlush = true });
        var process = Process.Start(start)!;
        process.PriorityClass = ProcessPriorityClass.BelowNormal;
        process.OutputDataReceived += (_, e) => log.WriteLine(e.Data);
        process.ErrorDataReceived += (_, e) => log.WriteLine(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private async Task PumpInputAsync()
    {
        while (!_lifetime.IsCancellationRequested)
        {
            try
            {
                using var call = _client!.streamInputEvent(_headers, cancellationToken: _lifetime.Token);
                await foreach (var input in _input.Reader.ReadAllAsync(_lifetime.Token))
                {
                    await call.RequestStream.WriteAsync(input, _lifetime.Token);
                    if (input.KeyEvent is not null) await Task.Delay(10, _lifetime.Token);
                }
                await call.RequestStream.CompleteAsync();
                return;
            }
            catch (Exception e) when (e is RpcException or InvalidOperationException or OperationCanceledException)
            {
                if (_lifetime.IsCancellationRequested) return;
                await Task.Delay(300);
            }
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task WaitForExitAsync(Process process, TimeSpan limit)
    {
        using var timeout = new CancellationTokenSource(limit);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }
}

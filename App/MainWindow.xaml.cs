using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Shape = System.Windows.Shapes.Shape;
using Shengun.Core;

namespace Shengun.App;

public partial class MainWindow
{
    private sealed record Step(string Label, string Value);
    private sealed record PhoneRow(string Id, string Name, string Version, bool Open);

    private const double ScreenCorner = 50;
    private const double ChromeHeight = 28 * 2 + 20;
    private const double WritingSeconds = 2.2;

    private readonly PhoneSpec _phone = App.Phone;
    private readonly PhoneStore _store = App.Store;
    private readonly ScreenSurface _surface;
    private readonly SolidColorBrush _statusInk;
    private readonly RotateTransform _turn = new();
    private readonly RotateTransform _upright = new();
    private readonly SoundPlayer _startSound = new(Application.GetResourceStream(new Uri("Start.wav", UriKind.Relative)).Stream);

    private CancellationTokenSource _session = new();
    private Emulator? _emulator;
    private Func<Task>? _action;
    private bool _statusDark;
    private bool _touching;
    private bool _vpnOn;
    private bool _closing;
    private bool _closed;

    public MainWindow()
    {
        InitializeComponent();
        Title = "Shęngũn · " + _phone.DisplayName;
        _surface = new ScreenSurface(Display);

        Screen.Height = Math.Round(SystemParameters.WorkArea.Height * 0.94 - ChromeHeight);
        Screen.Width = Math.Round(Screen.Height * _phone.Width / _phone.Height);
        Screen.Clip = new RectangleGeometry(new Rect(0, 0, Screen.Width, Screen.Height), ScreenCorner, ScreenCorner);
        Island.Width = Math.Round(Screen.Width * 0.313);
        Island.Height = Math.Round(Screen.Width * 0.092);
        IslandShape.RadiusX = IslandShape.RadiusY = Island.Height / 2;
        Island.Margin = new Thickness(0, Math.Round(Screen.Width * 0.035), 0, 0);
        StatusBar.Height = Island.Height;
        StatusBar.Margin = Island.Margin;
        IslandGap.Width = new GridLength(Island.Width);
        var statusScale = (ScaleTransform)Resources["StatusScale"];
        statusScale.ScaleX = statusScale.ScaleY = Screen.Width / 402;
        _statusInk = (SolidColorBrush)Resources["StatusInk"];
        _surface.StatusLuminance += TintStatusBar;
        Phone.LayoutTransform = _turn;
        Front.LayoutTransform = _upright;

        foreach (var button in new Panel[] { PhoneKeys, LeftKeys, RightKeys }.SelectMany(keys => keys.Children.OfType<Button>()).Where(button => button.Tag is string))
        {
            button.PreviewMouseLeftButtonDown += (_, _) => _emulator?.Key((string)button.Tag, true);
            button.PreviewMouseLeftButtonUp += (_, _) => _emulator?.Key((string)button.Tag, false);
        }

        PhonesCard.Opened += (_, _) => PhonesKey.IsHitTestVisible = false;
        PhonesCard.Closed += (_, _) => PhonesKey.IsHitTestVisible = true;
        ContentRendered += (_, _) => StepAside();
        Loaded += async (_, _) =>
        {
            if (App.Removing)
            {
                await OfferRemovalAsync();
                return;
            }

            if (!Installation.Ready)
            {
                await OfferInstallAsync();
                return;
            }

            _ = new DesktopGlass(ToolGlass, this, image => ToolGlass.Background = new ImageBrush(image), TintTools);
            await PowerOnAsync();
        };
        Closing += OnClosing;
    }

    private void OnMute(object sender, RoutedEventArgs e) => _emulator?.ToggleMute();

    private async Task PowerOnAsync()
    {
        _session = new CancellationTokenSource();
        _vpnOn = false;
        ShowProgress("Le tout premier démarrage prend une à deux minutes.", 12, 40, "Hello");
        _startSound.Play();
        var written = Task.Delay(TimeSpan.FromSeconds(WritingSeconds + 0.4), _session.Token);
        try
        {
            var acceleration = await Emulator.CheckAccelerationAsync(_store);
            if (!acceleration.Ready)
            {
                ExplainAcceleration(acceleration);
                return;
            }

            _emulator = new Emulator(_store, _phone);
            _emulator.Exited += () => Dispatcher.BeginInvoke(OnPhoneExited);
            await _emulator.StartAsync(_session.Token);
            await _emulator.WaitForBootAsync(_session.Token);
            await _emulator.PrepareScreenAsync(_session.Token);
            if (File.Exists(VpnMark)) await _emulator.ToggleVpnAsync(true);

            _ = StreamAsync(_emulator, _session.Token);
            FillProgress(1, 0.4);
            await Task.WhenAll(written, Task.Delay(500, _session.Token));
            Display.Visibility = Visibility.Visible;
            PhoneKeys.IsEnabled = LeftKeys.IsEnabled = RightKeys.IsEnabled = true;
            _ = WatchStatusAsync(_emulator, _session.Token);
            _ = DriveGamepadAsync(_emulator, _session.Token);
            RevealScreen();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) when (!_closing)
        {
            await StopPhoneAsync();
            ShowMessage("Le téléphone n'a pas démarré", e.Message, "Réessayer", PowerOnAsync);
        }
    }

    private Task StreamAsync(Emulator emulator, CancellationToken cancellation)
    {
        var scale = VisualTreeHelper.GetDpi(this);
        var side = (int)Math.Round(Screen.Height * scale.DpiScaleY);
        return KeepRunningAsync(() => emulator.StreamScreenAsync(side, side, _surface.Push, cancellation), cancellation);
    }

    private Task WatchStatusAsync(Emulator emulator, CancellationToken cancellation) =>
        KeepRunningAsync(
            () => emulator.WatchStatusAsync(status => Dispatcher.BeginInvoke(() => ShowStatus(status)), cancellation),
            cancellation);

    private void ShowStatus(PhoneStatus status)
    {
        if (!PhoneKeys.IsEnabled) return;
        FollowRotation(status.Rotation);
        StatusBar.Visibility = status.BarVisible ? Visibility.Visible : Visibility.Hidden;
        Clock.Text = status.Clock;
        Clock.Visibility = status.Locked && !status.ShadeOpen ? Visibility.Hidden : Visibility.Visible;
        Indicators.Visibility = status.ShadeOpen && !status.Locked ? Visibility.Hidden : Visibility.Visible;
        SignalBars.Visibility = status.Airplane ? Visibility.Collapsed : Visibility.Visible;
        for (var i = 0; i < SignalBars.Children.Count; i++) SignalBars.Children[i].Opacity = i < status.Signal ? 1 : 0.3;
        WifiFan.Visibility = status.Wifi ? Visibility.Visible : Visibility.Collapsed;
        BatteryFill.Width = 21 * Math.Max(status.Battery, 8) / 100.0;
        BatteryFill.Fill = status.Battery <= 20 ? Brushes.Red : _statusInk;
        VpnKey.SetResourceReference(ForegroundProperty, status.Vpn ? "Accent" : "ToolInk");
        RememberVpn(status.Vpn);
        CompactIsland(status.ShadeOpen);
    }

    private string VpnMark => Path.Combine(_store.PhonesDirectory, _phone.Id + ".vpn");

    private async void RememberVpn(bool on)
    {
        if (on == _vpnOn) return;
        _vpnOn = on;
        if (on)
        {
            File.WriteAllText(VpnMark, "");
            return;
        }

        var emulator = _emulator;
        await Task.Delay(TimeSpan.FromSeconds(10));
        if (!_vpnOn && !_closing && _emulator == emulator) File.Delete(VpnMark);
    }

    private void CompactIsland(bool compact)
    {
        var lift = new DoubleAnimation(compact ? Screen.Width * -0.022 : 0, TimeSpan.FromMilliseconds(200));
        var scale = new DoubleAnimation(compact ? 0.76 : 1, TimeSpan.FromMilliseconds(200));
        StatusLift.BeginAnimation(TranslateTransform.YProperty, lift);
        IslandLift.BeginAnimation(TranslateTransform.YProperty, lift);
        IslandScale.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
        IslandScale.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
    }

    private void TintStatusBar(double luminance)
    {
        var dark = luminance > (_statusDark ? 0.5 : 0.6);
        if (dark == _statusDark) return;
        _statusDark = dark;
        _statusInk.BeginAnimation(
            SolidColorBrush.ColorProperty,
            new ColorAnimation(dark ? Color.FromRgb(0x12, 0x13, 0x15) : Colors.White, TimeSpan.FromMilliseconds(200)));
    }

    private void TintTools(bool bright)
    {
        Fade("ToolInk", bright ? Color.FromRgb(0x12, 0x13, 0x15) : Colors.White);
        Fade("ToolTint", bright ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x33, 0x14, 0x16, 0x1A));
        Fade("ToolEdge", bright ? Color.FromArgb(0x24, 0x00, 0x00, 0x00) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
        Fade("ToolHover", bright ? Color.FromArgb(0x24, 0x00, 0x00, 0x00) : Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
        Fade("ToolPress", bright ? Color.FromArgb(0x3D, 0x00, 0x00, 0x00) : Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF));

        void Fade(string key, Color color)
        {
            var brush = new SolidColorBrush(((SolidColorBrush)Resources[key]).Color);
            brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(color, TimeSpan.FromMilliseconds(200)));
            Resources[key] = brush;
        }
    }

    private static async Task KeepRunningAsync(Func<Task> work, CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                await Task.Run(work, cancellation);
            }
            catch (Exception) when (cancellation.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                Trace.WriteLine(e);
            }

            await Task.Delay(500);
        }
    }

    private void ExplainAcceleration(AccelerationStatus status)
    {
        if (!status.FirmwareEnabled)
        {
            ShowMessage(
                "Virtualisation désactivée",
                "Android en a besoin pour tourner. Elle s'active une seule fois, dans le BIOS du PC.",
                "Réessayer",
                PowerOnAsync,
                new Step("Redémarre le PC et appuie sur", "Suppr ou F2"),
                new Step("Ouvre les réglages du", "processeur (CPU)"),
                new Step("Processeur AMD : active", "SVM Mode"),
                new Step("Processeur Intel : active", "Intel VT-x"),
                new Step("Enregistre avec", "F10"));
            return;
        }

        ShowMessage(
            "Un composant Windows manque",
            "Shęngũn a besoin de « Plateforme de l'hyperviseur Windows ». Windows va te demander l'autorisation, puis il faudra redémarrer le PC.",
            "Activer",
            EnableHypervisorAsync);
    }

    private async Task EnableHypervisorAsync()
    {
        ShowProgress("Activation…", 40);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "dism.exe"),
                "/online /enable-feature /featurename:HypervisorPlatform /all /norestart /quiet")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            })!;
            await process.WaitForExitAsync();
            if (process.ExitCode is 0 or 3010)
                ShowMessage("Redémarre le PC", "Le composant est activé. Relance Shęngũn après le redémarrage.", "Fermer", CloseAsync);
            else
                ShowMessage("Activation impossible", "Windows a renvoyé l'erreur " + process.ExitCode + ".", "Réessayer", EnableHypervisorAsync);
        }
        catch (Win32Exception)
        {
            ShowMessage("Activation annulée", "Sans ce composant, Android ne peut pas démarrer.", "Activer", EnableHypervisorAsync);
        }
    }

    private async void OnPhoneExited()
    {
        if (_closing || _emulator is null) return;
        await StopPhoneAsync();
        ShowMessage("Téléphone éteint", "", "Allumer", PowerOnAsync);
    }

    private async Task StopPhoneAsync()
    {
        PhoneKeys.IsEnabled = LeftKeys.IsEnabled = RightKeys.IsEnabled = false;
        await _session.CancelAsync();
        var emulator = _emulator;
        _emulator = null;
        if (emulator is not null) await Task.Run(async () => await emulator.DisposeAsync());
    }

    private void ShowProgress(string detail, double seconds, double detailDelay = 0, string? word = null)
    {
        ShowOverlay("", detail, []);
        Progress.Visibility = Visibility.Visible;
        Action.Visibility = Visibility.Collapsed;
        ProgressFill.BeginAnimation(WidthProperty, null);
        FillProgress(0.95, seconds * 2);
        if (word is not null) Write((PathGeometry)Resources[word]);
        if (detailDelay == 0) return;
        Detail.Opacity = 0;
        Detail.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromSeconds(0.6)) { BeginTime = TimeSpan.FromSeconds(detailDelay) });
    }

    private void Write(PathGeometry word)
    {
        Mark.Visibility = Visibility.Collapsed;
        Script.Visibility = Visibility.Visible;
        Writing.Data = word;
        var length = Length(word) / Writing.StrokeThickness + 1;
        Writing.StrokeDashArray = [length, length + 4];
        Writing.BeginAnimation(Shape.StrokeDashOffsetProperty, new DoubleAnimation(length + 2, 0, TimeSpan.FromSeconds(WritingSeconds))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });
        Progress.Opacity = 0;
        Progress.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromSeconds(0.5)) { BeginTime = TimeSpan.FromSeconds(WritingSeconds + 0.4) });
    }

    private static double Length(PathGeometry word)
    {
        var figure = word.GetFlattenedPathGeometry(0.05, ToleranceType.Absolute).Figures[0];
        var points = figure.Segments.SelectMany(segment => segment is PolyLineSegment line ? line.Points.AsEnumerable() : [((LineSegment)segment).Point])
            .Prepend(figure.StartPoint).ToList();
        return points.Zip(points.Skip(1), (from, to) => (to - from).Length).Sum();
    }

    private void FillProgress(double share, double seconds) =>
        ProgressFill.BeginAnimation(WidthProperty, new DoubleAnimation(Progress.Width * share, TimeSpan.FromSeconds(seconds))
        {
            EasingFunction = new ExponentialEase { Exponent = 3 },
        });

    private void RevealScreen()
    {
        var fade = new DoubleAnimation(0, TimeSpan.FromSeconds(0.45));
        fade.Completed += (_, _) =>
        {
            if (Overlay.Opacity == 0) Overlay.Visibility = Visibility.Collapsed;
        };
        Overlay.BeginAnimation(OpacityProperty, fade);
    }

    private void ShowMessage(string headline, string detail, string button, Func<Task> action, params Step[] steps)
    {
        ShowOverlay(headline, detail, steps);
        ProgressFill.BeginAnimation(WidthProperty, null);
        Progress.Visibility = Visibility.Collapsed;
        Action.Content = button;
        Action.Visibility = Visibility.Visible;
        _action = action;
    }

    private void ShowOverlay(string headline, string detail, Step[] steps)
    {
        Overlay.BeginAnimation(OpacityProperty, null);
        Detail.BeginAnimation(OpacityProperty, null);
        Progress.BeginAnimation(OpacityProperty, null);
        Detail.Opacity = Progress.Opacity = 1;
        Mark.Visibility = Visibility.Visible;
        Script.Visibility = Visibility.Collapsed;
        Headline.Text = headline;
        Headline.Visibility = headline.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Detail.Text = detail;
        Detail.Visibility = detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Steps.ItemsSource = steps;
        StepCard.Visibility = steps.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        LicenseCard.Visibility = Visibility.Collapsed;
        Display.Visibility = StatusBar.Visibility = Visibility.Hidden;
        FollowRotation(0);
        CompactIsland(false);
        Overlay.Visibility = Visibility.Visible;
    }

    private async void OnAction(object sender, RoutedEventArgs e)
    {
        if (_action is not null) await _action();
    }

    private void OnTouchDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _touching = Display.CaptureMouse();
        SendTouch(e, true);
    }

    private void OnTouchMove(object sender, MouseEventArgs e)
    {
        if (_touching) SendTouch(e, true);
    }

    private void OnTouchUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Display.ReleaseMouseCapture();
    }

    private void OnTouchLost(object sender, MouseEventArgs e)
    {
        if (!_touching) return;
        _touching = false;
        SendTouch(e, false);
    }

    private void SendTouch(MouseEventArgs e, bool pressed)
    {
        var position = e.GetPosition(Screen);
        _emulator?.Touch(position.X / Screen.ActualWidth, position.Y / Screen.ActualHeight, pressed);
    }

    private void FollowRotation(int rotation)
    {
        var angle = rotation == 270 ? 90 : -rotation;
        if (_turn.Angle == angle) return;
        var center = new Point(Left + ActualWidth / 2, Top + ActualHeight / 2);
        _turn.Angle = angle;
        _upright.Angle = -angle;
        UpdateLayout();
        Left = KeepInside(center.X, ActualWidth, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenWidth);
        Top = KeepInside(center.Y, ActualHeight, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenHeight);
    }

    private static double KeepInside(double center, double size, double start, double length) =>
        Math.Max(start, Math.Min(center - size / 2, start + length - size));

    private async void OnRotate(object sender, RoutedEventArgs e)
    {
        if (_emulator is not { } emulator) return;
        var button = (UIElement)sender;
        var start = _turn.Angle;
        button.IsHitTestVisible = false;
        await emulator.RotateAsync(start == 0);
        for (var i = 0; i < 20 && _turn.Angle == start; i++) await Task.Delay(100);
        button.IsHitTestVisible = true;
        if (_turn.Angle != start || _emulator != emulator) return;
        ShowToast("Cet écran ne pivote pas");
        if (start == 0) await emulator.RotateAsync(false);
    }

    private async void OnCapture(object sender, RoutedEventArgs e)
    {
        try
        {
            var frame = BitmapFrame.Create(new MemoryStream(await _emulator!.CaptureAsync()), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var image = new PngBitmapEncoder { Frames = { BitmapFrame.Create(new TransformedBitmap(frame, new RotateTransform(_turn.Angle))) } };
            var folder = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Shengun"));
            await using var file = File.Create(Path.Combine(folder.FullName, $"Capture {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png"));
            image.Save(file);
            ShowToast("Capture enregistrée dans Images");
        }
        catch (Exception) when (!_closing)
        {
            ShowToast("Capture impossible");
        }
    }

    private async void OnVpn(object sender, RoutedEventArgs e)
    {
        if (_emulator is not { } emulator) return;
        VpnKey.IsHitTestVisible = false;
        var result = await emulator.ToggleVpnAsync();
        VpnKey.IsHitTestVisible = true;
        if (result == "missing") ShowToast("Installe WireGuard pour utiliser le VPN");
        if (result == "empty") ShowToast("Ajoute ton fichier VPN avec le +");
    }

    private void OnPhones(object sender, RoutedEventArgs e)
    {
        PhoneRows.ItemsSource = _store.List().Select(phone => new PhoneRow(phone.Id, phone.DisplayName, phone.Version, App.IsOpen(phone.Id)));
        PhonesCard.IsOpen = true;
    }

    private void OnPickPhone(object sender, RoutedEventArgs e)
    {
        PhonesCard.IsOpen = false;
        var id = ((PhoneRow)((Button)sender).DataContext).Id;
        if (id != _phone.Id) App.Open(id);
    }

    private void OnNewPhone(object sender, RoutedEventArgs e)
    {
        PhonesCard.IsOpen = false;
        if (new DriveInfo(Path.GetPathRoot(_store.PhonesDirectory)!).AvailableFreeSpace < 12L << 30)
        {
            ShowToast("Il faut 12 Go libres pour un nouveau téléphone");
            return;
        }

        App.Open(_store.Create().Id);
    }

    private void StepAside()
    {
        var others = _store.List().Count(phone => phone.Id != _phone.Id && App.IsOpen(phone.Id));
        var side = others % 2 == 0 ? -1 : 1;
        var area = SystemParameters.WorkArea;
        Left = Math.Clamp(Left + side * ((others + 1) / 2) * ActualWidth, area.Left, Math.Max(area.Left, area.Right - ActualWidth));
    }

    public void ComeForward()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    private void OnFileOver(object sender, DragEventArgs e)
    {
        var accepted = PhoneKeys.IsEnabled && DroppedApps(e).Length > 0;
        e.Effects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        DropHint.Visibility = accepted ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFileLeave(object sender, DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;

    private async void OnFileDrop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        foreach (var path in DroppedApps(e))
        {
            if (_emulator is null) return;
            ShowToast($"Installation de {Path.GetFileNameWithoutExtension(path)}…", true);
            var failure = await _emulator.InstallAsync(path);
            ShowToast(failure.Length == 0 ? "Application installée" : ExplainInstall(failure));
        }
    }

    private static string[] DroppedApps(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? [.. files.Where(file => file.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))]
            : [];

    private static string ExplainInstall(string failure) => failure switch
    {
        _ when failure.Contains("NO_MATCHING_ABIS") => "Appli incompatible avec ce téléphone",
        _ when failure.Contains("OLDER_SDK") => "Appli faite pour un Android plus récent",
        _ when failure.Contains("VERSION_DOWNGRADE") => "Une version plus récente est déjà installée",
        _ when failure.Contains("UPDATE_INCOMPATIBLE") => "Désinstalle d'abord l'ancienne version",
        _ when failure.Contains("INSUFFICIENT_STORAGE") => "Plus assez de place sur le téléphone",
        _ when failure.Contains("MISSING_SPLIT") => "Fichier incomplet, il manque une partie de l'appli",
        _ => "Installation impossible, fichier refusé",
    };

    private void ShowToast(string text, bool stay = false)
    {
        ToastText.Text = text;
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, TimeSpan.FromSeconds(0.2)));
        if (!stay)
        {
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, TimeSpan.FromSeconds(2.8)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, TimeSpan.FromSeconds(3.2)));
        }

        Toast.BeginAnimation(OpacityProperty, fade);
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private Task CloseAsync()
    {
        Close();
        return Task.CompletedTask;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closed) return;
        if (_emulator is null)
        {
            _closing = true;
            return;
        }

        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        ShowProgress("", 6, word: "Bye");
        Progress.Visibility = Visibility.Collapsed;
        await Task.WhenAll(StopPhoneAsync(), Task.Delay(TimeSpan.FromSeconds(WritingSeconds + 0.2)));
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromSeconds(0.3)));
        await Task.Delay(320);
        _closed = true;
        Close();
    }
}

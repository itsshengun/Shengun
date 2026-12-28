using System.Diagnostics;
using System.Windows;
using Shengun.Core;

namespace Shengun.App;

public partial class App
{
    private EventWaitHandle? _bell;

    public static PhoneStore Store { get; } = new(Installation.Root);
    public static PhoneSpec Phone { get; private set; } = null!;
    public static bool Removing { get; private set; }

    public static bool IsOpen(string id)
    {
        if (!EventWaitHandle.TryOpenExisting(BellName(id), out var bell)) return false;
        bell.Dispose();
        return true;
    }

    public static void Open(string id) => Process.Start(Environment.ProcessPath!, id).Dispose();

    protected override void OnStartup(StartupEventArgs e)
    {
        Removing = Installation.Removable && e.Args.FirstOrDefault() == "uninstall";
        if (!Removing && Installation.HandOver()) Environment.Exit(0);

        Phone = Store.Find(e.Args.FirstOrDefault());
        _bell = new EventWaitHandle(
            false, EventResetMode.AutoReset, BellName(Removing || !Installation.Ready ? "setup" : Phone.Id), out var alone);
        if (!alone)
        {
            _bell.Set();
            Environment.Exit(0);
        }

        ThreadPool.RegisterWaitForSingleObject(
            _bell, (_, _) => Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.ComeForward()), null, -1, false);
        base.OnStartup(e);
    }

    private static string BellName(string id) => $"Shengun.{Installation.Root.ToLowerInvariant().Replace('\\', '/')}.{id}";
}

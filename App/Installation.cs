using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using Shengun.Core;

namespace Shengun.App;

public static class Installation
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Shengun";
    private const string ShortcutName = "Shęngũn.lnk";

    public static string Folder { get; } = ChooseFolder();
    public static string Root { get; } = FindRoot() ?? Folder;
    public static bool Ready => HasEngine(Root);
    public static bool Removable => Root == Folder;

    private static string Program => Path.Combine(Folder, "Shengun.exe");
    private static bool Outside => !string.Equals(Environment.ProcessPath, Program, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> Shortcuts =>
        new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs }
            .Select(place => Path.Combine(Environment.GetFolderPath(place), ShortcutName));

    public static bool HandOver()
    {
        if (!Removable || !Ready || !Outside) return false;
        try
        {
            CopyProgram();
        }
        catch (IOException) when (File.Exists(Program))
        {
        }

        Start();
        return true;
    }

    public static void Register()
    {
        if (Outside) CopyProgram();
        foreach (var shortcut in Shortcuts.Where(shortcut => Target(shortcut) is not { } target || IsOwn(target) || !File.Exists(target)))
            WriteShortcut(shortcut);

        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "Shęngũn");
        key.SetValue("DisplayIcon", Program);
        key.SetValue("DisplayVersion", typeof(Installation).Assembly.GetName().Version!.ToString(3));
        key.SetValue("Publisher", "Shęngũn");
        key.SetValue("InstallLocation", Folder);
        key.SetValue("UninstallString", $"\"{Program}\" uninstall");
        key.SetValue("EstimatedSize", 4_600_000, RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    public static void Start() => Process.Start(new ProcessStartInfo(Program) { WorkingDirectory = Folder })!.Dispose();

    public static void Remove(PhoneStore store)
    {
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (!RunsFrom(process, store.EngineDirectory)) continue;
                process.Kill();
                process.WaitForExit(5000);
            }
        }

        Folders.Delete(store.PhonesDirectory);
        Folders.Delete(store.EngineDirectory);
        foreach (var shortcut in Shortcuts.Where(shortcut => Target(shortcut) is { } target && IsOwn(target))) File.Delete(shortcut);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c \"ping -n 4 127.0.0.1 >nul & del /q \"{Program}\" & rd \"{Folder}\"\"")
        {
            CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory,
        })!.Dispose();
    }

    private static void CopyProgram()
    {
        Directory.CreateDirectory(Folder);
        using var source = File.OpenRead(Environment.ProcessPath!);
        using var copy = File.Create(Program);
        source.CopyTo(copy);
    }

    private static bool RunsFrom(Process process, string folder)
    {
        try
        {
            return process.MainModule?.FileName.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase) == true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool IsOwn(string target) => string.Equals(target, Program, StringComparison.OrdinalIgnoreCase);

    private static string? Target(string shortcut)
    {
        if (!File.Exists(shortcut)) return null;
        var plain = Path.Combine(Folder, "lien.lnk");
        File.Copy(shortcut, plain, true);
        try
        {
            return OpenShortcut(plain).TargetPath;
        }
        finally
        {
            File.Delete(plain);
        }
    }

    private static void WriteShortcut(string shortcut)
    {
        var plain = Path.Combine(Folder, "lien.lnk");
        var link = OpenShortcut(plain);
        link.TargetPath = Program;
        link.WorkingDirectory = Folder;
        link.Save();
        File.Move(plain, shortcut, true);
    }

    private static dynamic OpenShortcut(string path)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        return shell.CreateShortcut(path);
    }

    private static string ChooseFolder()
    {
        var folder = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA")!, "Programs", "Shengun");
        return folder.All(char.IsAscii) ? folder : Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "Shengun");
    }

    private static string? FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !HasEngine(directory.FullName)) directory = directory.Parent;
        return directory?.FullName.TrimEnd('\\');
    }

    private static bool HasEngine(string root) => Directory.Exists(Path.Combine(root, "Engine", "emulator"));
}

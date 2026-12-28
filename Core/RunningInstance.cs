using System.Diagnostics;

namespace Shengun.Core;

internal sealed record RunningInstance(int ProcessId, int Port, string Token, string AvdDirectory, string Serial)
{
    private static readonly string Discovery = Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA")!, "Temp", "avd", "running");

    public static RunningInstance? Find(Func<RunningInstance, bool> match) =>
        Directory.Exists(Discovery)
            ? Directory.EnumerateFiles(Discovery, "pid_*.ini").Select(Read).FirstOrDefault(i => i is not null && match(i))
            : null;

    private static RunningInstance? Read(string path)
    {
        try
        {
            var name = Path.GetFileNameWithoutExtension(path).Split('_');
            using var process = Process.GetProcessById(int.Parse(name[1]));
            if (!process.ProcessName.StartsWith("qemu-system", StringComparison.OrdinalIgnoreCase)) return null;

            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            var values = reader.ReadToEnd()
                .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split('=', 2))
                .Where(pair => pair.Length == 2)
                .ToDictionary(pair => pair[0], pair => pair[1]);
            return new RunningInstance(process.Id, int.Parse(values["grpc.port"]), values["grpc.token"], Path.GetFullPath(values["avd.dir"]), "emulator-" + values["port.serial"]);
        }
        catch (Exception e) when (e is IOException or ArgumentException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }
}

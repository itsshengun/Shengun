using System.Globalization;
using System.Text;

namespace Shengun.Core;

public sealed record PhoneSpec(string Id, string DisplayName, int Width, int Height, int Density, int RamMb, int Cores, string Android)
{
    public string Version => "Android " + ((int)double.Parse(Android["android-".Length..], CultureInfo.InvariantCulture) - 20);
}

public sealed class PhoneStore(string root)
{
    public string EngineDirectory { get; } = Path.Combine(root, "Engine");
    public string PhonesDirectory { get; } = Path.Combine(root, "Phones");

    public IReadOnlyList<PhoneSpec> List() =>
        [.. (Directory.Exists(PhonesDirectory) ? new DirectoryInfo(PhonesDirectory).GetDirectories("*.avd") : [])
            .Select(directory => Path.Combine(directory.FullName, "config.ini"))
            .Where(File.Exists)
            .Select(Read)
            .OrderBy(phone => phone.DisplayName.Length)
            .ThenBy(phone => phone.DisplayName, StringComparer.Ordinal)];

    public PhoneSpec Find(string? id) =>
        List().FirstOrDefault(phone => phone.Id == id) ?? Default("shengun-android14", 1);

    public PhoneSpec Create()
    {
        var number = 2;
        while (Directory.Exists(Path.Combine(PhonesDirectory, $"shengun-{number}.avd"))) number++;
        var phone = Default($"shengun-{number}", number);
        Ensure(phone);
        return phone;
    }

    public void Ensure(PhoneSpec phone)
    {
        var avdDirectory = Path.Combine(PhonesDirectory, phone.Id + ".avd");
        var configPath = Path.Combine(avdDirectory, "config.ini");
        Directory.CreateDirectory(avdDirectory);

        Write(Path.Combine(PhonesDirectory, phone.Id + ".ini"),
        [
            "avd.ini.encoding=UTF-8",
            "path=" + avdDirectory,
            "target=" + phone.Android,
        ]);

        if (File.Exists(configPath)) return;

        Write(configPath,
        [
            "avd.ini.encoding=UTF-8",
            "AvdId=" + phone.Id,
            "avd.ini.displayname=" + phone.DisplayName,
            "PlayStore.enabled=true",
            "abi.type=x86_64",
            "hw.cpu.arch=x86_64",
            "hw.cpu.ncore=" + phone.Cores,
            "hw.ramSize=" + phone.RamMb,
            "vm.heapSize=512",
            "disk.dataPartition.size=16G",
            "hw.lcd.width=" + phone.Width,
            "hw.lcd.height=" + phone.Height,
            "hw.lcd.density=" + phone.Density,
            "hw.initialOrientation=portrait",
            "hw.gpu.enabled=yes",
            "hw.gpu.mode=host",
            "hw.keyboard=yes",
            "hw.mainKeys=no",
            "hw.audioInput=yes",
            "hw.audioOutput=yes",
            "hw.camera.back=virtualscene",
            "hw.camera.front=emulated",
            "hw.accelerometer=yes",
            "hw.sensors.orientation=yes",
            "hw.battery=yes",
            "hw.sdCard=no",
            "image.sysdir.1=system-images\\" + phone.Android + "\\google_apis_playstore\\x86_64\\",
            "tag.id=google_apis_playstore",
            "tag.display=Google Play",
        ]);
    }

    private static PhoneSpec Default(string id, int number) =>
        new(id, $"Téléphone {number}", 1080, 2400, 420, 4096, 4, "android-34");

    private static PhoneSpec Read(string configPath)
    {
        var values = File.ReadLines(configPath)
            .Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries))
            .Where(pair => pair.Length == 2)
            .ToDictionary(pair => pair[0], pair => pair[1]);
        return new PhoneSpec(
            values["AvdId"],
            values["avd.ini.displayname"],
            int.Parse(values["hw.lcd.width"]),
            int.Parse(values["hw.lcd.height"]),
            int.Parse(values["hw.lcd.density"]),
            int.Parse(values["hw.ramSize"]),
            int.Parse(values["hw.cpu.ncore"]),
            values["image.sysdir.1"].Split('\\', '/')[1]);
    }

    private static void Write(string path, string[] lines) =>
        File.WriteAllLines(path, lines, new UTF8Encoding(false));
}

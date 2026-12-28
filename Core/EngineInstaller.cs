using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Shengun.Core;

public sealed record InstallProgress(string Stage, double Share);

public sealed partial class EngineInstaller(PhoneStore store) : IDisposable
{
    private sealed record Package(string Name, string Url, long Size, string Sha1, string Folder, string Target)
    {
        public double Weight => Size * (1 + UnpackWeight);
    }

    public const long DiskNeeded = 15_000_000_000;

    private const double UnpackWeight = 0.3;
    private const int Attempts = 6;
    private const string Repository = "https://dl.google.com/android/repository/";

    private static readonly Package[] Packages =
    [
        new("Android 14", Repository + "sys-img/google_apis_playstore/x86_64-34_r14.zip", 1510752654,
            "01d32617fd1937e540faf8731d70cf50e35af854", "x86_64", @"system-images\android-34\google_apis_playstore\x86_64"),
        new("les outils", Repository + "platform-tools_r37.0.3-win.zip", 8188601,
            "7fea85bc18d0480bc81d3603952d666f49496e5a", "platform-tools", "platform-tools"),
        new("le moteur", Repository + "emulator-windows_x64-16970787.zip", 456613348,
            "7599293267e61ce67423f87848ff8219da09258b", "emulator", "emulator"),
    ];

    private readonly HttpClient _web = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly string _downloads = Path.Combine(store.EngineDirectory, "_downloads");

    public async Task<string> ReadLicenseAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var catalog = await _web.GetStringAsync(Repository + "repository2-3.xml", limit.Token);
        var license = LicenseText().Match(catalog);
        if (!license.Success) throw new InvalidDataException("Google n'a pas renvoyé sa licence.");
        return WebUtility.HtmlDecode(license.Groups[1].Value).Trim();
    }

    public async Task InstallAsync(IProgress<InstallProgress> progress)
    {
        Directory.CreateDirectory(_downloads);
        Directory.CreateDirectory(Path.Combine(store.EngineDirectory, "platforms"));

        var total = Packages.Sum(package => package.Weight);
        var done = 0.0;
        foreach (var package in Packages)
        {
            var target = Path.Combine(store.EngineDirectory, package.Target);
            if (!Directory.Exists(target))
            {
                var archive = Path.Combine(_downloads, Path.GetFileName(package.Url));
                var before = done;
                await FetchAsync(package, archive, received => progress.Report(new InstallProgress(
                    $"Téléchargement : {package.Name}\n{Megabytes(received)} sur {Megabytes(package.Size)} Mo", (before + received) / total)));
                progress.Report(new InstallProgress($"Installation : {package.Name}", (before + package.Size) / total));
                await Task.Run(() => Unpack(package, archive, target));
            }

            done += package.Weight;
        }

        Folders.Delete(_downloads);
    }

    public void Dispose() => _web.Dispose();

    private async Task FetchAsync(Package package, string archive, Action<long> received)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await ResumeAsync(package, archive, received);
                break;
            }
            catch (Exception e) when (attempt < Attempts && e is HttpRequestException or IOException or OperationCanceledException)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2));
            }
        }

        await using (var file = File.OpenRead(archive))
        {
            if (Convert.ToHexStringLower(await SHA1.HashDataAsync(file)) == package.Sha1) return;
        }

        File.Delete(archive);
        throw new InvalidDataException("Le fichier reçu est abîmé. Réessaie pour le retélécharger.");
    }

    private async Task ResumeAsync(Package package, string archive, Action<long> received)
    {
        await using var file = new FileStream(archive, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        if (file.Length > package.Size) file.SetLength(0);
        file.Seek(0, SeekOrigin.End);
        if (file.Length == package.Size) return;

        using var idle = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, package.Url);
        request.Headers.Range = new RangeHeaderValue(file.Length, null);
        using var response = await _web.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.PartialContent) file.SetLength(0);

        await using var body = await response.Content.ReadAsStreamAsync(idle.Token);
        var buffer = new byte[1 << 20];
        var shown = Environment.TickCount64;
        while (file.Length < package.Size)
        {
            idle.CancelAfter(TimeSpan.FromSeconds(30));
            var count = await body.ReadAsync(buffer, idle.Token);
            if (count == 0) throw new IOException("Connexion coupée.");
            await file.WriteAsync(buffer.AsMemory(0, count));
            if (Environment.TickCount64 - shown < 200) continue;
            shown = Environment.TickCount64;
            received(file.Length);
        }
    }

    private void Unpack(Package package, string archive, string target)
    {
        var temporary = Path.Combine(_downloads, package.Folder);
        Folders.Delete(temporary);
        ZipFile.ExtractToDirectory(archive, temporary);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Folders.Retry(() => Directory.Move(Path.Combine(temporary, package.Folder), target));
        File.Delete(archive);
    }

    private static string Megabytes(long bytes) => (bytes / 1_000_000).ToString("N0");

    [GeneratedRegex("""<license id="android-sdk-license"[^>]*>(.*?)</license>""", RegexOptions.Singleline)]
    private static partial Regex LicenseText();
}

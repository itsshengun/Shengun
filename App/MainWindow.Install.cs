using System.IO;
using System.Net.Http;
using System.Windows;
using Shengun.Core;

namespace Shengun.App;

public partial class MainWindow
{
    private async Task OfferInstallAsync()
    {
        Title = "Installer Shęngũn";
        ShowSetup("Préparation…");
        using var installer = new EngineInstaller(_store);
        try
        {
            LicenseText.Text = await installer.ReadLicenseAsync();
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or InvalidDataException)
        {
            ShowMessage("Pas de connexion", "Internet est nécessaire pour installer Android.", "Réessayer", OfferInstallAsync);
            return;
        }

        ShowMessage(
            "Installer Shęngũn",
            "2 Go à télécharger chez Google, 15 Go libres sur le disque. En continuant, tu acceptes sa licence.",
            "Accepter et installer",
            InstallAsync);
        LicenseCard.MaxHeight = Screen.Height * 0.24;
        LicenseCard.Visibility = Visibility.Visible;
    }

    private async Task InstallAsync()
    {
        var free = new DriveInfo(Installation.Folder).AvailableFreeSpace;
        if (free < EngineInstaller.DiskNeeded)
        {
            ShowMessage("Pas assez de place", $"Il faut 15 Go libres sur le disque, il en reste {free / 1_000_000_000}.", "Réessayer", InstallAsync);
            return;
        }

        ShowSetup("Préparation…");
        using var installer = new EngineInstaller(_store);
        try
        {
            await installer.InstallAsync(new Progress<InstallProgress>(progress =>
            {
                Detail.Text = progress.Stage;
                FillProgress(progress.Share, 0.4);
            }));
            await Task.Run(Installation.Register);
            Installation.Start();
            Close();
        }
        catch (Exception e)
        {
            ShowMessage("Installation interrompue", Explain(e), "Réessayer", InstallAsync);
        }
    }

    private Task OfferRemovalAsync()
    {
        Title = "Désinstaller Shęngũn";
        ShowMessage(
            "Désinstaller Shęngũn",
            "Les téléphones et tout ce qu'ils contiennent seront effacés définitivement.",
            "Désinstaller",
            RemoveAsync);
        return Task.CompletedTask;
    }

    private async Task RemoveAsync()
    {
        if (_store.List().Any(phone => App.IsOpen(phone.Id)))
        {
            ShowMessage("Un téléphone est encore ouvert", "Ferme-le, puis réessaie.", "Réessayer", RemoveAsync);
            return;
        }

        ShowSetup("Désinstallation…");
        FillProgress(0.95, 8);
        try
        {
            await Task.Run(() => Installation.Remove(_store));
            ShowMessage("Shęngũn est désinstallé", "", "Fermer", CloseAsync);
        }
        catch (Exception e)
        {
            ShowMessage("Désinstallation interrompue", e.Message, "Réessayer", RemoveAsync);
        }
    }

    private void ShowSetup(string detail)
    {
        ToolGlass.Visibility = Visibility.Collapsed;
        ShowProgress(detail, 1);
        ProgressFill.BeginAnimation(WidthProperty, null);
    }

    private static string Explain(Exception e) => e is HttpRequestException or OperationCanceledException or IOException
        ? "Connexion ou disque indisponible. Le téléchargement reprendra où il s'est arrêté."
        : e.Message;
}

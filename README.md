# Shęngũn

Émulateur de téléphone Android pour Windows, avec play Store. Projet d'étude.

## Technologies

![C#](https://img.shields.io/badge/C%23-512BD4?style=flat)
![.NET 10](https://img.shields.io/badge/.NET_10-512BD4?style=flat&logo=dotnet&logoColor=white)
![WPF](https://img.shields.io/badge/WPF-0078D4?style=flat)
![gRPC](https://img.shields.io/badge/gRPC-244C5A?style=flat)
![Android](https://img.shields.io/badge/Android-3DDC84?style=flat&logo=android&logoColor=white)

## Fonctions

- Plusieurs téléphones, ouverts en même temps
- Installation d'un APK en le glissant sur l'écran
- Clavier, manette et micro du PC
- Rotation, capture d'écran, volume et VPN depuis la barre latérale

## Installation

Télécharger `Shengun.exe` depuis la page [Releases](../../releases/latest) et le lancer.

Au premier démarrage, l'application télécharge Android chez Google (2 Go).

- Windows 10 ou 11, 64 bits
- Virtualisation activée dans le BIOS
- 15 Go libres

Le fichier n'est pas signé, Windows peut afficher un avertissement : « Informations complémentaires », puis « Exécuter quand même ».

## Développement

Il faut le [SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet run --project App
```

## Build

```bash
dotnet publish App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

## Structure

```
App/    fenêtre, barre latérale, installation
Core/   moteur Android, image, tactile, manette
```

Le moteur est l'[émulateur Android](https://developer.android.com/studio/run/emulator) de Google. Il n'est pas inclus dans ce dépôt.

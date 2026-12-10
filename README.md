# TNLauncher

**Fast, keyboard-first application launcher for Windows — Lanceur d'applications rapide pour Windows, piloté au clavier.**

[English](#english) · [Français](#français) · [Download / Télécharger](https://github.com/technapa/TNLaunch/releases/latest)

![TNLauncher](docs/images/screenshot.png)

---

## English

Press **Alt + Space** anywhere, type a few letters, press **Enter**: your app starts and the launcher gets out of the way. TNLauncher indexes every application on your PC, remembers what you use, and lets you pin, rename and customize entries. It follows the **TN v2 "TN Bibliothèque"** design of the TechNapa suite.

### Features

- **Global hotkey**: show or hide the launcher from any window with **Alt + Space**. Other presets: Ctrl + Space, Alt + Q, Alt + R, Ctrl + Shift + Space.
- **Instant search** by name or by alias, with a category filter: TechNapa, CAD & 3D Maker, Development, Web & Communication, System, Custom, Application.
- **Automatic catalog**: Start menu (current user and all users), desktop, Windows recent shortcuts, running desktop apps and the TechNapa suite installed in `C:\App`. Re-index at any time.
- **Sidebar views**: Recently launched, Pinned, TechNapa suite, Custom, All applications.
- **History and favorites**: pin your favorite apps and keep the last 10, 15, 25 or 50 launched apps.
- **Customize any entry**: display name, quick aliases (e.g. `ob`, `slicer`, `3d`), target (.exe, script, folder or URL), command-line arguments, category, "always run as administrator".
- **Custom entries**: add your own scripts, folders or web links.
- **Run as administrator** on demand, or open the app's folder in Explorer.
- **Tray resident**: hides after a launch or when you click outside (both optional), and can start with Windows.
- **TN v2 design**: white top bar with logo tile and segmented control, contrast banner, navigation sidebar, grey canvas with rounded white cards. Accent and banner colors can be changed in Settings. Light theme by default, dark theme available.
- **Remembers its window**: size and position are restored on every launch.

### Keyboard shortcuts

| Shortcut | Action |
|---|---|
| Alt + Space | Show / hide the launcher |
| ↑ ↓ · Page Up / Page Down | Move through the list |
| Enter | Launch the selected app |
| Ctrl + Shift + Enter | Launch as administrator |
| Alt + 1 … Alt + 9 | Launch the 1st … 9th app of the list |
| Tab (in the search box) | Switch view |
| Ctrl + P | Pin / unpin |
| Ctrl + E | Open the app's folder in Explorer |
| Ctrl + N | New custom entry |
| F2 | Rename / customize the selected app |
| Delete (empty search) or Ctrl + Delete | Remove from recent apps |
| Esc | Clear the search, then hide to the tray |

### Installation

1. Install the [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) if needed.
2. Download `TNLauncher-v<version>-win-x64.zip` from the [latest release](https://github.com/technapa/TNLaunch/releases/latest) and extract it, for example to `C:\App\TNLauncher`.
   To check the download, compare `(Get-FileHash .\TNLauncher-v<version>-win-x64.zip -Algorithm SHA256).Hash` in PowerShell with the fingerprint in the release notes (or the `.sha256` file attached to the release).
3. Run `TNLauncher.exe`, then press **Alt + Space**.

Settings, pins and history are stored in `%APPDATA%\TNLauncher\config.json`.

**Privacy**: to fill the "Recently launched" view, TNLauncher records on this PC only the apps you launch and, by default, the apps you bring to the foreground (name, path, time). Nothing is sent anywhere. You can turn off foreground tracking in the Settings and clear the history at any time.

**Requirements**: Windows 10 / 11 x64, .NET 10 Desktop Runtime.

### Build from source

```powershell
dotnet publish TNLauncher.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o C:\App\TNLauncher
```

Stack: C# / WPF on .NET 10, Win32 interop for the global hotkey and the tray icon.

---

## Français

Appuyez sur **Alt + Espace** n'importe où, tapez quelques lettres, validez avec **Entrée** : l'application démarre et le lanceur s'efface. TNLauncher indexe toutes les applications du PC, retient celles que vous utilisez et permet de les épingler, de les renommer et de les personnaliser. Il suit la **charte TN v2 « TN Bibliothèque »** de la suite TechNapa.

### Fonctionnalités

- **Raccourci global** : afficher ou masquer le lanceur depuis n'importe quelle fenêtre avec **Alt + Espace**. Autres choix : Ctrl + Espace, Alt + Q, Alt + R, Ctrl + Maj + Espace.
- **Recherche instantanée** par nom ou par alias, avec filtre par catégorie : TechNapa, CAO & Maker 3D, Développement, Web & Communication, Système, Personnalisé, Application.
- **Catalogue automatique** : menu Démarrer (utilisateur et tous les utilisateurs), Bureau, raccourcis récents de Windows, applications ouvertes et suite TechNapa installée dans `C:\App`. Réindexation à tout moment.
- **Vues de la barre latérale** : Dernières lancées, Épinglées, Suite TechNapa, Personnalisées, Toutes les applications.
- **Historique et favoris** : épinglez vos applications préférées et gardez les 10, 15, 25 ou 50 dernières lancées.
- **Personnalisation de chaque entrée** : nom affiché, alias rapides (ex. `ob`, `slicer`, `3d`), cible (.exe, script, dossier ou URL), arguments de ligne de commande, catégorie, « toujours exécuter en tant qu'administrateur ».
- **Entrées personnalisées** : ajoutez vos propres scripts, dossiers ou liens web.
- **Lancement en administrateur** à la demande, ou ouverture du dossier de l'application dans l'Explorateur.
- **Résident dans la zone de notification** : se masque après un lancement ou lors d'un clic en dehors (options), et peut démarrer avec Windows.
- **Charte TN v2** : barre supérieure blanche avec tuile logo et contrôle segmenté, bandeau de contraste, barre latérale de navigation, canevas gris à cartes blanches arrondies. Couleurs d'accent et de bandeau réglables dans les Paramètres. Thème clair par défaut, thème sombre disponible.
- **Fenêtre mémorisée** : taille et position restaurées à chaque ouverture.

### Raccourcis clavier

| Raccourci | Action |
|---|---|
| Alt + Espace | Afficher / masquer le lanceur |
| ↑ ↓ · Page préc. / Page suiv. | Parcourir la liste |
| Entrée | Lancer l'application sélectionnée |
| Ctrl + Maj + Entrée | Lancer en administrateur |
| Alt + 1 … Alt + 9 | Lancer la 1re … 9e application de la liste |
| Tab (dans la recherche) | Changer de vue |
| Ctrl + P | Épingler / désépingler |
| Ctrl + E | Ouvrir le dossier dans l'Explorateur |
| Ctrl + N | Nouvelle entrée personnalisée |
| F2 | Renommer / personnaliser l'application sélectionnée |
| Suppr (recherche vide) ou Ctrl + Suppr | Retirer des dernières lancées |
| Échap | Effacer la recherche, puis masquer dans la zone de notification |

### Installation

1. Installez le [Runtime .NET 10 Desktop (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) si nécessaire.
2. Téléchargez `TNLauncher-v<version>-win-x64.zip` depuis la [dernière version](https://github.com/technapa/TNLaunch/releases/latest) et décompressez-le, par exemple dans `C:\App\TNLauncher`.
   Pour vérifier le téléchargement, comparez `(Get-FileHash .\TNLauncher-v<version>-win-x64.zip -Algorithm SHA256).Hash` dans PowerShell avec l'empreinte indiquée dans la note de version (ou le fichier `.sha256` joint).
3. Lancez `TNLauncher.exe`, puis appuyez sur **Alt + Espace**.

Réglages, épingles et historique sont enregistrés dans `%APPDATA%\TNLauncher\config.json`.

**Confidentialité** : pour remplir la vue « Dernières lancées », TNLauncher retient, sur ce PC uniquement, les applications que vous lancez et, par défaut, celles que vous mettez au premier plan (nom, chemin, heure). Rien n'est envoyé nulle part. Le suivi du premier plan se désactive dans les Paramètres et l'historique peut être effacé à tout moment.

**Configuration requise** : Windows 10 / 11 x64, Runtime .NET 10 Desktop.

### Compiler depuis les sources

```powershell
dotnet publish TNLauncher.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o C:\App\TNLauncher
```

Technologies : C# / WPF sous .NET 10, interop Win32 pour le raccourci global et l'icône de la zone de notification.

---

© TechNapa

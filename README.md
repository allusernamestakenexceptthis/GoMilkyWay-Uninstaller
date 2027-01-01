# GoMilkyWay Uninstaller

A fast, searchable Windows 11 app manager for desktop and Store/MSIX apps. Browse and filter your installed apps, run their uninstallers, and review leftovers when an uninstall fails.

I built GoMilkyWay Uninstaller because opening **Settings → Apps → Installed apps** on my Windows 11 PC with thousands of installed apps could leave Settings unresponsive. GoMilkyWay loads the inventory in the background, so you can start searching before the full list is ready. You can scan for missing sizes and drive locations when you need them.

![GoMilkyWay Uninstaller in dark mode, showing a sample inventory sorted by size](docs/screenshot.png)

*Sample inventory with fictional apps.*

## Download

Get the package for your Windows PC from [GitHub Releases](../../releases). Both formats are available for x64 and Arm64 and include the .NET runtime:

- **Setup** installs for your Windows account and adds a **GoMilkyWay Uninstaller** shortcut to Start. You can also choose a desktop shortcut. To remove the installed app, use **Settings → Apps → Installed apps**.
- **Portable ZIP** runs from any extracted folder. Launch `GoMilkyWay.Uninstaller.exe`.

Both formats share settings and backup files for your Windows account. Removing the installed copy preserves those files.

The app checks GitHub anonymously for a newer public release at most once a day. A newer version appears next to **About** and can be dismissed for that version. Open it to view the release in your browser and update manually. You can also open **About → GitHub Releases** at any time.

The project source is [MIT-licensed](LICENSE). By using a Windows package, you agree to the [Microsoft terms](THIRD-PARTY.md) for the included Microsoft components. Copies of those terms and the third-party notices are in the application's `licenses` folder.

## Use

- **Search and sort.** Search by name, publisher, or version. Filter by source or drive. The first launch sorts by size, largest known sizes first. The app remembers the last column and direction. **Ctrl+F** focuses search and **F5** refreshes inventory.
- **Find an app's files.** Select **Show in Explorer**. The app tries the registered install folder first and can also use a desktop app's registered icon or uninstaller location.
- **Find missing details.** Desktop installer sizes and registered drive letters are available immediately. The optional background scan estimates missing sizes from accessible install folders and can infer a drive from a registered icon. **≈** marks a folder estimate. Stop the scan to keep what it found so far. Estimates are cached locally and **Refresh missing details** runs the scan again.
- **Uninstall.** Use the app's registered desktop uninstaller or Windows package management for Store/MSIX apps in your account. You can refresh while an uninstaller runs. If a launcher stays open, **Stop waiting** restores the controls and leaves the launcher running. After an eligible failure, **Retry as administrator** opens a Windows permission prompt.

## Leftovers and backups

If an administrator retry fails, an app with an eligible registered folder can offer permanent folder deletion. The confirmation shows the exact folder and an expandable list of related Windows entries. Protected folders and trees containing links or offline files are excluded. Folder deletion can break components that share its files, and Windows may still list them afterward.

Use **Clean up listings…** after deletion, or right-click an existing desktop listing whose registered folder is missing. Only the initial entry is selected by default. The app backs up every checked entry and rechecks the folder and registrations before removing them. Windows Installer-managed entries are excluded. Registry backups restore the Windows listing and its registered commands. They do not contain the app's files.

Use **Backups…** to browse the saved `.reg` files, open the backup folder, or select backup files for permanent deletion. The files are stored in `%LOCALAPPDATA%\BetterUninstaller\RegistrationBackups`. Press **Enter** or **Esc** to cancel a removal confirmation.

## Build and benchmark

Use the .NET 10 SDK on Windows 11.

```powershell
dotnet build BetterUninstaller.slnx -c Release
dotnet run --project src/Desktop -c Release
dotnet run --project src/Benchmark -c Release
```

The benchmark runs seven read-only scans using the app's inventory and search code. It prints aggregate counts and timings for the initial and full search index, plus search latency on the installed and synthetic inventories.

## Releases

The [Windows workflow](.github/workflows/windows.yml) builds on pull requests and pushes to `main`. A version tag such as `v0.1.0` builds self-contained x64 and Arm64 installers and portable ZIPs with SHA-256 checksums, then attaches them to a draft GitHub release.

The [runtime security workflow](.github/workflows/runtime-security.yml) checks the latest stable release's bundled .NET 10 runtime each week and can also run on demand. When Microsoft's release metadata identifies a newer security patch, the workflow test-builds the published source on x64 and Arm64 and verifies that both runtime packs meet the required patch level. Review the workflow summary and cut a new release manually after verifying its packages contain the patched runtime. App-specific advisories are handled manually.

To build both formats locally, install [Inno Setup 6](https://jrsoftware.org/inno-setup/downloads) and run:

```powershell
./scripts/package-windows.ps1 -Runtime win-x64 -Version 0.1.0 -WithInstaller
./scripts/package-windows.ps1 -Runtime win-arm64 -Version 0.1.0 -WithInstaller
```

Omit `-WithInstaller` to build only the portable ZIP. Use `-InstallerCompiler` to supply a nonstandard path to `ISCC.exe`. Packages are written to `artifacts/release`. Packaging downloads the official Microsoft license and notice files from their upstream sources.

## Credits

Created by Ari Adari with assistance from **GPT 6.2 Sol**. [GitHub](https://github.com/allusernamestakenexceptthis) · [gomilkyway.com](https://gomilkyway.com/)

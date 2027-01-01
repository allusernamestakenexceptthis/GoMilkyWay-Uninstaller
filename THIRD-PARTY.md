# Third-party components

The [MIT License](LICENSE) covers the project's own source, icon, and sample screenshot. The self-contained Windows ZIPs also include unmodified Microsoft components under their respective terms.

| Component | Terms |
| --- | --- |
| .NET and WPF Windows runtime files | [Microsoft .NET licensing information for Windows](https://github.com/dotnet/core/blob/main/license-information-windows.md) and the [Microsoft .NET Library License](https://dotnet.microsoft.com/dotnet_library_license.htm) |
| Windows SDK .NET projection | [Windows SDK license](https://aka.ms/WinSDKLicenseURL) and [Windows SDK redistributable list](https://learn.microsoft.com/en-us/legal/windows-sdk/redist#microsoftwindowssdknetref) |
| C#/WinRT runtime | [C#/WinRT MIT license](https://github.com/microsoft/CsWinRT/blob/master/LICENSE) |

Each Windows package includes the applicable license files and version-matched .NET and WPF notices in `licenses/`. The version of each runtime pack is recorded in the app's `.deps.json`.

Windows Setup executables are built with [Inno Setup](https://jrsoftware.org/inno-setup). Installer builds include its license in `licenses/`.

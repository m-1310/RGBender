# Build RGBender

## Requirements

Use a Windows x64 machine with Git and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Use PowerShell from the repository root.

## Build and run from source

```powershell
dotnet restore RGBender.slnx
dotnet build RGBender.slnx --configuration Release --no-restore --warnaserror
dotnet run --project src/RGBender/RGBender.csproj
```

On a machine running an installed copy of RGBender, use its tray menu to exit before launching a build from source. RGBender uses one instance per Windows session. The source build supports the UI, WiZ, and hardware monitor. Use the packaged build below to test the bundled fan controller.

## Build the installer

```powershell
dotnet tool install --global wix --version 5.0.2
.\packaging\Publish-RGBender.ps1
```

The script downloads the pinned OpenRGB 1.1 Windows x64 binary and corresponding source archive into `artifacts/downloads/`. It verifies both SHA-256 hashes before packaging. The published app is in `artifacts/win-x64/`. Launch `artifacts/win-x64/RGBender.exe` to test it without installing, or use `artifacts/RGBender-<version>-win-x64.msi` for an installation or upgrade.

The bundled OpenRGB engine listens on a private loopback port. For a release, build from a clean checkout, verify the MSI install and upgrade on Windows, and include the original license and dependency notices in the payload. Increment the version in `src/RGBender/RGBender.csproj` for a new release.

## Local overrides

The default build needs no `.env` file or credentials. If your tools or archives live elsewhere, copy `.env.example` to `.env` and fill in the necessary paths.

```powershell
Copy-Item .env.example .env
```

Paths can be absolute or relative to the repository root. Script arguments take precedence over process environment values, then `.env`, then the defaults. The .NET and WiX overrides specify executables. The OpenRGB overrides specify the matching upstream ZIP files. `.env` and generated outputs stay local.

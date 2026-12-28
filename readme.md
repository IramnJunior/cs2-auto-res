# CS2 AutoRes

CS2 AutoRes is a Windows desktop application for configuring resolution changes when Counter-Strike 2 starts and exits. The automation features are not implemented yet.

## Current functionality

The configurator detects Steam libraries and the CS2 executable, or lets you choose an existing `cs2.exe` manually. It lists connected displays and allows choosing game and desktop modes reported by the primary display's driver. Selections remain in memory as drafts and are lost when the window closes. Opening the configurator or changing a selection does not change the display, install or update automation, change scheduled tasks, or change audit policies.

You can explicitly test the selected game mode. The application downloads and verifies NirCmd from NirSoft when needed and keeps its files in a protected per-user directory. Confirm within 15 seconds to keep the tested mode; otherwise an independent temporary process attempts to restore the mode that was active before the test. Restoration is not guaranteed during shutdown, session termination, process failure, or driver failure. Testing does not install or update automation.

The configurator shows exact refresh rates when Windows and the driver report them. Fractional modes can be selected as drafts, but testing requires unambiguous whole-number refresh rates for both the game mode and the current mode needed for rollback. If the primary monitor changes, update the configuration; until then saved values may be applied to the new primary monitor.

## Build and run

On Windows 10 or 11 x64, install the .NET 10 SDK, then run:

```sh
dotnet build CS2AutoRes.sln
dotnet run --project CS2AutoRes/CS2AutoRes.csproj
```

To publish a self-contained single-file executable:

```sh
dotnet publish CS2AutoRes/CS2AutoRes.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

The planned automation supports one interactive user session. Operation with other connected sessions has not been validated, and an initial warning does not guarantee isolation if other sessions connect later. Display mode restoration is an attempt, not a guarantee, and depends on the system, driver, and monitor.

See the [MVP specification](.scratch/cs2-autores/spec.md) and [implementation issues](.scratch/cs2-autores/issues/) for the planned behavior, requirements, and limitations.

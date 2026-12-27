# CS2 AutoRes

CS2 AutoRes is a Windows desktop application for configuring resolution changes when Counter-Strike 2 starts and exits. The automation features are not implemented yet.

## Current functionality

The configurator detects Steam libraries and the CS2 executable, or lets you choose an existing `cs2.exe` manually. The selection remains in memory as a draft and is lost when the window closes. Opening the configurator or choosing a path does not install or update automation, change scheduled tasks, or change audit policies.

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

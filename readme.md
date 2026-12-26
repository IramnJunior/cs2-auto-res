# CS2 AutoRes

CS2 AutoRes is a planned Windows desktop application for switching display modes when Counter-Strike 2 starts and exits. The intended workflow lets players launch the game normally through Steam and close the configurator after setup.

## Project status

The project is in the planning stage. No application, installer, or build instructions are available yet.

The planned target is Windows 10 and 11 x64, using C#, .NET 10 LTS, and WinForms. The proposed release is a self-contained executable that does not require a separate .NET runtime installation.

The supported scenario is one interactive user session. Operation with other connected sessions has not been validated, and an initial warning does not guarantee isolation if other sessions connect later. Display mode restoration is an attempt, not a guarantee, and depends on the system, driver, and monitor.

See the [MVP specification](.scratch/cs2-autores/spec.md) and [implementation issues](.scratch/cs2-autores/issues/) for the planned behavior, requirements, and limitations.

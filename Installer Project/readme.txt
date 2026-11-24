Build the current standalone Windows installer from the repository root:

  powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build\Build-StandaloneInstaller.ps1

It produces Orbs-<version>-windows-x64.msi with .NET and native dependencies included.
See STANDALONE-INSTALLER.txt for signing, verification, GitHub Releases, and the
website download link. OrbsStandalone.aip is the base template; the build script
populates a generated copy with the current published app.

SwtorCombatInstaller.aip, its backups, Prerequisites, and the checked-in old
installers are legacy artifacts and are not used by the current build.

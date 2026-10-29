# AdeptXBBS for Windows

Clean-room Windows (x86/x64) edition of the OS/2 AdeptXBBS bulletin board system, with a
built-in telnet server, binkp/1.1 mailer, nodelist compiler and internet email (SMTP/POP3,
smarthost). (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.

* `src/AdeptX.Core` - engine (config & Adept file formats, BBS, FidoNet/binkp, mail)
* `src/AdeptX` - AdeptX.exe server / Windows service / command-line tools
* `src/AdeptNL` - AdeptNL.exe nodelist compiler
* `defaults/` - files created by `AdeptX /SETUP` (embedded in AdeptX.exe)
* `installer/` - Inno Setup script (`ISCC /DARCH=x64|x86 AdeptXBBS.iss`) and icon
* `docs/` - README, QUICKSTART, CONFIG, RELEASE-NOTES, LICENSE (shipped with the installer)
* `dist/` - built binaries (`win-x86`, `win-x64`) and the two installers

Build on Windows: `build.cmd` (needs the .NET SDK, Python 3 and Inno Setup 6).
Build on Linux: `build.sh` (needs the .NET SDK, Mono's 4.8 reference assemblies, Wine + ISCC).
Targets .NET Framework 4.8, so the programs run on any Windows 10/11 machine without a runtime download.

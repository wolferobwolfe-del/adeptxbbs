; AdeptXBBS for Windows - Inno Setup script
; (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software. All Rights Reserved.
; Build:  ISCC /DARCH=x64 AdeptXBBS.iss    or    ISCC /DARCH=x86 AdeptXBBS.iss

#ifndef ARCH
  #define ARCH "x64"
#endif
#define AppName "AdeptXBBS for Windows"
#define AppVer "1.20 Alpha-1"
#define AppVerNum "1.20.0.1"
#define SrcDir "..\dist\win-" + ARCH

[Setup]
AppId={{6B0E1D5C-6A57-4C1B-9E1D-ADE97C0B1120}
AppName={#AppName}
AppVersion={#AppVer}
AppVerName={#AppName} {#AppVer} ({#ARCH})
AppPublisher=Lone Wolfe Software
AppPublisherURL=http://brinkbbs.org
AppSupportURL=http://brinkbbs.org
AppCopyright=(C)opyright 2026 by Robert Wolfe & Lone Wolfe Software
VersionInfoVersion={#AppVerNum}
VersionInfoCompany=Lone Wolfe Software
VersionInfoDescription={#AppName} Setup ({#ARCH})
; BBS data lives next to the program, like OS/2 AdeptXBBS's \Adept directory
DefaultDirName={sd}\AdeptX
DefaultGroupName=AdeptXBBS
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename=AdeptXBBS-1.20a1-{#ARCH}-Setup
SetupIconFile=adeptx.ico
UninstallDisplayIcon={app}\AdeptX.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
LicenseFile=..\docs\LICENSE.txt
InfoAfterFile=..\docs\QUICKSTART.txt
#if ARCH == "x64"
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=6.1sp1
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "service"; Description: "Install AdeptXBBS as a Windows service (starts automatically)"; GroupDescription: "Service:"
Name: "firewall"; Description: "Open the Windows Firewall for telnet (23), socket (6530), binkp (24554), SMTP (25/587) and POP3 (110)"; GroupDescription: "Network:"
Name: "desktopicon"; Description: "Create a desktop shortcut for the AdeptX console"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Files]
Source: "{#SrcDir}\AdeptX.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SrcDir}\AdeptX.exe.config"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#SrcDir}\AdeptNL.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SrcDir}\AdeptNL.exe.config"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#SrcDir}\AdeptX.Core.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\*.txt"; DestDir: "{app}\Docs"; Flags: ignoreversion
Source: "adeptx.ico"; DestDir: "{app}"; Flags: ignoreversion

[Dirs]
Name: "{app}\LogFiles"
Name: "{app}\Message_Bases"
Name: "{app}\Files"

[Icons]
Name: "{group}\AdeptX Console"; Filename: "{app}\AdeptX.exe"; WorkingDir: "{app}"; IconFilename: "{app}\adeptx.ico"
Name: "{group}\Edit AdeptX.ini"; Filename: "{win}\notepad.exe"; Parameters: """{app}\AdeptX.ini"""
Name: "{group}\Edit Links.Ctl (binkp links)"; Filename: "{win}\notepad.exe"; Parameters: """{app}\Mailer\Links.Ctl"""
Name: "{group}\Compile Nodelist"; Filename: "{app}\AdeptNL.exe"; Parameters: "COMPILE"; WorkingDir: "{app}"
Name: "{group}\Log Files"; Filename: "{app}\LogFiles"
Name: "{group}\Documentation"; Filename: "{app}\Docs\README.txt"
Name: "{group}\Uninstall AdeptXBBS"; Filename: "{uninstallexe}"
Name: "{autodesktop}\AdeptX Console"; Filename: "{app}\AdeptX.exe"; WorkingDir: "{app}"; IconFilename: "{app}\adeptx.ico"; Tasks: desktopicon

[Run]
; Create the AdeptXBBS directory tree and default control files (never overwrites existing files)
Filename: "{app}\AdeptX.exe"; Parameters: "/ROOT ""{app}"" /SETUP"; StatusMsg: "Creating the BBS directory tree..."; Flags: runhidden waituntilterminated
Filename: "{app}\AdeptX.exe"; Parameters: "/ROOT ""{app}"" /INSTALL"; StatusMsg: "Installing the AdeptXBBS service..."; Flags: runhidden waituntilterminated; Tasks: service
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""AdeptXBBS"" dir=in action=allow program=""{app}\AdeptX.exe"" enable=yes profile=any"; StatusMsg: "Configuring Windows Firewall..."; Flags: runhidden waituntilterminated; Tasks: firewall
Filename: "{win}\notepad.exe"; Parameters: """{app}\AdeptX.ini"""; Description: "Edit AdeptX.ini now (BBS name, sysop, domain, smarthost)"; Flags: postinstall nowait skipifsilent unchecked
Filename: "{sys}\net.exe"; Parameters: "start AdeptXBBS"; Description: "Start the AdeptXBBS service now"; Flags: postinstall runhidden nowait skipifsilent; Tasks: service

[UninstallRun]
Filename: "{sys}\net.exe"; Parameters: "stop AdeptXBBS"; Flags: runhidden waituntilterminated; RunOnceId: "StopSvc"
Filename: "{app}\AdeptX.exe"; Parameters: "/UNINSTALL"; Flags: runhidden waituntilterminated; RunOnceId: "DelSvc"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""AdeptXBBS"""; Flags: runhidden waituntilterminated; RunOnceId: "DelFw"

[UninstallDelete]
; Only program-generated scratch areas are removed; users, messages, files and config are kept.
Type: filesandordirs; Name: "{app}\Temp_Directories"

[Code]
function IsDotNet48Installed(): Boolean;
var
  Release: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) and (Release >= 528040);
end;

function InitializeSetup(): Boolean;
var
  ErrCode: Integer;
begin
  Result := True;
  if not IsDotNet48Installed() then
  begin
    if SuppressibleMsgBox('AdeptXBBS needs the Microsoft .NET Framework 4.8 (included with Windows 10 1903 and later, and Windows 11).' + #13#10#13#10 +
              'It does not appear to be installed. Open the download page now?', mbConfirmation, MB_YESNO, IDNO) = IDYES then
      ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet-framework/net48', '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
    Result := SuppressibleMsgBox('Continue installing anyway?', mbConfirmation, MB_YESNO, IDYES) = IDYES;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    MsgBox('AdeptXBBS has been removed. Your BBS data (users, message bases, files and configuration) was left in ' +
           ExpandConstant('{app}') + '.', mbInformation, MB_OK);
end;

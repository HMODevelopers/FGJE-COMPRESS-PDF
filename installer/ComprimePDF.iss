#ifndef AppVersion
  #define AppVersion "1.1.0"
#endif

[Setup]
AppId={{11E211A8-6E2A-4B0C-ABDE-F588EF0511F3}
AppName=FGJE COMPRESS PDF
AppVersion={#AppVersion}
AppPublisher=HMODevelopers
AppPublisherURL=https://github.com/HMODevelopers/FGJE-COMPRESS-PDF
DefaultDirName={localappdata}\Programs\FGJE Compress PDF
DefaultGroupName=FGJE COMPRESS PDF
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\artifacts
OutputBaseFilename=FGJE-Compress-PDF-Setup-{#AppVersion}
SetupIconFile=..\desktop\Assets\fgje-compress-pdf.ico
UninstallDisplayIcon={app}\ComprimePDF.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
InfoBeforeFile=..\desktop\third_party\THIRD_PARTY_NOTICES.md

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "desktopicon"; Description: "Crear un acceso directo en el escritorio"; Flags: unchecked

[Files]
Source: "..\release\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\FGJE COMPRESS PDF"; Filename: "{app}\ComprimePDF.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\FGJE COMPRESS PDF"; Filename: "{app}\ComprimePDF.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\ComprimePDF.exe"; Description: "Abrir FGJE COMPRESS PDF"; Flags: nowait postinstall skipifsilent

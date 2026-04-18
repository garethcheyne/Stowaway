; Stowaway installer. Build with Inno Setup 6+ (ISCC.exe).
; Before compiling, publish both projects:
;   dotnet publish src/Stowaway.Service/Stowaway.Service.csproj -c Release -r win-x64 --self-contained false -o publish/service
;   dotnet publish src/Stowaway.App/Stowaway.App.csproj         -c Release -r win-x64 --self-contained false -o publish/app

#define AppName        "Stowaway"
#define AppVersion     "1.0.0"
#define AppPublisher   "Stowaway"
#define AppExeName     "Stowaway.App.exe"
#define ServiceExeName "Stowaway.Service.exe"
#define ServiceName    "Stowaway"

[Setup]
AppId={{8A0A6B1F-66A0-4CC5-B62D-2CB2B2E2C0A1}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=installer\dist
OutputBaseFilename=Stowaway-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64compatible
ArchitecturesAllowed=x64compatible
UninstallDisplayName={#AppName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"

[Files]
Source: "publish\service\*"; DestDir: "{app}\service"; Flags: recursesubdirs createallsubdirs ignoreversion
Source: "publish\app\*";     DestDir: "{app}\app";     Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{group}\{#AppName}";       Filename: "{app}\app\{#AppExeName}"
Name: "{commondesktop}\{#AppName}"; Filename: "{app}\app\{#AppExeName}"; Tasks: desktopicon
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"

[Run]
; Stop any prior instance of the service (safe if not installed yet).
Filename: "sc.exe"; Parameters: "stop {#ServiceName}";   Flags: runhidden; StatusMsg: "Stopping previous service..."
Filename: "sc.exe"; Parameters: "delete {#ServiceName}"; Flags: runhidden

; Install the service.
Filename: "sc.exe"; Parameters: "create {#ServiceName} binPath= ""\""{app}\service\{#ServiceExeName}\"""" start= auto DisplayName= ""Stowaway Sync Service"""; Flags: runhidden; StatusMsg: "Installing Stowaway service..."
Filename: "sc.exe"; Parameters: "description {#ServiceName} ""Backs up chosen folders to your NAS when at home."""; Flags: runhidden
Filename: "sc.exe"; Parameters: "failure {#ServiceName} reset= 86400 actions= restart/5000/restart/10000/restart/30000"; Flags: runhidden
Filename: "sc.exe"; Parameters: "start {#ServiceName}"; Flags: runhidden; StatusMsg: "Starting Stowaway service..."

; Optionally launch the UI.
Filename: "{app}\app\{#AppExeName}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "sc.exe"; Parameters: "stop {#ServiceName}";   Flags: runhidden; RunOnceId: "stopStowaway"
Filename: "sc.exe"; Parameters: "delete {#ServiceName}"; Flags: runhidden; RunOnceId: "deleteStowaway"

[UninstallDelete]
; Do NOT remove C:\ProgramData\Stowaway (contains user config and logs).

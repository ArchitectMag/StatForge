; StatForge kurulum betiği (Inno Setup 6)
; Derleme: build\build-installer.ps1 (önce self-contained publish alır, sonra bu betiği derler)

#ifndef AppVersion
  #define AppVersion "0.18.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\win-x64"
#endif

#define AppName "StatForge"
#define AppPublisher "MAGDEV"
#define AppURL "https://github.com/ArchitectMag/StatForge"
#define AppExe "StatForge.exe"

[Setup]
AppId={{6F3C2A9E-5D41-4B7A-9E1C-8A2F4D6B9C30}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/issues
AppUpdatesURL={#AppURL}/releases
AppCopyright=© MAGDEV. Tüm hakları saklıdır.
VersionInfoVersion={#AppVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} Kurulumu
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Yönetici izni gerekmez; kullanıcı isterse tüm kullanıcılar için kurabilir.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
LicenseFile=..\LICENSE
SetupIconFile=..\src\StatForge.App\Assets\statforge.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputDir=..\artifacts\installer
OutputBaseFilename=StatForge-Setup-{#AppVersion}-win-x64
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ChangesAssociations=yes
CloseApplications=yes
ShowLanguageDialog=auto

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
turkish.AssocGroup=Dosya ilişkilendirmeleri:
english.AssocGroup=File associations:
turkish.AssocSav=.sav veri dosyalarını StatForge ile aç
english.AssocSav=Open .sav data files with StatForge
turkish.AssocSps=.sps sözdizimi dosyalarını StatForge ile aç
english.AssocSps=Open .sps syntax files with StatForge
turkish.SavDesc=StatForge Veri Dosyası
english.SavDesc=StatForge Data File
turkish.SpsDesc=StatForge Sözdizimi Dosyası
english.SpsDesc=StatForge Syntax File

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
; SPSS de kuruluysa onun ilişkilendirmesini bozmamak için varsayılan olarak kapalı.
Name: "assocsav"; Description: "{cm:AssocSav}"; GroupDescription: "{cm:AssocGroup}"; Flags: unchecked
Name: "assocsps"; Description: "{cm:AssocSps}"; GroupDescription: "{cm:AssocGroup}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
Root: HKA; Subkey: "Software\Classes\StatForge.sav"; ValueType: string; ValueName: ""; ValueData: "{cm:SavDesc}"; Flags: uninsdeletekey; Tasks: assocsav
Root: HKA; Subkey: "Software\Classes\StatForge.sav\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe},0"; Tasks: assocsav
Root: HKA; Subkey: "Software\Classes\StatForge.sav\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: assocsav
Root: HKA; Subkey: "Software\Classes\.sav\OpenWithProgids"; ValueType: string; ValueName: "StatForge.sav"; ValueData: ""; Flags: uninsdeletevalue; Tasks: assocsav
Root: HKA; Subkey: "Software\Classes\StatForge.sps"; ValueType: string; ValueName: ""; ValueData: "{cm:SpsDesc}"; Flags: uninsdeletekey; Tasks: assocsps
Root: HKA; Subkey: "Software\Classes\StatForge.sps\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe},0"; Tasks: assocsps
Root: HKA; Subkey: "Software\Classes\StatForge.sps\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: assocsps
Root: HKA; Subkey: "Software\Classes\.sps\OpenWithProgids"; ValueType: string; ValueName: "StatForge.sps"; ValueData: ""; Flags: uninsdeletevalue; Tasks: assocsps

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; Uygulama içi güncelleme kurulumu /SILENT ile çalıştırır; bitince program yeniden açılır.
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: WizardSilent

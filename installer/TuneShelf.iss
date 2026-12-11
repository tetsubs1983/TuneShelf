; TuneShelf インストーラー (Inno Setup 6)
; ビルド: tools\build-installer.ps1 (dist\TuneShelf.exe を先に publish してから ISCC でコンパイル)

#define AppName "TuneShelf"
#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#define AppExe "TuneShelf.exe"

[Setup]
AppId={{6C1E7F3A-4B8D-4E2A-9C5F-2D7A1B3E8F40}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=TuneShelf
AppComments=音源タグ管理・自動整頓 (iPhone アートワーク対応)
; Program Files にインストール (管理者権限)。ダイアログで「自分だけ」インストールも選べる
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist\installer
OutputBaseFilename={#AppName}-{#AppVersion}-Setup
SetupIconFile=..\src\Gui\Assets\TuneShelf.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
; 右クリックメニュー (任意) は現在のユーザーの HKCU にだけ登録する
UsedUserAreasWarning=no
VersionInfoVersion={#AppVersion}
VersionInfoDescription={#AppName} セットアップ

[Languages]
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"

[Tasks]
Name: "desktopicon"; Description: "デスクトップにショートカットを作る"; GroupDescription: "ショートカット:"
Name: "contextmenu"; Description: "フォルダの右クリックメニューに「TuneShelf で開く」を追加 (現在のユーザーのみ)"; GroupDescription: "エクスプローラー連携:"; Flags: unchecked

[Files]
Source: "..\dist\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "音源タグ管理・自動整頓"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; フォルダ・フォルダの背景を右クリック →「TuneShelf で開く」
Root: HKCU; Subkey: "Software\Classes\Directory\shell\TuneShelf"; ValueType: string; ValueName: ""; ValueData: "TuneShelf で開く"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\shell\TuneShelf"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"",0"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\Directory\shell\TuneShelf\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\Directory\Background\shell\TuneShelf"; ValueType: string; ValueName: ""; ValueData: "TuneShelf で開く"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\Background\shell\TuneShelf"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"",0"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\Directory\Background\shell\TuneShelf\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%V"""; Tasks: contextmenu

[Run]
Filename: "{app}\{#AppExe}"; Description: "TuneShelf を起動する"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; 設定 (%APPDATA%\TuneShelf) と整頓の記録は残す (再インストール時に引き継げるように)
Type: dirifempty; Name: "{app}"

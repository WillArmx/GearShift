; GearShift - Script del instalador Inno Setup
; Instalador ligero de Windows, consumo de recursos bajo.
; Compilar: iscc GearShift.iss  (se necesita Inno Setup 6+)

#define MyAppName "GearShift"
#define MyAppPublisher "GearShift"
#define MyAppURL "https://github.com/WillArmx/GearShift"
#define MyAppExeName "GearShift.exe"
#ifndef MyAppVersion
#define MyAppVersion "2.7.2"
#endif

[Setup]
AppId={{E3F2A1B4-C7D9-4A1E-8F3B-6D2E9C1A5B7F}}
AppName={#MyAppName}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
AppVersion={#MyAppVersion}
OutputDir=Output
OutputBaseFilename=GearShift-Setup-{#MyAppVersion}
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductVersion={#MyAppVersion}
VersionInfoProductName={#MyAppName}
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription=GearShift Setup / Instalador de GearShift
SetupIconFile=..\Assets\app.ico
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
LicenseFile=..\..\..\LICENSE
InfoBeforeFile=..\..\..\readme.txt
PrivilegesRequired=admin
AppMutex=Local\GearShiftUi
Compression=lzma
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"; InfoBeforeFile: "..\..\..\readme.txt"
Name: "english"; MessagesFile: "compiler:Default.isl"; InfoBeforeFile: "..\..\..\readme.en.txt"

[CustomMessages]
spanish.UninstallPageTitle=Opciones de desinstalación
spanish.UninstallPageSubtitle=Selecciona qué deseas conservar al desinstalar GearShift:
spanish.UninstallFullRemove=Eliminar todo y restaurar ajustes (Full Remove)
spanish.UninstallFullRemoveDesc=Restaura los ajustes que tienen respaldo y elimina configuración y datos. Las aplicaciones ya desinstaladas no se pueden reinstalar automáticamente.
spanish.UninstallKeep=Conservar ajustes y configuración (Keep tweaks)
spanish.UninstallKeepDesc=Conserva el estado actual y los respaldos, pero detiene el motor y retira su arranque: GearShift ya no mantendrá las curvas en segundo plano.
spanish.UninstallPrepareError=GearShift no pudo preparar la desinstalación (código %1). No se borrarán los respaldos. Reintenta o cancela para conservar la instalación.
spanish.RemoveDirectoryError=No se pudo eliminar completamente:
english.UninstallPageTitle=Uninstall options
english.UninstallPageSubtitle=Choose what to keep when uninstalling GearShift:
english.UninstallFullRemove=Remove everything and restore tweaks (Full Remove)
english.UninstallFullRemoveDesc=Restores tweaks that have a backup and removes configuration and data. Apps already uninstalled cannot be reinstalled automatically.
english.UninstallKeep=Keep tweaks and settings (Keep tweaks)
english.UninstallKeepDesc=Keeps the current state and backups, but stops the engine and removes its startup: GearShift will no longer keep curves running in the background.
english.UninstallPrepareError=GearShift could not prepare the uninstall (code %1). Backups will not be deleted. Retry or cancel to keep the installation.
english.RemoveDirectoryError=Could not completely remove:

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "quicklaunchicon"; Description: "{cm:CreateQuickLaunchIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; Una instalación anterior incluía por error el marcador de la publicación portátil.
; Se retira antes de instalar el marcador explícito del paquete instalado.
Type: files; Name: "{app}\.portable"

[Files]
; La publicación del instalador y la publicación portátil deben mantenerse separadas.
; «.portable» solo se añade a la entrega portátil, nunca a esta carpeta.
Source: "..\..\..\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs; Excludes: "\.portable,\.installed"
Source: "GearShift.installed"; DestDir: "{app}"; DestName: ".installed"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[Code]
var
  UninstallChoicePage: TWizardPage;
  RadioFullRemove: TNewRadioButton;
  RadioKeepTweaks: TNewRadioButton;

function ShouldFullRemove: Boolean;
begin
  Result := Assigned(RadioFullRemove) and RadioFullRemove.Checked;
end;

procedure CreateUninstallChoicePage;
var
  Description: TNewStaticText;
begin
  UninstallChoicePage := CreateCustomPage(wpWelcome, ExpandConstant('{cm:UninstallPageTitle}'),
    ExpandConstant('{cm:UninstallPageSubtitle}'));

  RadioFullRemove := TNewRadioButton.Create(UninstallChoicePage);
  RadioFullRemove.Parent := UninstallChoicePage.Surface;
  RadioFullRemove.Left := ScaleX(24);
  RadioFullRemove.Top := ScaleY(36);
  RadioFullRemove.Width := ScaleX(430);
  RadioFullRemove.Caption := ExpandConstant('{cm:UninstallFullRemove}');
  RadioFullRemove.Checked := False;

  Description := TNewStaticText.Create(UninstallChoicePage);
  Description.Parent := UninstallChoicePage.Surface;
  Description.Left := ScaleX(44);
  Description.Top := ScaleY(58);
  Description.Width := ScaleX(390);
  Description.Height := ScaleY(44);
  Description.WordWrap := True;
  Description.Caption := ExpandConstant('{cm:UninstallFullRemoveDesc}');

  RadioKeepTweaks := TNewRadioButton.Create(UninstallChoicePage);
  RadioKeepTweaks.Parent := UninstallChoicePage.Surface;
  RadioKeepTweaks.Left := ScaleX(24);
  RadioKeepTweaks.Top := ScaleY(116);
  RadioKeepTweaks.Width := ScaleX(430);
  RadioKeepTweaks.Caption := ExpandConstant('{cm:UninstallKeep}');
  RadioKeepTweaks.Checked := True;

  Description := TNewStaticText.Create(UninstallChoicePage);
  Description.Parent := UninstallChoicePage.Surface;
  Description.Left := ScaleX(44);
  Description.Top := ScaleY(138);
  Description.Width := ScaleX(390);
  Description.Height := ScaleY(48);
  Description.WordWrap := True;
  Description.Caption := ExpandConstant('{cm:UninstallKeepDesc}');
end;

function InitializeUninstall: Boolean;
begin
  CreateUninstallChoicePage;
  Result := True;
end;

function PrepareUninstall: Boolean;
var
  Parameters: string;
  ResultCode: Integer;
begin
  if ShouldFullRemove then
    Parameters := '--uninstall-full'
  else
    Parameters := '--uninstall-keep';

  // usUninstall se ejecuta antes de retirar los archivos: el ejecutable todavía existe.
  while True do
  begin
    ResultCode := -1;
    if Exec(ExpandConstant('{app}\{#MyAppExeName}'), Parameters,
      ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode)
      and (ResultCode = 0) then
    begin
      Result := True;
      exit;
    end;

    if MsgBox(FmtMessage(ExpandConstant('{cm:UninstallPrepareError}'), [IntToStr(ResultCode)]),
      mbError, MB_RETRYCANCEL) = IDCANCEL then
    begin
      Result := False;
      exit;
    end;
  end;
end;

procedure RemoveDirectoryIfPresent(const Path: string);
begin
  if DirExists(Path) and not DelTree(Path, True, True, True) then
    MsgBox(ExpandConstant('{cm:RemoveDirectoryError}') + #13#10 + Path, mbInformation, MB_OK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    if not PrepareUninstall then
      Abort;
  end
  else if (CurUninstallStep = usPostUninstall) and ShouldFullRemove then
  begin
    RemoveDirectoryIfPresent(ExpandConstant('{userappdata}\GearShift'));
    RemoveDirectoryIfPresent(ExpandConstant('{commonappdata}\GearShift'));
  end;
end;

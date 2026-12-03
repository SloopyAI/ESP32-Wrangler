; ##############################################################################
; # ESP32 WRANGLER - INNO SETUP INSTALLATION SCRIPT V3 (USER-LEVEL MODE)
; # Target: .NET 10.0 Windows Desktop App
; # FFmpeg downloaded at install time from versioned URL
; ##############################################################################

#define AppName "ESP32 Wrangler"
#define AppVersion "1.0.0"
#define AppPublisher "SloopyAI"
#define AppURL "https://github.com/SloopyAI/ESP32-Wrangler"
#define AppExeName "ESP32_Wrangler.exe"
#define AppId "{{E0F3B4B2-9A8E-4B7C-B2A1-0C6D7E8F9A0B}"

; FFmpeg permanent release download URL (gyan.dev release essentials build .zip)
#define FFmpegUrl "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip"

[Setup]
; --- Identity ---
AppId={#AppId}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}
AppUpdatesURL={#AppURL}

; --- Installation Path (User Local AppData) ---
DefaultDirName={localappdata}\{#AppName}
DefaultGroupName={#AppName}
AllowNoIcons=yes
DisableDirPage=no
UsePreviousAppDir=yes

; --- Security & Privileges ---
PrivilegesRequired=lowest
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64

; --- Aesthetics ---
SetupIconFile=src\Assets\Images\app_icon.ico
UninstallDisplayIcon={app}\{#AppExeName}
WizardStyle=modern
WizardImageFile=compiler:WizModernImage-IS.bmp
WizardSmallImageFile=compiler:WizModernSmallImage-IS.bmp

; --- Output ---
OutputDir=SetupOutput
OutputBaseFilename=ESP32_Wrangler_Setup_V3_v{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Components]
Name: "main"; Description: "Core Application Files (Required)"; Types: full custom; Flags: fixed
Name: "gallery"; Description: "Standard Project Gallery (Sample Bundles)"; Types: full

[Files]
; --- Main Binaries (Self-Contained .NET 10 win-x64 Release Build) ---
Source: "src\bin\Release\net10.0-windows\{#AppExeName}"; DestDir: "{app}"; Flags: ignoreversion; Components: main
Source: "src\bin\Release\net10.0-windows\*.dll"; DestDir: "{app}"; Flags: ignoreversion; Components: main
Source: "src\bin\Release\net10.0-windows\ESP32_Wrangler.deps.json"; DestDir: "{app}"; Flags: ignoreversion; Components: main
Source: "src\bin\Release\net10.0-windows\ESP32_Wrangler.runtimeconfig.json"; DestDir: "{app}"; Flags: ignoreversion; Components: main

; --- Assets & Resources ---
Source: "src\Assets\Images\*"; DestDir: "{app}\Assets\Images"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: main
Source: "src\Assets\PatchTemplates\*"; DestDir: "{app}\Assets\PatchTemplates"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: main
Source: "src\Assets\fonts_source\*"; DestDir: "{app}\Assets\fonts_source"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: main
Source: "src\Assets\AI Prompt\*"; DestDir: "{app}\Assets\AI Prompt"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: main

; --- Gallery Samples ---
Source: "Gallery\*"; DestDir: "{app}\Gallery"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: gallery

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\userOptions.json"
Type: filesandordirs; Name: "{app}\Gallery"
Type: filesandordirs; Name: "{app}\ffmpeg"

[Code]
// ############################################################################
// # CUSTOM SCRIPT LOGIC - FFmpeg Download & Extract (Native WinHTTP)
// ############################################################################

function DownloadFFmpegNative(const URL, DestFile: String; var ErrorMsg: String): Boolean;
var
  ExecResult: Integer;
  PSCommand: String;
begin
  Result := False;
  WizardForm.StatusLabel.Caption := 'Downloading FFmpeg components...';
  WizardForm.FilenameLabel.Caption := URL;
  WizardForm.ProgressGauge.Style := npbstMarquee;
  WizardForm.Update;

  // Execute inline PowerShell command directly (no temp script file required)
  PSCommand := '-NoProfile -ExecutionPolicy Bypass -Command "' +
    '[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12; ' +
    '$wc = New-Object System.Net.WebClient; ' +
    '$wc.Headers.Add(''User-Agent'', ''ESP32-Wrangler/1.0''); ' +
    '$wc.DownloadFile(''' + URL + ''', ''' + DestFile + ''')"';

  ExecResult := 0;
  if Exec('powershell.exe', PSCommand, '', SW_HIDE, ewWaitUntilTerminated, ExecResult) and (ExecResult = 0) then
  begin
    Result := True;
  end
  else
  begin
    ErrorMsg := 'Download failed (PowerShell exit code: ' + IntToStr(ExecResult) + ').';
  end;
end;

function ExtractFFmpegExecutables(const ArchiveFile, DestDir: String; var ErrorMsg: String): Boolean;
var
  ResultCode: Integer;
  PSCommand: String;
begin
  Result := False;
  WizardForm.StatusLabel.Caption := 'Extracting ffmpeg.exe and ffprobe.exe...';
  WizardForm.FilenameLabel.Caption := ArchiveFile;
  WizardForm.ProgressGauge.Style := npbstMarquee;
  WizardForm.Update;

  // Use native .NET ZipFile via PowerShell to extract only ffmpeg.exe and ffprobe.exe directly into DestDir
  PSCommand := '-NoProfile -ExecutionPolicy Bypass -Command "' +
    'Add-Type -AssemblyName System.IO.Compression.FileSystem; ' +
    '$zip = [System.IO.Compression.ZipFile]::OpenRead(''' + ArchiveFile + '''); ' +
    'foreach ($entry in $zip.Entries) { ' +
    '  if ($entry.Name -eq ''ffmpeg.exe'' -or $entry.Name -eq ''ffprobe.exe'') { ' +
    '    $dest = Join-Path ''' + DestDir + ''' $entry.Name; ' +
    '    [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $dest, $true); ' +
    '  } ' +
    '}; ' +
    '$zip.Dispose()"';

  ResultCode := 0;
  if Exec('powershell.exe', PSCommand, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    if ResultCode = 0 then
    begin
      if FileExists(AddBackslash(DestDir) + 'ffmpeg.exe') and FileExists(AddBackslash(DestDir) + 'ffprobe.exe') then
      begin
        Result := True;
      end
      else
      begin
        ErrorMsg := 'Extraction finished but ffmpeg.exe or ffprobe.exe was not found in destination.';
      end;
    end
    else
    begin
      ErrorMsg := 'ZIP extraction failed with PowerShell exit code: ' + IntToStr(ResultCode);
    end;
  end
  else
  begin
    ErrorMsg := 'Could not execute PowerShell to extract ZIP archive.';
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  FFmpegZip, FFmpegDir, ErrorMsg: String;
  Success: Boolean;
begin
  if CurStep = ssInstall then
  begin
    FFmpegDir := ExpandConstant('{app}\ffmpeg');
    ForceDirectories(FFmpegDir);

    FFmpegZip := ExpandConstant('{tmp}\ffmpeg.zip');
    
    Success := DownloadFFmpegNative('{#FFmpegUrl}', FFmpegZip, ErrorMsg);
    if Success then
      Success := ExtractFFmpegExecutables(FFmpegZip, FFmpegDir, ErrorMsg);

    if not Success then
    begin
      MsgBox('FFmpeg setup warning: ' + ErrorMsg + #13#10 + #13#10 +
             'Audio processing features may be unavailable until FFmpeg is manually installed.', mbInformation, MB_OK);
    end
    else
    begin
      Log('FFmpeg downloaded and extracted successfully to ' + FFmpegDir);
    end;

    DeleteFile(FFmpegZip);
    
    // Reset progress gauge to normal for remaining setup tasks
    WizardForm.ProgressGauge.Style := npbstNormal;
    WizardForm.StatusLabel.Caption := 'Completing installation...';
    WizardForm.FilenameLabel.Caption := '';
    WizardForm.Update;
  end
  else if CurStep = ssPostInstall then
  begin
    Log('ESP32 Wrangler successfully installed.');
  end;
end;
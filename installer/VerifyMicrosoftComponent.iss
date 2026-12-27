{ Inno Setup 6 runs the installer as a 32-bit process, also in x64 install mode.
  WINTRUST_ACTION_GENERIC_VERIFY_V2 validates the file and Windows trust chain.
  Read the signer from that verified chain, not the file's version strings. }
type
  TTrustFile = record
    Size, Path, Handle, Subject: LongWord;
  end;
  TChainParameters = record
    Size, Flags, Extra: LongWord;
  end;
  TChainResult = record
    Size, Error, ChainIndex, ElementIndex, Extra: LongWord;
  end;
  TTrustData = record
    Size, Callback, Client, UI, Revocation, Choice, FileInfo, Action,
    State, Context, Flags, UIContext, Settings: LongWord;
  end;

function AllocTrustBuffer(Flags, Size: LongWord): LongWord;
  external 'LocalAlloc@kernel32.dll stdcall';
function FreeTrustBuffer(Memory: LongWord): LongWord;
  external 'LocalFree@kernel32.dll stdcall';
procedure CopyTrustPath(Dest: LongWord; Source: String; Size: LongWord);
  external 'RtlMoveMemory@kernel32.dll stdcall';
procedure CopyTrustInfo(Dest: LongWord; var Source: TTrustFile; Size: LongWord);
  external 'RtlMoveMemory@kernel32.dll stdcall';
procedure ReadCertContext(var Dest: LongWord; Source, Size: LongWord);
  external 'RtlMoveMemory@kernel32.dll stdcall';
function WinVerifyTrust(Window: LongWord; var Policy: TGUID; var Data: TTrustData): Integer;
  external 'WinVerifyTrust@wintrust.dll stdcall delayload';
function TrustProvider(State: LongWord): LongWord;
  external 'WTHelperProvDataFromStateData@wintrust.dll stdcall delayload';
function TrustSigner(Provider: LongWord; Index: LongWord; CounterSigner: Integer; CounterIndex: LongWord): LongWord;
  external 'WTHelperGetProvSignerFromChain@wintrust.dll stdcall delayload';
function TrustCertificate(Signer: LongWord; Index: LongWord): LongWord;
  external 'WTHelperGetProvCertFromChain@wintrust.dll stdcall delayload';
function TrustName(Cert, NameType, Flags, Param: LongWord; Name: String; Capacity: LongWord): LongWord;
  external 'CertGetNameStringW@crypt32.dll stdcall delayload';

function MicrosoftRootPolicy(Policy, Chain: LongWord; var Parameters: TChainParameters;
  var Status: TChainResult): Integer;
  external 'CertVerifyCertificateChainPolicy@crypt32.dll stdcall delayload';
function OpenComponentDirectory(Path: String; Access, Sharing: DWORD; Security: THandle;
  Disposition, Flags: DWORD; Template: THandle): THandle;
  external 'CreateFileW@kernel32.dll stdcall';
function CloseComponentDirectory(Handle: THandle): Integer;
  external 'CloseHandle@kernel32.dll stdcall';
function ComponentAttributes(Path: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';
function ComponentPath(Handle: THandle; Path: String; Capacity, Flags: LongWord): LongWord;
  external 'GetFinalPathNameByHandleW@kernel32.dll stdcall';
function ComponentVersionSize(Path: String; var Ignored: LongWord): LongWord;
  external 'GetFileVersionInfoSizeW@version.dll stdcall delayload';
function ComponentVersion(Path: String; Ignored, Size, Buffer: LongWord): Integer;
  external 'GetFileVersionInfoW@version.dll stdcall delayload';
function ComponentVersionValue(Buffer: LongWord; Key: String; var Value, Size: LongWord): Integer;
  external 'VerQueryValueW@version.dll stdcall delayload';
procedure CopyVersionText(Dest: String; Source, Size: LongWord);
  external 'RtlMoveMemory@kernel32.dll stdcall';

function HasMicrosoftRoot(Signer: LongWord): Boolean;
var
  Chain, Size: LongWord;
  Parameters: TChainParameters;
  Status: TChainResult;
begin
  Result := False;
  { 32-bit CRYPT_PROVIDER_SGNR.pChainContext as defined by wintrust.h. }
  ReadCertContext(Size, Signer, 4);
  if Size < 44 then Exit;
  ReadCertContext(Chain, Signer + 40, 4);
  if Chain = 0 then Exit;
  Parameters.Size := 12;
  { The signed VC++ redistributable and Edge installer use the Microsoft
    application root, not the OS product root. Disable flight/test roots. }
  Parameters.Flags := $60000; { CHECK_APPLICATION_ROOT or DISABLE_FLIGHT_ROOT }
  Status.Size := 20;
  { CERT_CHAIN_POLICY_MICROSOFT_ROOT on the same signer validated by WinTrust. }
  Result := (MicrosoftRootPolicy(7, Chain, Parameters, Status) <> 0) and (Status.Error = 0);
end;

var
  ComponentDirectories: array of THandle;

procedure ReleaseComponentDirectories;
var I: Integer;
begin
  for I := GetArrayLength(ComponentDirectories) - 1 downto 0 do
    CloseComponentDirectory(ComponentDirectories[I]);
  SetArrayLength(ComponentDirectories, 0);
end;

{ Deny directory deletion/rename during the path-based launcher handoff. }
function HoldComponentDirectories(const FileName: String): Boolean;
var
  I, N: Integer;
  Part: String;
  Dir: THandle;
begin
  Result := False;
  if (Length(FileName) < 4) or (Copy(FileName, 2, 2) <> ':\') then Exit;
  for I := 4 to Length(FileName) do
    if FileName[I] = '\' then begin
      Part := Copy(FileName, 1, I - 1);
      Dir := OpenComponentDirectory(Part, 0, 3, 0, 3, $02200000, 0);
      if Dir = THandle(-1) then Exit;
      N := GetArrayLength(ComponentDirectories);
      SetArrayLength(ComponentDirectories, N + 1);
      ComponentDirectories[N] := Dir;
      if (ComponentAttributes(Part) and $400) <> 0 then Exit;
    end;
  Result := True;
end;

function MatchesComponentPath(const FileName: String; FileHandle: THandle): Boolean;
var
  Part, Resolved: String;
  Size, Flags: LongWord;
begin
  Result := False;
  Part := FileName;
  if (Length(Part) < 4) or (Copy(Part, 2, 2) <> ':\') then Exit;
  while Length(Part) > 3 do begin
    Flags := ComponentAttributes(Part);
    if (Flags = $FFFFFFFF) or ((Flags and $400) <> 0) then Exit; { FILE_ATTRIBUTE_REPARSE_POINT }
    Part := ExtractFileDir(Part);
  end;
  SetLength(Resolved, 32768);
  Size := ComponentPath(FileHandle, Resolved, Length(Resolved), 0);
  if (Size = 0) or (Size >= 32768) then Exit;
  SetLength(Resolved, Size);
  Result := CompareText(Resolved, '\\?\' + FileName) = 0;
end;

function SignedComponentName(const FileName: String): String;
var
  Buffer, Size, Value, Pair, Ignored: LongWord;
  Key: String;
begin
  Result := '';
  Size := ComponentVersionSize(FileName, Ignored);
  if (Size = 0) or (Size > 1048576) then Exit;
  Buffer := AllocTrustBuffer(64, Size);
  if Buffer = 0 then Exit;
  try
    if ComponentVersion(FileName, 0, Size, Buffer) = 0 then Exit;
    if ComponentVersionValue(Buffer, '\VarFileInfo\Translation', Value, Size) = 0 then Exit;
    if (Value = 0) or (Size < 4) then Exit;
    ReadCertContext(Pair, Value, 4);
    Key := Format('\StringFileInfo\%.4x%.4x\OriginalFilename', [Pair and $FFFF, Pair shr 16]);
    if ComponentVersionValue(Buffer, Key, Value, Size) = 0 then Exit;
    if (Value = 0) or (Size < 2) or (Size > 256) then Exit;
    SetLength(Result, Size - 1);
    CopyVersionText(Result, Value, (Size - 1) * 2);
  finally
    FreeTrustBuffer(Buffer);
  end;
end;

function IsExpectedComponent(const FileName: String): Boolean;
var
  Original: String;
begin
  Original := SignedComponentName(FileName);
  Result := False;
  if CompareText(FileName, ExpandConstant('{tmp}\' + VCRedistFileName)) = 0 then
    Result := (CompareText(Original, VCRedistFileName) = 0) and
              (GetSHA256OfFile(FileName) = VCRedistDigest)
  else if CompareText(FileName, ExpandConstant('{tmp}\' + WebView2FileName)) = 0 then
    Result := ((CompareText(Original, WebView2FileName) = 0) or
               (CompareText(Original, 'MicrosoftEdgeUpdateSetup.exe') = 0)) and
              (GetSHA256OfFile(FileName) = WebView2Digest);
end;

function MicrosoftSigner(State: LongWord): Boolean;
var
  Provider, Signer, Cert, Context, Size: LongWord;
  Name: String;
begin
  Result := False;
  if State = 0 then Exit;
  Provider := TrustProvider(State);
  if Provider = 0 then Exit;
  Signer := TrustSigner(Provider, 0, 0, 0);
  if Signer = 0 then Exit;
  if not HasMicrosoftRoot(Signer) then Exit;
  Cert := TrustCertificate(Signer, 0);
  if Cert = 0 then Exit;
  { CRYPT_PROVIDER_CERT starts with cbStruct followed by pCert. }
  ReadCertContext(Context, Cert + 4, 4);
  if Context = 0 then Exit;
  SetLength(Name, 256);
  Size := TrustName(Context, 4, 0, 0, Name, Length(Name));
  if (Size < 2) or (Size > 256) then Exit;
  SetLength(Name, Size - 1);
  Result := Name = 'Microsoft Corporation';
end;

function IsMicrosoftPrerequisite(const FileName: String; FileHandle: THandle): Boolean;
var
  Policy: TGUID;
  Info: TTrustFile;
  Data: TTrustData;
  Size: LongWord;
begin
  Result := False;
  if not FileExists(FileName) then Exit;
  try
    Policy := StringToGUID('{00AAC56B-CD44-11D0-8CC2-00C04FC295EE}');
    Info.Size := 16;
    Info.Handle := FileHandle;
    Size := (Length(FileName) + 1) * 2;
    Info.Path := AllocTrustBuffer(64, Size);
    if Info.Path = 0 then Exit;
    try
      CopyTrustPath(Info.Path, FileName, Size);
      Data.Size := 52;
      Data.UI := 2; { WTD_UI_NONE }
      Data.Choice := 1; { WTD_CHOICE_FILE }
      Data.Action := 1; { WTD_STATEACTION_VERIFY }
      Data.Revocation := 1; { WTD_REVOKE_WHOLECHAIN }
      Data.Flags := $80; { WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT }
      Data.FileInfo := AllocTrustBuffer(64, Info.Size);
      if Data.FileInfo = 0 then Exit;
      try
        CopyTrustInfo(Data.FileInfo, Info, Info.Size);
        try
          if WinVerifyTrust($FFFFFFFF, Policy, Data) = 0 then
            Result := MicrosoftSigner(Data.State);
        finally
          Data.Action := 2; { WTD_STATEACTION_CLOSE }
          WinVerifyTrust($FFFFFFFF, Policy, Data);
        end;
      finally
        FreeTrustBuffer(Data.FileInfo);
      end;
    finally
      FreeTrustBuffer(Info.Path);
    end;
  except
    Log('Cannot verify component: ' + GetExceptionMessage);
    Result := False;
  end;
end;

{ Hold the same file read-only from verification through launch. }
function OpenVerifiedComponent(const FileName: String): TFileStream;
begin
  Result := nil;
  try
    if not HoldComponentDirectories(FileName) then begin
      ReleaseComponentDirectories;
      Log('Skipping redirected or unavailable component path.');
      Exit;
    end;
    Result := TFileStream.Create(FileName, fmOpenRead or fmShareDenyWrite);
    if MatchesComponentPath(FileName, Result.Handle) and
       IsMicrosoftPrerequisite(FileName, Result.Handle) and
       IsExpectedComponent(FileName) and MatchesComponentPath(FileName, Result.Handle) then Exit;
    Log('Skipping unverified Microsoft component: ' + FileName);
  except
    Log('Skipping unavailable Microsoft component: ' + GetExceptionMessage);
  end;
  if Result <> nil then Result.Free;
  ReleaseComponentDirectories;
  Result := nil;
end;

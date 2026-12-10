; Tests for build/userpath.iss (the installer's "Add to PATH" helpers).
; They run on a scratch registry key (HKCU\Software\DismantleUserPathTest), never on the real PATH,
; and write the results to the file given with /result=. Nothing is installed.
;
;   ISCC.exe /O<out> build\test-userpath.iss
;   <out>\test-userpath.exe /VERYSILENT /result=<file>      (then read <file>; last line: "N failed")

#define Key "Software\DismantleUserPathTest"

[Setup]
AppName=Dismantle PATH helper tests
AppVersion=1
DefaultDirName={tmp}\unused
PrivilegesRequired=lowest
OutputBaseFilename=test-userpath
Uninstallable=no
CreateAppDir=no

[Code]
#include "userpath.iss"

var
  Report: String;
  Failed: Integer;

procedure Expect(Name, Expected: String);
var
  Actual: String;
begin
  if not RegQueryStringValue(HKEY_CURRENT_USER, '{#Key}', 'Path', Actual) then Actual := '<no value>';
  if Actual = Expected then
    Report := Report + 'pass ' + Name + #13#10
  else
  begin
    Report := Report + 'FAIL ' + Name + ': expected "' + Expected + '", got "' + Actual + '"' + #13#10;
    Failed := Failed + 1;
  end;
end;

procedure SetPath(Value: String);
begin
  RegWriteExpandStringValue(HKEY_CURRENT_USER, '{#Key}', 'Path', Value);
end;

function InitializeSetup(): Boolean;
begin
  RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, '{#Key}');
  AddToUserPath('{#Key}', 'C:\App');           Expect('add when there is no Path value', 'C:\App');
  AddToUserPath('{#Key}', 'c:\app');           Expect('no duplicate (letter case ignored)', 'C:\App');
  RemoveFromUserPath('{#Key}', 'C:\App');      Expect('remove the only entry', '');
  SetPath('C:\A;C:\B');
  AddToUserPath('{#Key}', 'C:\App');           Expect('append to a list', 'C:\A;C:\B;C:\App');
  RemoveFromUserPath('{#Key}', 'C:\App');      Expect('remove the last entry', 'C:\A;C:\B');
  SetPath('C:\A;');
  AddToUserPath('{#Key}', 'C:\App');           Expect('append after a trailing ;', 'C:\A;C:\App');
  SetPath('C:\App;C:\A;C:\Apps');
  RemoveFromUserPath('{#Key}', 'C:\App');      Expect('remove the first entry, keep a similar one', 'C:\A;C:\Apps');
  SetPath('C:\A;C:\App;C:\B');
  RemoveFromUserPath('{#Key}', 'C:\App');      Expect('remove a middle entry', 'C:\A;C:\B');
  SetPath('%USERPROFILE%\bin;C:\B');
  AddToUserPath('{#Key}', 'C:\App');           Expect('keep %variables% unexpanded', '%USERPROFILE%\bin;C:\B;C:\App');
  RemoveFromUserPath('{#Key}', 'C:\Missing');  Expect('removing a missing entry changes nothing', '%USERPROFILE%\bin;C:\B;C:\App');
  RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, '{#Key}');
  SaveStringToFile(ExpandConstant('{param:result}'), Report + IntToStr(Failed) + ' failed' + #13#10, False);
  Result := False;
end;

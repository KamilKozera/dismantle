// PATH helpers for the installer, included in the [Code] section of installer.iss (Pascal comments only here).
// They work on a per-user value HKCU\<Key>\Path, so build/test-userpath.iss can test them on a scratch key.

{ Is Dir one of the entries of a ';'-separated path list (case-insensitive)? }
function PathListContains(PathList, Dir: String): Boolean;
begin
  Result := Pos(';' + Uppercase(Dir) + ';', ';' + Uppercase(PathList) + ';') > 0;
end;

{ Append Dir to HKCU\<Key>\Path unless it is already there. }
procedure AddToUserPath(Key, Dir: String);
var
  PathList: String;
begin
  if not RegQueryStringValue(HKEY_CURRENT_USER, Key, 'Path', PathList) then PathList := '';
  if PathListContains(PathList, Dir) then Exit;
  if (PathList <> '') and (Copy(PathList, Length(PathList), 1) <> ';') then PathList := PathList + ';';
  RegWriteExpandStringValue(HKEY_CURRENT_USER, Key, 'Path', PathList + Dir);
end;

{ Remove Dir from HKCU\<Key>\Path (only that entry; the rest stays as it was). }
procedure RemoveFromUserPath(Key, Dir: String);
var
  PathList, Padded: String;
  P: Integer;
begin
  if not RegQueryStringValue(HKEY_CURRENT_USER, Key, 'Path', PathList) then Exit;
  Padded := ';' + PathList + ';';
  P := Pos(';' + Uppercase(Dir) + ';', Uppercase(Padded));
  if P = 0 then Exit;
  Delete(Padded, P, Length(Dir) + 1);
  RegWriteExpandStringValue(HKEY_CURRENT_USER, Key, 'Path', Copy(Padded, 2, Length(Padded) - 2));
end;

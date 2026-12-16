// Both editions ship native files with the same names. Check custom and silent
// installation paths as well as the normal wizard selection.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Destination: String;
  OtherFolder: String;
  OtherExe: String;
begin
  Result := '';
  Destination := RemoveBackslashUnlessRoot(ExpandFileName(WizardDirValue));
#ifdef InstallingReworked
  OtherFolder := ExpandConstant('{autopf}\ElkaSoft\VoiceMeeter FX Host');
  OtherExe := 'Elka.VoiceMeeterFxHost.App.exe';
#else
  OtherFolder := ExpandConstant('{autopf}\ElkaSoft\VoiceMeeter FX Host Reworked');
  OtherExe := 'Elka.VoiceMeeterFxHost.Reworked.exe';
#endif
  if (CompareText(Destination, OtherFolder) = 0) or FileExists(AddBackslash(Destination) + OtherExe) then
    Result := 'This folder belongs to the other FX Host edition. Select a separate installation folder.';
end;

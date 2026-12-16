[CmdletBinding()]
param()
$ErrorActionPreference = "Stop"

$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$project = Join-Path $root "src\app-wpf\Elka.VoiceMeeterFxHost.App.csproj"
$version = ([xml](Get-Content $project -Raw)).SelectSingleNode("/Project/PropertyGroup/Version").InnerText
$publish = Join-Path $root "artifacts\publish\Reworked\win-x64"
$single = Join-Path $root "artifacts\publish\Reworked\win-x64-singlefile"
$output = Join-Path $root "artifacts\reworked"
$build = Join-Path $root "artifacts\publish\Reworked\build"
$installer = Join-Path $root "installer\ElkaFxHostReworked.iss"
$iscc = @("C:\Program Files (x86)\Inno Setup 6\ISCC.exe", "C:\Program Files\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (!$iscc) { $iscc = (Get-Command ISCC.exe -ErrorAction Stop).Source }

$name = "Elka.VoiceMeeterFxHost.Reworked"
$exe = Join-Path $output "ElkaFxHostReworked.exe"
$zip = Join-Path $output "ElkaFxHostReworked-win-x64-framework-dependent.zip"
$setup = Join-Path $output "ElkaFxHostReworkedSetup-v$version.exe"
$sums = Join-Path $output "SHA256SUMS-reworked-v$version.txt"
New-Item -ItemType Directory -Force -Path $output | Out-Null

# Keep both builds away from the VS output and from the signed release folders.
$common = @("-c", "Reworked", "-r", "win-x64", "--self-contained", "false",
    "-p:BaseOutputPath=$build", "-p:Optimize=true", "-p:DebugType=None", "-p:DebugSymbols=false",
    "-p:IncludeSourceRevisionInInformationalVersion=false", "-p:ElkaCreateReleaseArtifacts=false",
    "-p:ElkaUploadGitHubRelease=false")
dotnet publish $project @common -o $publish -p:PublishSingleFile=false
if ($LASTEXITCODE) { throw "Reworked folder publish failed." }
dotnet publish $project @common -o $single -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:IncludeAllContentForSelfExtract=true
if ($LASTEXITCODE) { throw "Reworked single-file publish failed." }
$bundle = Get-Item -LiteralPath (Join-Path $single "$name.exe")
if ($bundle.Length -lt 1000000 -or $bundle.VersionInfo.FileVersion -ne $version) {
    throw "Unexpected Reworked bundle size or version."
}
Copy-Item -LiteralPath $bundle.FullName -Destination $exe -Force

# Use the installer's exact payload, even if the publish directory has stale files.
$payload = @("$name.exe", "$name.dll", "$name.deps.json", "$name.runtimeconfig.json",
    "ElkaVoiceMeeterFxHost.Native.dll", "ElkaVoiceMeeterFxHost.RealtimeCore.dll") |
    ForEach-Object { (Get-Item -LiteralPath (Join-Path $publish $_)).FullName }
Compress-Archive -LiteralPath $payload -DestinationPath $zip -Force
& $iscc /Qp $installer "/DAppVersion=$version" "/DRepoRoot=$root" "/DSourceDir=$publish" "/DOutputDir=$output"
if ($LASTEXITCODE) { throw "Reworked installer build failed." }
$files = Get-Item -LiteralPath $exe, $zip, $setup
$files | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
} | Set-Content -LiteralPath $sums -Encoding ascii
$files
Get-Item -LiteralPath $sums

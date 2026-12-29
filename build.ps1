# Makes RadioBridge.exe with the compiler that is a part of Windows.   -Test makes and runs its tests instead
# -Site: the website that the program signs in at, such as https://plan.example. Without it the program asks for it.
param([switch]$Test, [string]$Site = '', [string]$Out = (Join-Path $PSScriptRoot 'out'))
$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
# It is made in a folder of its own on this computer, because the compiler trips over slow network drives.
$work = Join-Path $env:TEMP "RadioBridge-$PID"
New-Item -ItemType Directory -Force $Out, $work | Out-Null
# 618: Concentus would like its newer functions to be used, which this compiler does not know.
$libraries = Get-ChildItem (Join-Path $PSScriptRoot 'lib\*.dll')
$with = @('/nologo', '/warnaserror', '/nowarn:618', '/optimize', '/r:System.Web.Extensions.dll', '/r:System.Security.dll', "/r:$(Join-Path (Split-Path $csc) 'WPF\System.Speech.dll')") + ($libraries | ForEach-Object { "/r:$($_.FullName)"; "/resource:$($_.FullName),$($_.Name)" })
$core = 'Start', 'Sound', 'Radio', 'Texts', 'Speech', 'Line', 'Devices' | ForEach-Object { Join-Path $PSScriptRoot "src\$_.cs" }
if ($Test) {
    $exe = Join-Path $work 'radio-test.exe'
    & $csc $with /define:TEST "/out:$exe" $core (Join-Path $PSScriptRoot 'src\Test.cs')
    if ($LASTEXITCODE) { exit 1 }
    Copy-Item $exe $Out
    & $exe
    $code = $LASTEXITCODE
    Remove-Item -Recurse $work
    exit $code
}
if ($Site) {
    if ($Site -notmatch '^https?://[a-z0-9.:-]+$') { throw 'The website must be like https://plan.example, without anything after it.' }
    [IO.File]::WriteAllText("$work\site", $Site)
    $with += "/resource:$work\site,site"
}
$exe = Join-Path $work 'RadioBridge.exe'
& $csc $with /target:winexe "/out:$exe" $core (Join-Path $PSScriptRoot 'src\Window.cs')
if ($LASTEXITCODE) { exit 1 }
Copy-Item $exe $Out
Remove-Item -Recurse $work
Join-Path $Out 'RadioBridge.exe'

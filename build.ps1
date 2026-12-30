param([switch]$Test, [string]$Sample)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
$out = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Force -Path $out | Out-Null
& "$PSScriptRoot\assets\icon.ps1" "$out\app.ico"
$options = @('/nologo', '/optimize+', '/codepage:65001', '/platform:anycpu',
    "/lib:$framework\WPF", '/r:WindowsBase.dll,PresentationCore.dll,PresentationFramework.dll,System.Xaml.dll',
    '/r:System.Net.Http.dll,System.Web.Extensions.dll,System.IO.Compression.dll,System.Windows.Forms.dll',
    "/resource:$PSScriptRoot\LICENSE,LICENSE",
    "/resource:$PSScriptRoot\assets\update-key.xml,update-key.xml", "/resource:$out\app.ico,app.ico", "/resource:$PSScriptRoot\src\Main.xaml,Main.xaml")
$sources = (Get-ChildItem "$PSScriptRoot\src\*.cs").FullName
& $csc @options /target:winexe "/win32icon:$out\app.ico" "/out:$out\CollaNoteViewer.exe" @sources
if ($LASTEXITCODE) { throw 'Compilation failed' }
if ($Test) {
    & $csc @options /target:exe /main:CollaViewer.Tests "/out:$out\Tests.exe" @sources "$PSScriptRoot\tests\Tests.cs"
    if ($LASTEXITCODE) { throw 'Test compilation failed' }
    & "$out\Tests.exe" $Sample
    if ($LASTEXITCODE) { throw 'Tests failed' }
}

param([switch]$Test, [string]$Sample)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
$winmd = Join-Path $env:WINDIR 'System32\WinMetadata'
$out = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Force -Path $out | Out-Null
& "$PSScriptRoot\assets\icon.ps1" "$out\app.ico"
$options = @('/nologo', '/optimize+', '/codepage:65001', '/platform:anycpu',
    "/lib:$framework\WPF", '/r:WindowsBase.dll,PresentationCore.dll,PresentationFramework.dll,System.Xaml.dll',
    '/r:System.Net.Http.dll,System.Web.Extensions.dll,System.IO.Compression.dll,System.IO.Compression.FileSystem.dll,ReachFramework.dll,System.Printing.dll',
    # The PDF renderer ships with Windows. These describe it to the compiler.
    "/r:$winmd\Windows.Data.winmd,$winmd\Windows.Foundation.winmd,$winmd\Windows.Storage.winmd",
    "/r:$framework\System.Runtime.dll,$framework\System.Runtime.InteropServices.WindowsRuntime.dll,$framework\System.Runtime.WindowsRuntime.dll",
    "/resource:$PSScriptRoot\LICENSE,LICENSE",
    "/resource:$PSScriptRoot\assets\update-key.xml,update-key.xml", "/resource:$out\app.ico,app.ico", "/resource:$PSScriptRoot\src\Main.xaml,Main.xaml")
$sources = (Get-ChildItem "$PSScriptRoot\src\*.cs").FullName
& $csc @options /target:winexe "/win32icon:$out\app.ico" "/win32manifest:$PSScriptRoot\assets\app.manifest" "/out:$out\CollaNoteViewer.exe" @sources
if ($LASTEXITCODE) { throw 'Compilation failed' }
if ($Test) {
    & $csc @options /target:exe /main:CollaViewer.Tests "/out:$out\Tests.exe" @sources (Get-ChildItem "$PSScriptRoot\tests\*.cs").FullName
    if ($LASTEXITCODE) { throw 'Test compilation failed' }
    # Groups are independent, so run them side by side.
    $groups = @('app', 'live', 'window', 'folders', 'pdf', 'export', 'navigation')
    if ($Sample) { $groups += 'sample' }
    $runs = foreach ($group in $groups) {
        $start = [Diagnostics.ProcessStartInfo]::new("$out\Tests.exe", "$group `"$Sample`"")
        $start.UseShellExecute = $false
        $start.RedirectStandardOutput = $start.RedirectStandardError = $true
        $process = [Diagnostics.Process]::Start($start)
        [pscustomobject]@{ Name = $group; Process = $process
            Output = $process.StandardOutput.ReadToEndAsync(); Errors = $process.StandardError.ReadToEndAsync() }
    }
    $failed = foreach ($run in $runs) {
        if (-not $run.Process.WaitForExit(120000)) { $run.Process.Kill() }
        $run.Process.WaitForExit()
        Write-Host "[$($run.Name)]"
        Write-Host $run.Output.Result.TrimEnd()
        if ($run.Process.ExitCode) { Write-Host $run.Errors.Result; $run.Name }
    }
    if ($failed) { throw "Tests failed: $($failed -join ', ')" }
}

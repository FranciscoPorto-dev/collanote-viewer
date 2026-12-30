param([switch]$InitializeKey)
$ErrorActionPreference = 'Stop'
$publicKey = Join-Path $PSScriptRoot 'assets\update-key.xml'
$settings = [Security.Cryptography.CspParameters]::new(24)
$settings.KeyContainerName = 'CollaNoteViewer.UpdateSigning.v1'
if ($InitializeKey) {
    if (Test-Path $publicKey) { throw 'A public key already exists.' }
} else {
    $settings.Flags = [Security.Cryptography.CspProviderFlags]::UseExistingKey
}
$key = [Security.Cryptography.RSACryptoServiceProvider]::new(3072, $settings)
try {
    if ($InitializeKey) {
        [IO.File]::WriteAllText($publicKey, $key.ToXmlString($false))
        return
    }
    if ($key.ToXmlString($false) -ne [IO.File]::ReadAllText($publicKey).Trim()) {
        throw 'This Windows account does not hold the matching release key.'
    }
    & "$PSScriptRoot\build.ps1" -Test
    $exe = Join-Path $PSScriptRoot 'build\CollaNoteViewer.exe'
    $version = [Reflection.AssemblyName]::GetAssemblyName($exe).Version.ToString(3)
    $signature = $key.SignData([IO.File]::ReadAllBytes($exe), 'SHA256')
    $manifest = @{ version = $version; signature = [Convert]::ToBase64String($signature) }
    [IO.File]::WriteAllText("$PSScriptRoot\build\update.json", ($manifest | ConvertTo-Json))
    Write-Output "Release v$version ready in build"
} finally { $key.Dispose() }

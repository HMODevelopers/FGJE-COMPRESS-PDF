$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$projectXml = [xml](Get-Content -LiteralPath (Join-Path $projectRoot 'desktop/ComprimePDF.csproj') -Raw)
$version = $projectXml.Project.PropertyGroup.Version
$installer = Join-Path $projectRoot "artifacts/FGJE-Compress-PDF-Setup-$version.exe"
$testDirectory = [IO.Path]::GetFullPath((Join-Path $projectRoot 'artifacts/install-smoke'))
$artifactsDirectory = [IO.Path]::GetFullPath((Join-Path $projectRoot 'artifacts')) + [IO.Path]::DirectorySeparatorChar
if (-not $testDirectory.StartsWith($artifactsDirectory, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'El destino de prueba debe estar dentro de artifacts.'
}
$registryPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{11E211A8-6E2A-4B0C-ABDE-F588EF0511F3}_is1'
if (Test-Path -LiteralPath $registryPath) {
    throw 'La aplicacion ya esta instalada para este usuario. No se modificara esa instalacion.'
}
if (Test-Path -LiteralPath $testDirectory) { throw 'El directorio de prueba ya existe. Usa un entorno de prueba limpio.' }
if (-not (Test-Path -LiteralPath $installer)) { throw 'Primero genera el instalador.' }
$installLog = Join-Path $projectRoot 'artifacts/install-smoke.log'
$uninstallLog = Join-Path $projectRoot 'artifacts/uninstall-smoke.log'
$setupProcess = Start-Process -FilePath $installer -ArgumentList @(
    '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOICONS', '/TASKS=""',
    "/DIR=`"$testDirectory`"", "/LOG=`"$installLog`""
) -WindowStyle Hidden -Wait -PassThru
if ($setupProcess.ExitCode -ne 0) { throw "Fallo de instalacion: $($setupProcess.ExitCode). Consulta $installLog" }

try {
    if (-not (Test-Path -LiteralPath (Join-Path $testDirectory 'ComprimePDF.exe'))) { throw 'Falta el ejecutable instalado.' }
    if (-not (Test-Path -LiteralPath (Join-Path $testDirectory 'third_party/THIRD_PARTY_NOTICES.md'))) { throw 'Faltan los avisos de terceros.' }
    foreach ($licenseName in @('PDFsharp-LICENSE.txt', 'Microsoft-Logging-LICENSE.txt', 'Microsoft-DependencyInjection-LICENSE.txt')) {
        if (-not (Test-Path -LiteralPath (Join-Path $testDirectory "third_party/$licenseName"))) { throw "Falta la licencia $licenseName." }
    }
    $registration = Get-ItemProperty -LiteralPath $registryPath
    if ($registration.DisplayVersion -ne $version) { throw 'Version incorrecta en Aplicaciones instaladas.' }
    if ([IO.Path]::GetFullPath($registration.InstallLocation).TrimEnd('\') -ne $testDirectory.TrimEnd('\')) {
        throw 'El registro apunta a un destino inesperado.'
    }
    Write-Host 'PASS: ejecutable, avisos, licencias y registro de desinstalacion.'
}
finally {
    $uninstaller = Join-Path $testDirectory 'unins000.exe'
    if (Test-Path -LiteralPath $uninstaller) {
        $uninstallProcess = Start-Process -FilePath $uninstaller -ArgumentList @(
            '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$uninstallLog`""
        ) -WindowStyle Hidden -Wait -PassThru
        if ($uninstallProcess.ExitCode -ne 0) { throw "Fallo de desinstalacion: $($uninstallProcess.ExitCode)." }
    }
}
if (Test-Path -LiteralPath (Join-Path $testDirectory 'ComprimePDF.exe')) { throw 'No se retiro el ejecutable de prueba.' }
if (Test-Path -LiteralPath $registryPath) { throw 'No se retiro el registro de desinstalacion.' }
Write-Host 'PASS: desinstalacion sin documentos de usuario en el directorio de prueba.'

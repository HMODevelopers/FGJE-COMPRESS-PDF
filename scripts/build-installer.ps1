param(
    [string]$CompilerPath,
    [switch]$SkipPublish
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot

if (-not $CompilerPath) {
    $candidates = @(
        (Join-Path $projectRoot '.build-tools/inno/ISCC.exe'),
        "${env:ProgramFiles}/Inno Setup 7/ISCC.exe",
        "${env:ProgramFiles(x86)}/Inno Setup 6/ISCC.exe"
    )
    $CompilerPath = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}

if (-not $CompilerPath) {
    # Official compiler, installed in portable mode inside the ignored workspace directory.
    $toolsDirectory = Join-Path $projectRoot '.build-tools'
    New-Item -ItemType Directory -Path $toolsDirectory -Force | Out-Null
    $compilerInstaller = Join-Path $toolsDirectory 'innosetup-7.1.1-x64.exe'
    Invoke-WebRequest -Uri 'https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/innosetup-7.1.1-x64.exe' -OutFile $compilerInstaller
    $signature = Get-AuthenticodeSignature -LiteralPath $compilerInstaller
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Pyrsys B\.V\.') {
        throw 'No se pudo verificar la firma oficial de Inno Setup. No se ejecutara el archivo.'
    }
    $portableDirectory = Join-Path $toolsDirectory 'inno'
    $setupProcess = Start-Process -FilePath $compilerInstaller -ArgumentList @(
        '/PORTABLE=1', '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-',
        "/DIR=`"$portableDirectory`""
    ) -WindowStyle Hidden -Wait -PassThru
    if ($setupProcess.ExitCode -ne 0) { throw "Inno Setup devolvio $($setupProcess.ExitCode)." }
    $CompilerPath = Join-Path $portableDirectory 'ISCC.exe'
}

if (-not (Test-Path -LiteralPath $CompilerPath)) { throw 'No se encontro ISCC.exe.' }

if (-not $SkipPublish) {
    & dotnet publish (Join-Path $projectRoot 'desktop/ComprimePDF.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o (Join-Path $projectRoot 'release')
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo publicar la aplicacion.' }
}

if (-not (Test-Path -LiteralPath (Join-Path $projectRoot 'release/ComprimePDF.exe'))) {
    throw 'Falta release/ComprimePDF.exe. Ejecuta el script sin -SkipPublish.'
}
$projectXml = [xml](Get-Content -LiteralPath (Join-Path $projectRoot 'desktop/ComprimePDF.csproj') -Raw)
$appVersion = $projectXml.Project.PropertyGroup.Version
& $CompilerPath "/DAppVersion=$appVersion" (Join-Path $projectRoot 'installer/ComprimePDF.iss')
if ($LASTEXITCODE -ne 0) { throw 'No se pudo compilar el instalador.' }
Write-Host "Instalador generado en: $(Join-Path $projectRoot "artifacts/FGJE-Compress-PDF-Setup-$appVersion.exe")"

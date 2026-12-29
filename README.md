# FGJE COMPRESS PDF

Aplicación de escritorio para Windows que comprime archivos PDF localmente con Ghostscript. Versión 1.1.0: compresión por lotes, arrastrar y soltar, carpeta de destino, cancelación e instalador de Windows. Conserva los originales y evita sobrescribir resultados existentes.

## Estructura

- `desktop/`: aplicación WPF en C# y .NET 10.
- `tools/`: herramienta para generar el icono de la aplicación.
- `tests/`: verificación del servicio, integración con Ghostscript y controles WPF.
- `installer/`: definición del instalador de Windows con Inno Setup.
- `scripts/`: generación y verificación del instalador.
- `dist/`: versión web inicial.
- `release/`: salida de publicación local, excluida de Git.
- `artifacts/`: instalador, PDFs de prueba, capturas y logs locales, excluidos de Git.

## Compilar en Windows

1. Instalar el SDK de .NET 10.
2. Descargar el instalador de Windows x64 de Ghostscript 10.08.0 desde su [publicación oficial](https://github.com/ArtifexSoftware/ghostpdl-downloads/releases/tag/gs10080).
3. Guardarlo como `desktop/third_party/ghostscript-installer.exe`. Este archivo se incrusta como recurso al compilar y está excluido de Git.
4. Ejecutar desde la raíz del repositorio:

```powershell
dotnet build desktop/ComprimePDF.csproj
dotnet run --project desktop/ComprimePDF.csproj
```

Para ver cambios en el código o en XAML, guardar, cerrar la aplicación y ejecutar nuevamente `dotnet run`. El ejecutable de `release/` solo se actualiza al publicar.

## Generar el ejecutable

```powershell
dotnet publish desktop/ComprimePDF.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o release
```

El ejecutable resultante es `release/ComprimePDF.exe`. El instalador de Ghostscript queda incluido; la aplicación permite abrirlo cuando no detecta el motor instalado.

## Uso

1. Pulsar **Agregar PDFs** para seleccionar varios documentos, o arrastrarlos a la ventana. Se omiten archivos duplicados, carpetas y formatos distintos de PDF.
2. Elegir el nivel de compresión: conservadora, equilibrada o fuerte.
3. Guardar junto a cada original o seleccionar una carpeta de destino común.
4. Pulsar **Comprimir pendientes**. Cada fila muestra el estado y los tamaños original y final. Seleccionar una fila para ver los detalles y pulsar **Ver archivo** para localizar su resultado.

Los resultados usan el sufijo `-comprimido`; si ya existe el nombre se agrega un número. Un error en un PDF no detiene el resto del lote. Los resultados que pesan igual o más se conservan y se marcan **Sin reducción**, con el porcentaje real de aumento cuando corresponda.

**Cancelar** detiene el proceso actual y elimina su salida incompleta. Los archivos ya terminados se conservan y los pendientes se pueden reanudar. Cerrar la ventana durante una compresión también cancela el proceso y limpia la salida incompleta antes de salir.

Los controles para comprimir y cancelar permanecen visibles aunque se desplace la lista. **Quitar selección** y **Limpiar lista** retiran filas de la lista sin borrar archivos del disco. Para volver a comprimir un archivo terminado con otro nivel, quitarlo de la lista y agregarlo nuevamente.

## Generar el instalador de Windows

Desde PowerShell en la raíz del proyecto:

```powershell
./scripts/build-installer.ps1
```

El script publica la aplicación y genera `artifacts/FGJE-Compress-PDF-Setup-1.1.0.exe`. Si no encuentra Inno Setup 7 o 6, descarga la versión 7.1.1 desde su publicación oficial, comprueba su firma digital e instala el compilador en modo portátil dentro de `.build-tools/`. La primera ejecución necesita Internet. También se puede indicar un compilador existente mediante `-CompilerPath 'C:/ruta/ISCC.exe'`, o usar `-SkipPublish` para empaquetar una publicación ya generada.

El instalador está en español e instala para el usuario actual en `%LOCALAPPDATA%/Programs/FGJE Compress PDF`. Crea un acceso en el menú Inicio, ofrece un acceso opcional en el escritorio y registra la desinstalación en **Aplicaciones instaladas** de Windows. No requiere instalar .NET por separado. Ghostscript se instala desde el botón de la aplicación, con su propio asistente y permisos.

## Verificación

```powershell
dotnet run --project tests/ComprimePDF.Tests.csproj
./scripts/test-installer.ps1
```

La primera orden requiere Ghostscript instalado. Comprueba los tres perfiles con un PDF real y verifica nombres únicos, preservación de originales, resultados mayores, errores, cancelación, reanudación y controles WPF. Para los fallos y la cancelación utiliza un proceso de prueba controlado. Genera PDFs de prueba y capturas de la interfaz a distintos tamaños en `artifacts/verification-.../`.

La segunda orden instala y desinstala una copia en `artifacts/install-smoke`, sin crear accesos directos. Verifica el ejecutable, los avisos de terceros y el registro de desinstalación. Se detiene si ya existe una instalación de la aplicación para el usuario o si el directorio de prueba ya existe; deja los logs en `artifacts/`.

Los documentos se procesan en el equipo. Consultar los [avisos de componentes de terceros](desktop/third_party/THIRD_PARTY_NOTICES.md) para información de Ghostscript.

# FGJE COMPRESS PDF

Aplicación de escritorio para Windows que comprime archivos PDF localmente con Ghostscript. Versión 1.2.0: interfaz de escritorio con menús, elección entre uno o varios archivos, progreso por documento y configuración persistente. Conserva la compresión por lotes, arrastrar y soltar, cancelación e instalador de Windows. Los originales no se modifican y los resultados existentes no se sobrescriben.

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

1. Elegir **Un archivo** o **Varios archivos** en la pantalla inicial. **Archivo → Abrir PDF…**, el botón **Abrir PDF…** y `Ctrl+O` preguntan el modo antes de abrir el selector. Un archivo permite elegir un solo PDF y reemplaza el documento de la lista; varios permite agregar documentos al lote sin duplicados.
2. Abrir **Configuración → Calidad y carpeta de resultados…**, o el botón **Configuración**, para elegir la calidad (conservadora, equilibrada o fuerte) y guardar junto al original o en una carpeta específica. **Guardar configuración** conserva estas preferencias para próximas sesiones en `%LOCALAPPDATA%/ComprimePDF/settings.json`; **Cancelar** descarta los cambios.
3. Pulsar **Comprimir PDF** o **Comprimir (N)**. Cada documento tiene una barra naranja y su porcentaje, además de estado, tamaño original y tamaño resultante. El resumen del lote aparece abajo. En ventanas estrechas los tamaños se muestran debajo del nombre para mantener visible el progreso.
4. Seleccionar una fila para ver detalles del resultado y pulsar **Ver** para localizar el archivo guardado.

También se pueden arrastrar PDFs a la ventana: si aún no se ha elegido el modo, la aplicación pregunta si se trabajará con uno o varios. Se omiten carpetas y formatos distintos de PDF. Si se arrastran varios documentos en modo **Un archivo**, se pregunta nuevamente el modo.

El porcentaje refleja el avance por páginas que informa Ghostscript, con una etapa final de guardado y verificación. Antes de conocer el número de páginas la barra es indeterminada. Solo se muestra **100% / Guardado** cuando el proceso terminó y se verificó la salida; un archivo cancelado o con error conserva su avance parcial.

Los resultados usan el sufijo `-comprimido`; si ya existe el nombre se agrega un número. Un error en un PDF no detiene el resto del lote. Los resultados que pesan igual o más se conservan y se marcan **Sin reducción**, con el porcentaje real de aumento cuando corresponda.

**Cancelar** detiene el proceso actual y elimina su salida incompleta. Los archivos ya terminados se conservan y los pendientes se pueden reanudar. Cerrar la ventana durante una compresión también cancela el proceso y limpia la salida incompleta antes de salir.

Los controles para comprimir y cancelar permanecen visibles aunque se desplace la lista. **Quitar** y **Archivo → Limpiar lista** retiran filas sin borrar archivos del disco. Para volver a comprimir un archivo terminado con otro nivel, quitarlo de la lista y agregarlo nuevamente. La configuración y la selección quedan bloqueadas mientras se procesa un trabajo. **Archivo → Salir** cancela y limpia una compresión en curso antes de cerrar.

## Generar el instalador de Windows

Desde PowerShell en la raíz del proyecto:

```powershell
./scripts/build-installer.ps1
```

El script publica la aplicación y genera `artifacts/FGJE-Compress-PDF-Setup-1.2.0.exe`. Si no encuentra Inno Setup 7 o 6, descarga la versión 7.1.1 desde su publicación oficial, comprueba su firma digital e instala el compilador en modo portátil dentro de `.build-tools/`. La primera ejecución necesita Internet. También se puede indicar un compilador existente mediante `-CompilerPath 'C:/ruta/ISCC.exe'`, o usar `-SkipPublish` para empaquetar una publicación ya generada.

El instalador está en español e instala para el usuario actual en `%LOCALAPPDATA%/Programs/FGJE Compress PDF`. Crea un acceso en el menú Inicio, ofrece un acceso opcional en el escritorio y registra la desinstalación en **Aplicaciones instaladas** de Windows. No requiere instalar .NET por separado. Ghostscript se instala desde el botón de la aplicación, con su propio asistente y permisos.

## Verificación

```powershell
dotnet run --project tests/ComprimePDF.Tests.csproj
./scripts/test-installer.ps1
```

La primera orden requiere Ghostscript instalado. Comprueba los tres perfiles y el progreso por páginas con un PDF real; verifica nombres únicos, preservación de originales, resultados mayores, errores, cancelación, reanudación, elección del modo, configuración persistente y controles WPF. Para los fallos y la cancelación utiliza un proceso de prueba controlado. Genera PDFs de prueba y capturas de inicio, selección de modo, configuración y compresión a distintos tamaños en `artifacts/verification-.../`.

La segunda orden instala y desinstala una copia en `artifacts/install-smoke`, sin crear accesos directos. Verifica el ejecutable, los avisos de terceros y el registro de desinstalación. Se detiene si ya existe una instalación de la aplicación para el usuario o si el directorio de prueba ya existe; deja los logs en `artifacts/`.

Los documentos se procesan en el equipo. Consultar los [avisos de componentes de terceros](desktop/third_party/THIRD_PARTY_NOTICES.md) para información de Ghostscript.

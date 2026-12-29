# FGJE COMPRESS PDF

Aplicación de escritorio para Windows que comprime, une y divide documentos PDF localmente. Versión 1.3.1: las tres herramientas comparten la misma ventana y conservan su estado al navegar desde el menú **Herramientas**. Incluye unión con orden de documentos y división por rangos, por página o por grupos. Conserva la compresión equilibrada, el progreso, las preferencias, arrastrar y soltar, la cancelación y el instalador de Windows. Los originales no se modifican y los resultados existentes no se sobrescriben.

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

La primera compilación restaura PDFsharp 6.2.4 y sus dependencias desde NuGet; requiere conexión a Internet. Una vez publicada, la aplicación procesa los documentos localmente. **Unir** y **Dividir** no requieren que Ghostscript esté instalado; **Comprimir** sí.

## Generar el ejecutable

```powershell
dotnet publish desktop/ComprimePDF.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o release
```

El ejecutable resultante es `release/ComprimePDF.exe`. El instalador de Ghostscript queda incluido; la aplicación permite abrirlo cuando no detecta el motor instalado.

## Uso

**Herramientas → Comprimir PDF / Unir PDF / Dividir PDF** cambia el área de trabajo dentro de la ventana principal. No se abren ventanas adicionales para estas operaciones ni se cambia la posición o el tamaño de la aplicación. Cada herramienta mantiene sus documentos, orden, opciones, resultados y porcentaje al cambiar a otra y regresar.

**Archivo → Abrir PDF**, **Quitar selección** y **Limpiar lista**, así como arrastrar archivos, actúan sobre la herramienta que se está viendo. Durante una operación se desactiva la navegación hasta terminar o cancelar. Cerrar la ventana principal cancela el trabajo activo y espera a limpiar la salida incompleta antes de salir.

1. Elegir **Un archivo** o **Varios archivos** en la pantalla inicial. **Archivo → Abrir PDF…**, el botón **Abrir PDF…** y `Ctrl+O` preguntan el modo antes de abrir el selector. Un archivo permite elegir un solo PDF y reemplaza el documento de la lista; varios permite agregar documentos al lote sin duplicados.
2. Abrir **Configuración → Calidad y carpeta de resultados…** desde el menú superior para elegir la calidad (conservadora, equilibrada o fuerte) y guardar junto al original o en una carpeta específica. **Guardar configuración** conserva estas preferencias para próximas sesiones en `%LOCALAPPDATA%/ComprimePDF/settings.json`; **Cancelar** descarta los cambios.
3. Pulsar **Comprimir PDF** o **Comprimir (N)**. Cada documento tiene una barra naranja y su porcentaje, además de estado, tamaño original y tamaño resultante. El resumen del lote aparece abajo. En ventanas estrechas los tamaños se muestran debajo del nombre para mantener visible el progreso.
4. Seleccionar una fila para ver detalles del resultado y pulsar **Ver** para localizar el archivo guardado.

También se pueden arrastrar PDFs a la ventana: si aún no se ha elegido el modo, la aplicación pregunta si se trabajará con uno o varios. Se omiten carpetas y formatos distintos de PDF. Si se arrastran varios documentos en modo **Un archivo**, se pregunta nuevamente el modo.

El porcentaje refleja el avance por páginas que informa Ghostscript, con una etapa final de guardado y verificación. Antes de conocer el número de páginas la barra es indeterminada. Solo se muestra **100% / Guardado** cuando el proceso terminó y se verificó la salida; un archivo cancelado o con error conserva su avance parcial.

Los resultados usan el sufijo `-comprimido`; si ya existe el nombre se agrega un número. Un error en un PDF no detiene el resto del lote. Los resultados que pesan igual o más se conservan y se marcan **Sin reducción**, con el porcentaje real de aumento cuando corresponda.

Una reducción inferior al 1% se identifica como **Reducción mínima**: el documento se guardó correctamente, pero el ahorro fue pequeño. El 100% de la barra indica que terminó el procesamiento y guardado; el porcentaje de reducción se muestra por separado en los detalles.

Los perfiles tienen estos objetivos:

- **Conservadora:** preajuste de impresión, prioriza calidad y conserva imágenes JPEG cuando puede.
- **Equilibrada:** imágenes de color y grises a 120 ppp, con recomprensión de fotos JPEG/JPX y compresión adaptativa. Las imágenes monocromas se limitan a 300 ppp.
- **Fuerte:** imágenes de color y grises a 72 ppp y monocromas a 200 ppp, con mayor compresión de fotos.

Se conserva el texto como texto; no se rasterizan todas las páginas para forzar una reducción. El ahorro depende del contenido: documentos que ya están optimizados pueden reducirse muy poco, y reducir imágenes implica pérdida de detalle. Los parámetros siguen los [controles de pdfwrite de Ghostscript](https://ghostscript.readthedocs.io/en/gs10.08.0/VectorDevices.html#distiller-parameters).

**Cancelar** detiene el proceso actual y elimina su salida incompleta. Los archivos ya terminados se conservan y los pendientes se pueden reanudar. Cerrar la ventana durante una compresión también cancela el proceso y limpia la salida incompleta antes de salir.

Los controles para comprimir y cancelar permanecen visibles aunque se desplace la lista. **Quitar** y **Archivo → Limpiar lista** retiran filas sin borrar archivos del disco. Para volver a comprimir un archivo terminado con otro nivel, quitarlo de la lista y agregarlo nuevamente. La configuración y la selección quedan bloqueadas mientras se procesa un trabajo. **Archivo → Salir** cancela y limpia una compresión en curso antes de cerrar.

Al quitar documentos, limpiar la lista o agregar nuevos PDFs se reinician la barra general, su porcentaje y el resumen anterior. Las filas terminadas que permanezcan en la lista conservan su estado de guardado. Al retirar el último documento se vuelve a la elección entre uno o varios archivos.

## Unir PDF

1. Seleccionar **Herramientas → Unir PDF**. En la primera visita se pueden reutilizar los PDFs de la herramienta anterior; al volver se conserva la lista propia.
2. Agregar al menos dos documentos con **Agregar PDFs** o arrastrándolos a la ventana. Se muestran el número de páginas y el tamaño de cada uno.
3. Seleccionar un documento y usar **Subir** o **Bajar** para elegir el orden. La numeración de la tabla indica el orden final.
4. Escribir el nombre del resultado y elegir una carpeta. Si no se ha configurado una, se utiliza la del primer documento cargado.
5. Pulsar **Unir PDF**. Al terminar se muestran los resultados y el botón **Ver** para localizarlos.

## Dividir PDF

Seleccionar **Herramientas → Dividir PDF** y elegir un solo documento. En la primera visita se puede cargar el documento seleccionado en la herramienta anterior; al volver se conservan los rangos y resultados propios. Elegir una modalidad:

- **Por rangos:** `1-3, 5, 8-10` crea tres archivos, con esas páginas y en ese orden. Cada rango produce un PDF; no se admiten páginas fuera del documento ni rangos descendentes.
- **Un PDF por cada página:** crea tantos archivos como páginas tenga el documento.
- **Grupos de páginas:** por ejemplo, grupos de 5 en un PDF de 12 páginas generan archivos de 5, 5 y 2 páginas.

La vista indica cuántos resultados se crearán antes de ejecutar. Los archivos se guardan con nombres como `documento-parte-001-paginas-1-3.pdf`. Si ya existe un resultado, se añade un número.

Ambas herramientas mantienen el color naranja, muestran progreso y permiten cancelar. Un resultado se publica después de guardarlo y verificar sus páginas. Si se cancela una división, se conservan las partes terminadas y se limpia la salida incompleta. Cerrar la ventana principal cancela el trabajo en curso antes de salir. **Quitar**, **Limpiar**, reordenar o cambiar las opciones reinicia el progreso y la lista de resultados visibles, sin borrar los archivos ya guardados.

La unión y división copian las páginas y sus recursos sin aplicar los perfiles de compresión. Se mantienen el contenido de texto, las imágenes y la rotación. Los elementos globales del documento, como marcadores, formularios interactivos y firmas, no tienen garantía de conservación en los archivos nuevos. Esta versión requiere documentos legibles sin contraseña.

## Generar el instalador de Windows

Desde PowerShell en la raíz del proyecto:

```powershell
./scripts/build-installer.ps1
```

El script publica la aplicación y genera `artifacts/FGJE-Compress-PDF-Setup-1.3.1.exe`. Si no encuentra Inno Setup 7 o 6, descarga la versión 7.1.1 desde su publicación oficial, comprueba su firma digital e instala el compilador en modo portátil dentro de `.build-tools/`. La primera ejecución necesita Internet. También se puede indicar un compilador existente mediante `-CompilerPath 'C:/ruta/ISCC.exe'`, o usar `-SkipPublish` para empaquetar una publicación ya generada.

El instalador está en español e instala para el usuario actual en `%LOCALAPPDATA%/Programs/FGJE Compress PDF`. Crea un acceso en el menú Inicio, ofrece un acceso opcional en el escritorio y registra la desinstalación en **Aplicaciones instaladas** de Windows. No requiere instalar .NET por separado. Ghostscript se instala desde el botón de la aplicación, con su propio asistente y permisos.

## Verificación

```powershell
dotnet run --project tests/ComprimePDF.Tests.csproj
./scripts/test-installer.ps1
```

La primera orden requiere Ghostscript instalado. Comprueba los tres perfiles y el progreso por páginas con un PDF real; verifica nombres únicos, preservación de originales, resultados mayores, errores, cancelación, reanudación, elección del modo, configuración persistente y controles WPF. Para los fallos y la cancelación utiliza un proceso de prueba controlado. Genera PDFs de prueba y capturas de inicio, selección de modo, configuración y compresión a distintos tamaños en `artifacts/verification-.../`.

También compara el preajuste anterior con los perfiles nuevos usando un PDF sintético con una imagen JPEG de 150 ppp, verifica que el texto siga siendo seleccionable y mide el centrado de **Ver** dentro de cada fila. Comprueba el reinicio del progreso después de quitar, agregar y limpiar documentos.

Para unión y división comprueba el orden, los rangos, el número de páginas, la rotación, el texto seleccionable y la igualdad de los datos de imágenes antes y después de las operaciones. Verifica nombres únicos, cancelación, limpieza de temporales y preservación de originales. Las pruebas de navegación comprueban que no se creen ventanas adicionales, se mantenga el identificador de la ventana principal y se conserve el estado de las tres herramientas. También verifican que los comandos compartidos de Archivo operen sobre la vista activa y que el cierre cancele correctamente Unir y Dividir. Las capturas integradas se guardan como `ventana-unica-unir.png` y `ventana-unica-dividir.png` en el directorio de verificación.

La segunda orden instala y desinstala una copia en `artifacts/install-smoke`, sin crear accesos directos. Verifica el ejecutable, los avisos de terceros y el registro de desinstalación. Se detiene si ya existe una instalación de la aplicación para el usuario o si el directorio de prueba ya existe; deja los logs en `artifacts/`.

Los documentos se procesan en el equipo. Consultar los [avisos de componentes de terceros](desktop/third_party/THIRD_PARTY_NOTICES.md) para información de Ghostscript.

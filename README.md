# FGJE COMPRESS PDF

Aplicación de escritorio para Windows que comprime archivos PDF localmente con Ghostscript. Incluye tres niveles de compresión y guarda el resultado junto al original con el sufijo `-comprimido`, sin sobrescribir archivos existentes.

## Estructura

- `desktop/`: aplicación WPF en C# y .NET 10.
- `tools/`: herramienta para generar el icono de la aplicación.
- `dist/`: versión web inicial.
- `release/`: salida de publicación local, excluida de Git.

## Compilar en Windows

1. Instalar el SDK de .NET 10.
2. Descargar el instalador de Windows x64 de Ghostscript 10.08.0 desde su [publicación oficial](https://github.com/ArtifexSoftware/ghostpdl-downloads/releases/tag/gs10080).
3. Guardarlo como `desktop/third_party/ghostscript-installer.exe`. Este archivo se incrusta como recurso al compilar y está excluido de Git.
4. Ejecutar desde la raíz del repositorio:

```powershell
dotnet build desktop/ComprimePDF.csproj
dotnet run --project desktop/ComprimePDF.csproj
```

## Generar el ejecutable

```powershell
dotnet publish desktop/ComprimePDF.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o release
```

El ejecutable resultante es `release/ComprimePDF.exe`. El instalador de Ghostscript queda incluido; la aplicación permite abrirlo cuando no detecta el motor instalado.

## Uso

Seleccionar un PDF, elegir el nivel de compresión y pulsar **Comprimir PDF**. Al terminar se muestran el tamaño resultante y el porcentaje de reducción, con un botón para localizar el archivo. El tamaño final depende del contenido del documento y puede superar al original.

Los documentos se procesan en el equipo. Consultar los [avisos de componentes de terceros](desktop/third_party/THIRD_PARTY_NOTICES.md) para información de Ghostscript.

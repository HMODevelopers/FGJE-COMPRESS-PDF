# Componentes de terceros

## Ghostscript 10.08.0

Esta distribución incluye el instalador oficial de Ghostscript para Windows x64, sin modificar, para activar la compresión de PDF en ComprimePDF.

- Proyecto: https://ghostscript.com/
- Versión: 10.08.0
- Licencia: GNU Affero General Public License, versión 3 (AGPLv3)
- Descarga oficial: https://github.com/ArtifexSoftware/ghostpdl-downloads/releases/tag/gs10080

Ghostscript se instala únicamente cuando la persona usuaria pulsa «Instalar motor» y acepta los términos que muestra su instalador. ComprimePDF no instala Ghostscript silenciosamente ni envía documentos a Internet.

## PDFsharp 6.2.4

Motor integrado para unir y dividir páginas PDF localmente, independiente de Ghostscript.

- Proyecto y código fuente: https://github.com/empira/PDFsharp/tree/v6.2.4
- Paquete: https://www.nuget.org/packages/PDFsharp/6.2.4
- Licencia: MIT. Texto completo en `PDFsharp-LICENSE.txt`.
- Copyright (c) 2001-2026 empira Software GmbH, Troisdorf (Cologne Area), Germany.

## Bibliotecas Microsoft

PDFsharp incluye Microsoft.Extensions.Logging.Abstractions 8.0.3 y Microsoft.Extensions.DependencyInjection.Abstractions 8.0.2, bajo licencia MIT. Los textos de licencia se incluyen en `Microsoft-Logging-LICENSE.txt` y `Microsoft-DependencyInjection-LICENSE.txt`.

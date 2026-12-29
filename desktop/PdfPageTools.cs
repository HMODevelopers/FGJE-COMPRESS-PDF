using System.IO;
using System.Text.RegularExpressions;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace ComprimePDF;

public enum PdfToolMode { Merge, Split }
public enum PdfSplitMode { Ranges, EveryPage, Groups }

public sealed record PdfSourceInfo(string Path, int PageCount, long Bytes)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Size => CompressionResult.FormatSize(Bytes);
}

public sealed record PdfToolOutput(string Path, int PageCount, long Bytes)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Description => $"{PageCount} página(s) · {CompressionResult.FormatSize(Bytes)}";
}

public sealed record PdfToolProgress(int? Percent, string Message, PdfToolOutput? Completed = null);
public sealed record PdfPageRange(int First, int Last)
{
    public int Count => Last - First + 1;
    public string Label => First == Last ? $"{First}" : $"{First}-{Last}";
}

public static class PdfSplitPlan
{
    public static IReadOnlyList<PdfPageRange> Create(int pageCount, PdfSplitMode mode, string ranges = "", int groupSize = 1)
    {
        if (pageCount < 1) throw new ArgumentException("El PDF no contiene páginas.");
        var result = new List<PdfPageRange>();
        if (mode is PdfSplitMode.EveryPage or PdfSplitMode.Groups)
        {
            var size = mode == PdfSplitMode.EveryPage ? 1 : groupSize;
            if (size < 1) throw new ArgumentException("El número de páginas por grupo debe ser mayor que cero.");
            for (long first = 1; first <= pageCount; first += size)
                result.Add(new((int)first, (int)Math.Min(pageCount, first + size - 1L)));
            return result.AsReadOnly();
        }
        if (mode != PdfSplitMode.Ranges) throw new ArgumentException("Modo de división desconocido.");
        if (string.IsNullOrWhiteSpace(ranges)) throw new ArgumentException("Escribe los rangos, por ejemplo: 1-3, 5, 8-10.");
        foreach (var part in ranges.Replace(';', ',').Split(',', StringSplitOptions.TrimEntries))
        {
            var match = Regex.Match(part, @"^(\d+)\s*(?:-\s*(\d+))?$", RegexOptions.CultureInvariant);
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var first))
                throw new ArgumentException($"El rango «{part}» no es válido. Usa números de página, por ejemplo: 1-3, 5.");
            var last = first;
            if (match.Groups[2].Success && !int.TryParse(match.Groups[2].Value, out last))
                throw new ArgumentException($"El rango «{part}» no es válido.");
            Validate(new(first, last), pageCount);
            result.Add(new(first, last));
        }
        return result.AsReadOnly();
    }

    public static void Validate(PdfPageRange range, int pageCount)
    {
        if (range.First < 1 || range.Last < range.First || range.Last > pageCount)
            throw new ArgumentException($"El rango {range.Label} está fuera del documento. Usa páginas entre 1 y {pageCount} y rangos en orden ascendente.");
    }
}

public sealed class PdfPageTools
{
    public Task<PdfSourceInfo> InspectAsync(string path, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var document = OpenInput(path);
        cancellationToken.ThrowIfCancellationRequested();
        return new PdfSourceInfo(System.IO.Path.GetFullPath(path), document.PageCount, new FileInfo(path).Length);
    }, cancellationToken);

    public Task<PdfToolOutput> MergeAsync(IReadOnlyList<string> paths, string directory, string fileName,
        CancellationToken cancellationToken = default, IProgress<PdfToolProgress>? progress = null)
    {
        var snapshot = paths.ToArray();
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (snapshot.Length < 2) throw new ArgumentException("Selecciona al menos dos PDFs para unir.");
            ValidateDirectory(directory);
            fileName = NormalizeFileName(fileName);
            var sources = new List<PdfDocument>();
            try
            {
                progress?.Report(new(null, "Leyendo los documentos…"));
                foreach (var path in snapshot)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    sources.Add(OpenInput(path));
                }
                var total = sources.Sum(document => (long)document.PageCount);
                var copied = 0L;
                using var output = new PdfDocument();
                output.Info.Title = System.IO.Path.GetFileNameWithoutExtension(fileName);
                for (var index = 0; index < sources.Count; index++)
                    foreach (var page in sources[index].Pages)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        output.AddPage(page);
                        copied++;
                        progress?.Report(new((int)(copied * 90 / total), $"Uniendo documento {index + 1} de {sources.Count} · página {copied} de {total}"));
                    }
                progress?.Report(new(95, "Guardando el PDF unido…"));
                var result = SaveAtomically(output, directory, fileName, cancellationToken);
                progress?.Report(new(100, "PDF unido guardado.", result));
                return result;
            }
            finally { foreach (var source in sources) source.Dispose(); }
        }, cancellationToken);
    }

    public Task<IReadOnlyList<PdfToolOutput>> SplitAsync(string path, string directory, IReadOnlyList<PdfPageRange> ranges,
        CancellationToken cancellationToken = default, IProgress<PdfToolProgress>? progress = null)
    {
        var snapshot = ranges.ToArray();
        return Task.Run<IReadOnlyList<PdfToolOutput>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateDirectory(directory);
            if (snapshot.Length == 0) throw new ArgumentException("Selecciona al menos un rango de páginas.");
            progress?.Report(new(null, "Leyendo el documento…"));
            using var source = OpenInput(path);
            foreach (var range in snapshot) PdfSplitPlan.Validate(range, source.PageCount);
            var total = snapshot.Sum(range => (long)range.Count);
            var copied = 0L;
            var results = new List<PdfToolOutput>();
            var stem = System.IO.Path.GetFileNameWithoutExtension(path);
            for (var index = 0; index < snapshot.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var range = snapshot[index];
                using var output = new PdfDocument();
                for (var page = range.First; ; page++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    output.AddPage(source.Pages[page - 1]);
                    copied++;
                    progress?.Report(new((int)((copied + results.Count) * 100 / (total + snapshot.Length)), $"Parte {index + 1} de {snapshot.Length} · copiando página {page}"));
                    if (page == range.Last) break;
                }
                progress?.Report(new((int)((copied + results.Count) * 100 / (total + snapshot.Length)), $"Guardando parte {index + 1} de {snapshot.Length}…"));
                var result = SaveAtomically(output, directory, $"{stem}-parte-{index + 1:D3}-paginas-{range.Label}.pdf", cancellationToken);
                results.Add(result);
                progress?.Report(new((int)((copied + results.Count) * 100 / (total + snapshot.Length)), $"Parte {index + 1} de {snapshot.Length} guardada.", result));
            }
            return results.AsReadOnly();
        }, cancellationToken);
    }

    public static string NormalizeFileName(string name)
    {
        name = name.Trim();
        if (string.IsNullOrWhiteSpace(name) || System.IO.Path.GetFileName(name) != name || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Escribe un nombre de archivo válido, sin carpetas ni caracteres especiales.");
        if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            if (System.IO.Path.HasExtension(name)) throw new ArgumentException("El resultado debe tener extensión .pdf.");
            name += ".pdf";
        }
        return name;
    }

    private static void ValidateDirectory(string directory)
    {
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("Elige una carpeta de resultados que exista.");
    }

    private static PdfDocument OpenInput(string path)
    {
        if (!string.Equals(System.IO.Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Selecciona un archivo con extensión PDF.");
        PdfDocument document;
        try { document = PdfReader.Open(path, PdfDocumentOpenMode.Import); }
        catch (Exception ex) when (ex is PdfReaderException or InvalidOperationException)
        { throw new InvalidDataException($"No se pudo leer «{System.IO.Path.GetFileName(path)}». Puede estar dañado o protegido con contraseña.", ex); }
        if (document.SecuritySettings.IsEncrypted || document.PageCount == 0)
        {
            document.Dispose();
            throw new InvalidDataException("El PDF está protegido o no contiene páginas. Utiliza un documento sin contraseña y con páginas válidas.");
        }
        return document;
    }

    private static PdfToolOutput SaveAtomically(PdfDocument document, string directory, string fileName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        fileName = NormalizeFileName(fileName);
        var pageCount = document.PageCount;
        var temporary = System.IO.Path.Combine(directory, $".fgje-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                using var cancellable = new CancellationStream(stream, cancellationToken);
                document.Save(cancellable, closeStream: false);
                cancellationToken.ThrowIfCancellationRequested();
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            using (var validation = PdfReader.Open(temporary, PdfDocumentOpenMode.Import))
                if (validation.PageCount != pageCount) throw new InvalidDataException("No se pudo verificar el número de páginas del resultado.");
            var length = new FileInfo(temporary).Length;
            var stem = System.IO.Path.GetFileNameWithoutExtension(fileName);
            for (var index = 1; ; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = System.IO.Path.Combine(directory, index == 1 ? fileName : $"{stem}-{index}.pdf");
                try
                {
                    File.Move(temporary, target, overwrite: false);
                    return new(System.IO.Path.GetFullPath(target), pageCount, length);
                }
                catch (IOException) when (File.Exists(target) || Directory.Exists(target)) { }
            }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private sealed class CancellationStream(Stream inner, CancellationToken token) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set { token.ThrowIfCancellationRequested(); inner.Position = value; } }
        public override void Flush() { token.ThrowIfCancellationRequested(); inner.Flush(); }
        public override int Read(byte[] buffer, int offset, int count) { token.ThrowIfCancellationRequested(); return inner.Read(buffer, offset, count); }
        public override long Seek(long offset, SeekOrigin origin) { token.ThrowIfCancellationRequested(); return inner.Seek(offset, origin); }
        public override void SetLength(long value) { token.ThrowIfCancellationRequested(); inner.SetLength(value); }
        public override void Write(byte[] buffer, int offset, int count) { token.ThrowIfCancellationRequested(); inner.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { token.ThrowIfCancellationRequested(); inner.Write(buffer); }
    }
}

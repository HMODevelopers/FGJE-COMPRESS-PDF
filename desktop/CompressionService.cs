using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace ComprimePDF;

public sealed record CompressionProgress(int? Percent, string Stage);

public sealed record CompressionResult(string OutputPath, long Before, long After)
{
    public bool HasReduction => After < Before;
    public bool HasMinimalReduction => HasReduction && -ChangePercent < 1;
    public string Status => !HasReduction ? "Sin reducción" : HasMinimalReduction ? "Reducción mínima" : "Comprimido";
    public double ChangePercent => Before == 0 ? 0 : (After - Before) * 100d / Before;
    public string Summary => HasReduction
        ? $"{FormatSize(Before)} → {FormatSize(After)} ({-ChangePercent:F1}% menos)"
            + (HasMinimalReduction ? ". Reducción mínima: el PDF puede estar ya optimizado. Prueba Fuerte si aceptas menor calidad de imagen." : "")
        : After == Before
            ? $"{FormatSize(After)} · sin reducción"
            : $"{FormatSize(Before)} → {FormatSize(After)} ({ChangePercent:F1}% más). Conviene conservar el original.";

    public static string FormatSize(long bytes) => bytes < 1024 * 1024
        ? $"{bytes / 1024d:F1} KB" : $"{bytes / 1024d / 1024d:F2} MB";
}

public sealed class CompressionService(string enginePath)
{
    public async Task<CompressionResult> CompressAsync(string inputPath, string? destination,
        string profile, CancellationToken cancellationToken, IProgress<CompressionProgress>? progress = null)
    {
        if (profile is not ("/printer" or "/ebook" or "/screen"))
            throw new ArgumentException("Nivel de compresión desconocido.", nameof(profile));
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new(null, "Preparando documento…"));
        await ValidatePdfAsync(inputPath, cancellationToken);
        var before = new FileInfo(inputPath).Length;
        var directory = destination ?? Path.GetDirectoryName(Path.GetFullPath(inputPath))!;
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("La carpeta de destino ya no existe.");
        var output = ReserveOutputPath(inputPath, directory);
        var completed = false;
        try
        {
            var start = new ProcessStartInfo(enginePath)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true
            };
            foreach (var argument in new[]
            {
                "-dSAFER", "-dBATCH", "-dNOPAUSE", "-sDEVICE=pdfwrite",
                "-dCompatibilityLevel=1.4", $"-dPDFSETTINGS={profile}",
                "-dDetectDuplicateImages=true", "-dCompressFonts=true", "-dCompressStreams=true", $"-sOutputFile={output}"
            }) start.ArgumentList.Add(argument);
            AddProfileOptions(start, profile);
            start.ArgumentList.Add("-f");
            start.ArgumentList.Add(Path.GetFullPath(inputPath));

            using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar Ghostscript.");
            // Drain both pipes concurrently: large error messages must not block cancellation.
            var errorTask = process.StandardError.ReadToEndAsync();
            var outputTask = ReadProgressAsync(process.StandardOutput, progress);
            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { /* Already exited. */ }
                await process.WaitForExitAsync(CancellationToken.None);
                await Task.WhenAll(errorTask, outputTask);
                throw;
            }
            var error = await errorTask;
            await outputTask;
            cancellationToken.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(error)
                    ? "No se pudo comprimir este PDF. Puede estar dañado o protegido."
                    : $"Ghostscript no pudo procesar este PDF: {error.Trim()}");
            progress?.Report(new(95, "Guardando y verificando…"));
            await ValidatePdfAsync(output, cancellationToken);
            var result = new CompressionResult(output, before, new FileInfo(output).Length);
            cancellationToken.ThrowIfCancellationRequested();
            completed = true;
            progress?.Report(new(100, "Guardado"));
            return result;
        }
        finally
        {
            // Only delete the file reserved by this operation, never an existing document.
            if (!completed && File.Exists(output)) File.Delete(output);
        }
    }

    private static void AddProfileOptions(ProcessStartInfo start, string profile)
    {
        if (profile == "/printer") return;
        var resolution = profile == "/ebook" ? 120 : 72;
        var monoResolution = profile == "/ebook" ? 300 : 200;
        var qualityFactor = profile == "/ebook" ? "0.85" : "0.95";
        foreach (var kind in new[] { "Color", "Gray" })
        {
            start.ArgumentList.Add($"-dDownsample{kind}Images=true");
            start.ArgumentList.Add($"-d{kind}ImageDownsampleType=/Bicubic");
            start.ArgumentList.Add($"-d{kind}ImageResolution={resolution}");
            start.ArgumentList.Add($"-d{kind}ImageDownsampleThreshold=1.0");
        }
        start.ArgumentList.Add("-dDownsampleMonoImages=true");
        start.ArgumentList.Add($"-dMonoImageResolution={monoResolution}");
        start.ArgumentList.Add("-dMonoImageDownsampleThreshold=1.0");
        // Re-encode existing photos too. The automatic filter still preserves suitable graphics losslessly.
        start.ArgumentList.Add("-dPassThroughJPEGImages=false");
        start.ArgumentList.Add("-dPassThroughJPXImages=false");
        start.ArgumentList.Add("-c");
        var imageOptions = $"<< /QFactor {qualityFactor} /Blend 1 /HSamples [2 1 1 2] /VSamples [2 1 1 2] /Effort 9 >>";
        start.ArgumentList.Add($"<< /ColorACSImageDict {imageOptions} /GrayACSImageDict {imageOptions} /ColorImageDict {imageOptions} /GrayImageDict {imageOptions} >> setdistillerparams");
    }

    private static async Task ReadProgressAsync(StreamReader reader, IProgress<CompressionProgress>? progress)
    {
        var first = 1;
        var total = 0;
        while (await reader.ReadLineAsync() is { } line)
        {
            var range = Regex.Match(line, @"^Processing pages (\d+) through (\d+)\.", RegexOptions.CultureInvariant);
            if (range.Success && int.TryParse(range.Groups[1].Value, out first)
                && int.TryParse(range.Groups[2].Value, out var last))
            {
                total = Math.Max(0, last - first + 1);
                progress?.Report(new(0, "Iniciando compresión…"));
                continue;
            }
            var page = Regex.Match(line, @"^Page\s+(\d+)\s*$", RegexOptions.CultureInvariant);
            if (total > 0 && page.Success && int.TryParse(page.Groups[1].Value, out var number))
            {
                // Ghostscript announces a page before processing it. Only previous pages are complete.
                var finished = Math.Clamp(number - first, 0, total);
                progress?.Report(new((int)(90d * finished / total), $"Procesando página {finished + 1} de {total}"));
            }
        }
    }

    private static async Task ValidatePdfAsync(string path, CancellationToken cancellationToken)
    {
        if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Selecciona un archivo con extensión PDF.");
        await using var file = File.OpenRead(path);
        var header = new byte[5];
        var read = await file.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken);
        if (read < 5 || !header.AsSpan().SequenceEqual("%PDF-"u8))
            throw new InvalidDataException("El archivo está vacío o no contiene un PDF válido.");
    }

    private static string ReserveOutputPath(string input, string directory)
    {
        var name = Path.GetFileNameWithoutExtension(input) + "-comprimido";
        for (var index = 1; ; index++)
        {
            var path = Path.Combine(directory, name + (index == 1 ? "" : $"-{index}") + ".pdf");
            try
            {
                using var reservation = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                return path;
            }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { }
        }
    }

    public static string? FindGhostscript()
    {
        var names = new[] { "gswin64c.exe", "gswin32c.exe" };
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            foreach (var name in names)
            {
                var candidate = Path.Combine(folder.Trim(' ', '"'), name);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }.Distinct())
        {
            var gsRoot = Path.Combine(root, "gs");
            if (!Directory.Exists(gsRoot)) continue;
            foreach (var folder in Directory.EnumerateDirectories(gsRoot)
                         .OrderByDescending(path => Version.TryParse(Path.GetFileName(path).TrimStart('g', 's'), out var version)
                             ? version : new Version(0, 0)))
                foreach (var name in names)
                {
                    var candidate = Path.Combine(folder, "bin", name);
                    if (File.Exists(candidate)) return candidate;
                }
        }
        return null;
    }
}

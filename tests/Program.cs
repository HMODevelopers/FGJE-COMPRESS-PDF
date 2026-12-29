using ComprimePDF;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static partial class Program
{
    private static int _checks;
    private static readonly string RunDirectory = Path.Combine(Directory.GetCurrentDirectory(), "artifacts", "verification-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
    private static string FakeEngine => Environment.ProcessPath!;

    [STAThread]
    public static int Main(string[] args)
    {
        // This executable doubles as a deterministic external engine for failure/cancel tests.
        if (args.Any(arg => arg.StartsWith("-sOutputFile="))) return RunFakeEngine(args);
        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var exitCode = 0;
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                Directory.CreateDirectory(RunDirectory);
                await TestService();
                await TestRealGhostscript();
                await TestImageCompression();
                await TestPageTools();
                await TestSettingsAndModeDialogs();
                await TestWindow();
                await TestPageToolsView();
                await TestSingleWindowNavigation();
                Console.WriteLine($"PASS: {_checks} comprobaciones. Evidencia: {RunDirectory}");
                app.Shutdown(0);
                app.Dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); exitCode = 1; app.Shutdown(1); app.Dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
        });
        Dispatcher.Run();
        return exitCode;
    }

    private static int RunFakeEngine(string[] args)
    {
        var output = args.Single(arg => arg.StartsWith("-sOutputFile="))[13..];
        var input = File.ReadAllText(args[^1]);
        File.WriteAllText(output, "%PDF-1.4\npartial");
        Console.WriteLine("Processing pages 1 through 4.");
        Console.WriteLine("Page 1");
        Console.WriteLine("Page 2");
        Console.Out.Flush();
        if (input.Contains("SLOW")) Thread.Sleep(30000);
        if (input.Contains("FAIL"))
        {
            Console.Out.Write(new string('o', 100000));
            Console.Error.Write("Simulated PDF failure " + new string('e', 100000));
            return 1;
        }
        var length = input.Contains("LARGE") ? 8192 : input.Contains("EQUAL") ? new FileInfo(args[^1]).Length : 64;
        Console.WriteLine("Page 3");
        Console.WriteLine("Page 4");
        File.WriteAllText(output, "%PDF-1.4\n" + new string('x', (int)length - 9));
        return 0;
    }

    private static string Input(string name, string marker = "OK", int padding = 2048)
    {
        var path = Path.Combine(RunDirectory, name);
        File.WriteAllText(path, "%PDF-1.4\n" + marker + new string(' ', padding));
        return path;
    }

    private static async Task TestService()
    {
        var service = new CompressionService(FakeEngine);
        var source = Input("documento con espacios y acentos ñ.pdf");
        var original = await File.ReadAllBytesAsync(source);
        var destination = Path.Combine(RunDirectory, "destino elegido");
        Directory.CreateDirectory(destination);
        var existing = Path.Combine(destination, "documento con espacios y acentos ñ-comprimido.pdf");
        await File.WriteAllTextAsync(existing, "EXISTING FILE");
        var results = await Task.WhenAll(service.CompressAsync(source, destination, "/ebook", default),
            service.CompressAsync(source, destination, "/screen", default));
        Check(results.Select(result => result.OutputPath).Distinct().Count() == 2, "Concurrent outputs use unique names");
        Check(results.All(result => Path.GetDirectoryName(result.OutputPath) == destination), "Custom destination");
        Check(await File.ReadAllTextAsync(existing) == "EXISTING FILE", "Existing output is never overwritten");
        var afterOriginal = await File.ReadAllBytesAsync(source);
        Check(original.SequenceEqual(afterOriginal), "Original remains unchanged");
        Check(results.All(result => result.HasReduction && result.ChangePercent < 0), "Reduction is measured correctly");

        var progress = new RecordingProgress();
        var sameFolder = await service.CompressAsync(source, null, "/printer", default, progress);
        Check(Path.GetDirectoryName(sameFolder.OutputPath) == RunDirectory, "Default output beside original");
        var percentages = progress.Values.Where(value => value.Percent.HasValue).Select(value => value.Percent!.Value).ToArray();
        Check(progress.Values[0].Percent is null, "Unknown page count is indeterminate instead of fabricated");
        Check(percentages.Any(value => value is > 0 and < 95), "Progress reflects processed pages");
        Check(percentages.SequenceEqual(percentages.Order()) && percentages[^1] == 100, "Progress is monotonic and finishes at 100 after save");
        var large = await service.CompressAsync(Input("grande.pdf", "LARGE"), destination, "/ebook", default);
        Check(!large.HasReduction && large.ChangePercent > 0 && large.Summary.Contains("más"), "Larger output reports actual growth");
        Check(File.Exists(large.OutputPath), "Larger output remains available to inspect");
        var equal = await service.CompressAsync(Input("igual.pdf", "EQUAL"), destination, "/ebook", default);
        Check(!equal.HasReduction && equal.ChangePercent == 0 && equal.Summary.Contains("sin reducción"), "Equal output is reported honestly");
        var tiny = new CompressionResult("minimal.pdf", 1_000_000, 999_000);
        Check(tiny.HasMinimalReduction && tiny.Status == "Reducción mínima" && tiny.Summary.Contains("ya optimizado"), "A 0.1 percent saving is identified as minimal");
        var minimalJob = new PdfJob(source, tiny.Before);
        minimalJob.Complete(tiny);
        Check(minimalJob.Status == "Reducción mínima" && minimalJob.ProgressPercent == 100, "Minimal saving is distinct from successful storage progress");
        Check(!new CompressionResult("normal.pdf", 1_000_000, 990_000).HasMinimalReduction, "One percent saving is the boundary for a minimal reduction");

        var failed = Input("fallo.pdf", "FAIL");
        await Throws<InvalidOperationException>(() => service.CompressAsync(failed, destination, "/ebook", default));
        Check(!Directory.GetFiles(destination, "fallo-comprimido*.pdf").Any(), "Failed output removed, both process pipes drained");
        var invalid = Path.Combine(RunDirectory, "invalido.pdf");
        await File.WriteAllTextAsync(invalid, "not a PDF");
        await Throws<InvalidDataException>(() => service.CompressAsync(invalid, destination, "/ebook", default));
        await Throws<ArgumentException>(() => service.CompressAsync(source, destination, "/invalid", default));
        await Throws<DirectoryNotFoundException>(() => service.CompressAsync(source, Path.Combine(destination, "missing"), "/ebook", default));
        using (var preCancelled = new CancellationTokenSource())
        {
            preCancelled.Cancel();
            await Throws<OperationCanceledException>(() => service.CompressAsync(source, destination, "/ebook", preCancelled.Token));
        }
        var slow = Input("cancelar.pdf", "SLOW");
        using var cancellation = new CancellationTokenSource();
        var cancelledProgress = new RecordingProgress();
        var task = service.CompressAsync(slow, destination, "/ebook", cancellation.Token, cancelledProgress);
        var partial = Path.Combine(destination, "cancelar-comprimido.pdf");
        await WaitFor(() => File.Exists(partial) && new FileInfo(partial).Length > 0);
        var timer = Stopwatch.StartNew();
        cancellation.Cancel();
        await Throws<OperationCanceledException>(() => task);
        Check(timer.Elapsed < TimeSpan.FromSeconds(5), "Active engine stops promptly on cancellation");
        Check(!File.Exists(partial) && File.Exists(slow), "Cancellation removes partial output and preserves original");
        Check(cancelledProgress.Values.All(value => value.Percent != 100), "Cancelled output never reports saved at 100 percent");
    }

    private static async Task TestRealGhostscript()
    {
        var engine = CompressionService.FindGhostscript() ?? throw new Exception("Ghostscript is required for integration verification.");
        var source = Path.Combine(RunDirectory, "ejemplo-real.pdf");
        WriteRealPdf(source);
        var bytes = await File.ReadAllBytesAsync(source);
        var service = new CompressionService(engine);
        foreach (var profile in new[] { "/printer", "/ebook", "/screen" })
        {
            var progress = new RecordingProgress();
            var result = await service.CompressAsync(source, null, profile, default, progress);
            Check(result.After > 0 && result.Before == bytes.Length, $"Ghostscript integration: {profile}");
            Check(progress.Values.Any(value => value.Stage.StartsWith("Procesando página")) && progress.Values[^1].Percent == 100, "Real Ghostscript page messages drive progress");
            var start = new ProcessStartInfo(engine) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var arg in new[] { "-dSAFER", "-dBATCH", "-dNOPAUSE", "-sDEVICE=nullpage", "-f", result.OutputPath }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var stderr = process.StandardError.ReadToEndAsync();
            var stdout = process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            await Task.WhenAll(stderr, stdout);
            Check(process.ExitCode == 0, "Real output can be reopened by Ghostscript");
        }
        var afterOriginal = await File.ReadAllBytesAsync(source);
        Check(bytes.SequenceEqual(afterOriginal), "Real PDF original preserved");
    }

    private static async Task TestWindow()
    {
        var settingsPath = Path.Combine(RunDirectory, "window-settings.json");
        var window = new MainWindow(settingsPath);
        await (Task)Invoke(window, "RefreshEngineStatus")!;
        Check(window.AllowDrop, "Window accepts file drops");
        await Render(window, "interfaz-inicio.png", 1060, 730);
        Set(window, "_enginePath", FakeEngine);
        var good = Input("lote-bueno.pdf");
        var bad = Input("lote-error.pdf", "FAIL");
        var large = Input("lote-grande.pdf", "LARGE");
        var slow = Input("lote-cancelar.pdf", "SLOW");
        var last = Input("lote-pendiente.PDF");
        Invoke(window, "ApplyFileSelection", new object[] { new[] { good, last }, false });
        Check(window.Jobs.Count == 0, "Single-file mode rejects multiple documents");
        Invoke(window, "ApplyFileSelection", new object[] { new[] { good }, false });
        Check(window.Jobs.Count == 1 && ((TextBlock)window.FindName("ModeText")).Text == "Un archivo", "Single-file mode is explicit");
        Invoke(window, "ApplyFileSelection", new object[] { new[] { last }, false });
        Check(window.Jobs.Count == 1 && window.Jobs[0].InputPath == last && File.Exists(good), "Single-file selection replaces queue without deleting source");
        ((MenuItem)window.FindName("ClearButton")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Invoke(window, "ApplyFileSelection", new object[] { new[] { good, bad, large, slow, last, good, RunDirectory, "missing.txt" }, true });
        Check(window.Jobs.Count == 5, "Queue accepts multiple PDFs, ignores duplicates and unsupported paths");
        Check(((TextBlock)window.FindName("ModeText")).Text == "Varios archivos", "Multiple-file mode is explicit");
        var destination = Path.Combine(RunDirectory, "lote destino");
        Directory.CreateDirectory(destination);
        Invoke(window, "ApplySettings", new AppSettings { Profile = "/ebook", OutputDirectory = destination });
        Check(((TextBlock)window.FindName("SettingsSummary")).Text.Contains(destination), "Selected settings remain visible as a summary");
        Check(AppSettingsStore.Load(settingsPath).OutputDirectory == destination, "Settings are persisted between sessions");
        var compress = (Button)window.FindName("CompressButton");
        compress.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!compress.IsEnabled && !((MenuItem)window.FindName("ConfigMenu")).IsEnabled, "Queue and settings locked during batch");
        await WaitFor(() => window.Jobs[3].Status == "Comprimiendo"
            && File.Exists(Path.Combine(destination, "lote-cancelar-comprimido.pdf"))
            && new FileInfo(Path.Combine(destination, "lote-cancelar-comprimido.pdf")).Length > 0);
        await WaitFor(() => window.Jobs[3].ProgressPercent > 0);
        Check(window.Jobs[3].ProgressPercent is > 0 and < 100, "Active file shows an intermediate percentage");
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        await Render(window, "interfaz-compresion.png", 1060, 730);
        ((Button)window.FindName("CancelButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => Get(window, "_cancellation") is null);
        Check(window.Jobs[0].Status == "Comprimido" && window.Jobs[0].CanReveal, "Completed batch file is revealable");
        Check(window.Jobs[0].ProgressPercent == 100 && window.Jobs[0].ProgressStage == "Guardado", "Saved document shows 100 percent in its own row");
        Check(window.Jobs[1].Status == "Error" && window.Jobs[2].Status == "Sin reducción", "Batch continues after PDF error and flags growth");
        Check(window.Jobs[3].Status == "Cancelado" && window.Jobs[4].Status == "Cancelado", "Current and pending files are cancelled");
        Check(!File.Exists(Path.Combine(destination, "lote-cancelar-comprimido.pdf")), "Batch cancellation cleans partial output");
        Check(compress.IsEnabled && ((MenuItem)window.FindName("ConfigMenu")).IsEnabled, "Retry controls restored after cancellation");
        Check(!window.Jobs[3].IsProgressIndeterminate && window.Jobs[3].ProgressPercent < 100, "Cancelled row stops animation and keeps partial percentage");
        var grid = (DataGrid)window.FindName("FilesGrid");
        grid.SelectedItem = window.Jobs[2];
        Check(((TextBlock)window.FindName("DetailText")).Text.Contains("más"), "Selected larger file explains growth");
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Show();
        window.Hide();
        await Task.Delay(100);
        Set(window, "_enginePath", FakeEngine);
        await Render(window, "interfaz-lote.png", 1000, 820);
        await Render(window, "interfaz-pequena.png", 620, 440);

        await File.WriteAllTextAsync(bad, "%PDF-1.4\nOK" + new string(' ', 2048));
        await File.WriteAllTextAsync(slow, "%PDF-1.4\nOK" + new string(' ', 2048));
        var firstOutput = window.Jobs[0].Result!.OutputPath;
        compress.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => Get(window, "_cancellation") is null);
        Check(window.Jobs.All(job => !job.NeedsProcessing), "Retry processes pending/error/cancelled files");
        Check(((ProgressBar)window.FindName("BatchProgress")).Value == 100, "Completed batch reaches 100 before queue edits");
        Check(window.Jobs[0].Result!.OutputPath == firstOutput && Directory.GetFiles(destination, "lote-bueno-comprimido*.pdf").Length == 1, "Retry skips previously completed files");
        grid.SelectedItem = window.Jobs[0];
        ((Button)window.FindName("RemoveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.Jobs.Count == 4 && File.Exists(firstOutput), "Removing queue item preserves generated PDF");
        CheckProgressReset(window, "Removing a selected file");
        var extra = Input("nuevo-despues-de-quitar.pdf");
        Invoke(window, "ApplyFileSelection", new object[] { new[] { extra }, true });
        CheckProgressReset(window, "Adding a new file");
        compress.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => Get(window, "_cancellation") is null);
        Check(((ProgressBar)window.FindName("BatchProgress")).Value == 100, "New batch finishes before clearing");
        ((MenuItem)window.FindName("ClearButton")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(window.Jobs.Count == 0 && !compress.IsEnabled, "Clearing queue resets action state");
        CheckProgressReset(window, "Clearing the full list");
        Check(!((TextBlock)window.FindName("DetailText")).Text.Contains(firstOutput), "Clearing the list removes old result details");
        await Render(window, "interfaz-lista-limpia.png", 1060, 730);
        Set(window, "_enginePath", FakeEngine);
        var closingInput = Input("cerrar-durante-compresion.pdf", "SLOW");
        Set(window, "_enginePath", FakeEngine);
        Invoke(window, "ApplyFileSelection", new object[] { new[] { closingInput }, false });
        compress.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var closingOutput = Path.Combine(destination, "cerrar-durante-compresion-comprimido.pdf");
        await WaitFor(() => File.Exists(closingOutput) && new FileInfo(closingOutput).Length > 0);
        window.Close();
        await WaitFor(() => Get(window, "_cancellation") is null);
        Check(window.Jobs[0].Status == "Cancelado" && !File.Exists(closingOutput), "Closing window cancels engine and removes partial output");
    }

    private static async Task Render(Window window, string name, double width, double height)
    {
        window.MinWidth = 0;
        window.MinHeight = 0;
        window.Width = width;
        window.Height = height;
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var content = (FrameworkElement)window.Content;
        content.UpdateLayout();
        var actualWidth = content.ActualWidth;
        var actualHeight = content.ActualHeight;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(actualWidth), (int)Math.Ceiling(actualHeight), 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var drawing = background.RenderOpen()) drawing.DrawRectangle(window.Background, null, new Rect(0, 0, actualWidth, actualHeight));
        bitmap.Render(background);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(RunDirectory, name));
        encoder.Save(file);
        Check(actualHeight > 0 && actualHeight <= height && actualWidth > 0 && actualWidth <= width, $"Layout at {width}x{height}");
        var pageView = window.Content as PdfToolsView
            ?? (window is MainWindow main ? ((ContentControl)main.FindName("ToolHost")).Content as PdfToolsView : null);
        if (pageView is not null)
        {
            var execute = (Button)pageView.FindName("RunButton");
            var executePosition = execute.TranslatePoint(new Point(0, 0), content);
            Check(executePosition.Y >= 0 && executePosition.Y + execute.ActualHeight <= actualHeight, "Page tool action stays visible without scrolling");
        }
        if (window is MainWindow && pageView is null)
        {
            var grid = (DataGrid)window.FindName("FilesGrid");
            if (grid.Visibility == Visibility.Visible)
            {
                Check(grid.Columns[1].Visibility == Visibility.Collapsed || grid.Columns[1].ActualWidth >= 80, "Result sizes stay readable or move into the document cell");
                Check(grid.Columns[3].ActualWidth >= 190, "Per-file progress stays readable in narrow windows");
                Check(grid.Columns[4].ActualWidth >= 90, "Reveal-file action stays readable in narrow windows");
                var revealButtons = VisualChildren<Button>(grid).Where(button => button.Name == "RevealFileButton" && button.IsVisible).ToArray();
                Check(revealButtons.Length > 0, "Table reveal buttons are realized for alignment verification");
                foreach (var button in revealButtons)
                {
                    var cell = Ancestor<DataGridCell>(button)!;
                    var row = Ancestor<DataGridRow>(button)!;
                    var pointInRow = button.TranslatePoint(new Point(0, 0), row);
                    var pointInCell = button.TranslatePoint(new Point(0, 0), cell);
                    Check(Math.Abs(pointInRow.Y + button.ActualHeight / 2 - row.ActualHeight / 2) <= 1,
                        "Ver is vertically centered in its document row");
                    Check(Math.Abs(pointInCell.X + button.ActualWidth / 2 - cell.ActualWidth / 2) <= 1,
                        "Ver is horizontally centered in its action column");
                    Check(pointInRow.Y >= 0 && pointInRow.Y + button.ActualHeight <= row.ActualHeight,
                        "Ver stays inside row bounds");
                }
            }
            var action = (Button)window.FindName("CompressButton");
            var actionPosition = action.TranslatePoint(new Point(0, 0), content);
            Check(actionPosition.Y >= 0 && actionPosition.Y + action.ActualHeight <= actualHeight, "Compression action stays visible without scrolling");
        }
        window.Hide();
    }

    private static void CheckProgressReset(MainWindow window, string action)
    {
        Check(((ProgressBar)window.FindName("BatchProgress")).Value == 0
            && ((TextBlock)window.FindName("BatchPercentText")).Text == "0%"
            && ((Grid)window.FindName("BatchProgressPanel")).Visibility == Visibility.Collapsed,
            action + " resets and hides the old batch percentage");
        Check(!((TextBlock)window.FindName("StatusText")).Text.StartsWith("Trabajo terminado"), action + " clears the previous job summary");
    }

    private static IEnumerable<T> VisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in VisualChildren<T>(child)) yield return nested;
        }
    }
    private static T? Ancestor<T>(DependencyObject child) where T : DependencyObject
    {
        for (var parent = VisualTreeHelper.GetParent(child); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is T match) return match;
        return null;
    }

    private static async Task TestImageCompression()
    {
        var engine = CompressionService.FindGhostscript()!;
        var source = Path.Combine(RunDirectory, "foto-150ppp.pdf");
        WriteImagePdf(source);
        var legacy = Path.Combine(RunDirectory, "foto-perfil-anterior.pdf");
        await RunEngine(engine, "-dSAFER", "-dBATCH", "-dNOPAUSE", "-sDEVICE=pdfwrite", "-dPDFSETTINGS=/ebook", $"-sOutputFile={legacy}", "-f", source);
        var destination = Path.Combine(RunDirectory, "perfiles-imagen");
        Directory.CreateDirectory(destination);
        var service = new CompressionService(engine);
        var balanced = await service.CompressAsync(source, destination, "/ebook", default);
        var strong = await service.CompressAsync(source, destination, "/screen", default);
        var legacySize = new FileInfo(legacy).Length;
        Console.WriteLine($"BENCHMARK image PDF: original={balanced.Before}, previous ebook={legacySize}, balanced={balanced.After}, strong={strong.After} bytes");
        Check(balanced.After < legacySize * 0.85, "Balanced improves compression on an already-JPEG PDF versus previous settings");
        Check(strong.After < balanced.After, "Strong further reduces the controlled image fixture");
        var textFile = Path.Combine(RunDirectory, "texto-conservado.txt");
        await RunEngine(engine, "-dSAFER", "-dBATCH", "-dNOPAUSE", "-sDEVICE=txtwrite", $"-sOutputFile={textFile}", "-f", balanced.OutputPath);
        var text = await File.ReadAllTextAsync(textFile);
        Check(text.Contains("FGJE COMPRESSION TEST"), "Balanced retains selectable text instead of rasterizing the document");
        foreach (var file in new[] { balanced.OutputPath, strong.OutputPath })
            await RunEngine(engine, "-dSAFER", "-dBATCH", "-dNOPAUSE", "-sDEVICE=nullpage", "-f", file);
        Check(true, "Both image profile outputs reopen successfully");
    }

    private static async Task RunEngine(string engine, params string[] arguments)
    {
        var start = new ProcessStartInfo(engine) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        await Task.WhenAll(error, output);
        if (process.ExitCode != 0) throw new Exception("Ghostscript: " + await error);
    }

    private static void WriteImagePdf(string path)
    {
        const int width = 1200, height = 1600;
        var pixels = new byte[width * height * 3];
        var random = new Random(6421);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var index = (y * width + x) * 3;
                pixels[index] = (byte)Math.Clamp(40 + x * 170 / width + random.Next(-18, 19), 0, 255);
                pixels[index + 1] = (byte)Math.Clamp(35 + y * 160 / height + random.Next(-18, 19), 0, 255);
                pixels[index + 2] = (byte)Math.Clamp(80 + (x + y) * 100 / (width + height) + random.Next(-18, 19), 0, 255);
            }
        var bitmap = BitmapSource.Create(width, height, 150, 150, PixelFormats.Rgb24, null, pixels, width * 3);
        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var jpeg = new MemoryStream();
        encoder.Save(jpeg);
        using var file = File.Create(path);
        var offsets = new List<long> { 0 };
        void Write(string value) => file.Write(Encoding.ASCII.GetBytes(value));
        void Add(string value)
        {
            offsets.Add(file.Position);
            Write($"{offsets.Count - 1} 0 obj\n{value}\nendobj\n");
        }
        Write("%PDF-1.4\n");
        Add("<< /Type /Catalog /Pages 2 0 R >>");
        Add("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> /XObject << /Im0 6 0 R >> >> /Contents 5 0 R >>");
        Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        var content = "q 576 0 0 768 18 12 cm /Im0 Do Q\nBT /F1 18 Tf 36 760 Td (FGJE COMPRESSION TEST) Tj ET\n";
        Add($"<< /Length {content.Length} >>\nstream\n{content}endstream");
        offsets.Add(file.Position);
        Write($"6 0 obj\n<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
        jpeg.Position = 0;
        jpeg.CopyTo(file);
        Write("\nendstream\nendobj\n");
        var xref = file.Position;
        Write($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) Write($"{offset:0000000000} 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }

    private static async Task TestSettingsAndModeDialogs()
    {
        var path = Path.Combine(RunDirectory, "settings-roundtrip.json");
        Check(AppSettingsStore.Load(path).Profile == "/printer", "First launch uses conservative defaults");
        await File.WriteAllTextAsync(path, "broken json");
        Check(AppSettingsStore.Load(path).Profile == "/printer", "Corrupt settings recover safely");
        var original = new AppSettings { Profile = "/ebook" };
        var settings = new SettingsWindow(original) { ShowActivated = false, ShowInTaskbar = false };
        ((RadioButton)settings.FindName("Strong")).IsChecked = true;
        ((RadioButton)settings.FindName("CustomDestination")).IsChecked = true;
        Check(!settings.TryGetSettings(out _), "Settings require a valid custom destination");
        Set(settings, "_destination", RunDirectory);
        Check(settings.TryGetSettings(out var chosen) && chosen.Profile == "/screen" && chosen.OutputDirectory == RunDirectory, "Configuration controls return quality and destination");
        Check(original.Profile == "/ebook" && original.OutputDirectory is null, "Editing settings does not mutate original before save");
        AppSettingsStore.Save(path, chosen);
        Check(AppSettingsStore.Load(path) == chosen, "Settings round-trip retains quality and destination");
        await Render(settings, "interfaz-configuracion.png", 560, 610);
        settings.Close();

        var preview = new SelectionModeWindow { ShowActivated = false, ShowInTaskbar = false };
        await Render(preview, "interfaz-elegir-modo.png", 500, 315);
        preview.Close();
        foreach (var multiple in new[] { false, true })
        {
            var mode = new SelectionModeWindow { ShowActivated = false, ShowInTaskbar = false };
            mode.Loaded += (_, _) => mode.Dispatcher.BeginInvoke(new Action(() =>
                ((Button)mode.FindName(multiple ? "MultipleButton" : "SingleButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
            Check(mode.ShowDialog() == true && mode.MultipleFiles == multiple, "Selection dialog returns requested single/multiple mode");
        }
    }

    private sealed class RecordingProgress : IProgress<CompressionProgress>
    {
        public List<CompressionProgress> Values { get; } = [];
        public void Report(CompressionProgress value) => Values.Add(value);
    }

    private static void WriteRealPdf(string path)
    {
        using var file = File.Create(path);
        void Write(string text) { var bytes = Encoding.ASCII.GetBytes(text); file.Write(bytes); }
        var offsets = new List<long> { 0 };
        Write("%PDF-1.4\n");
        var stream = "BT /F1 24 Tf 60 740 Td (FGJE COMPRESS PDF - Documento de prueba) Tj ET\n";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {stream.Length} >>\nstream\n{stream}endstream"
        };
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(file.Position);
            Write($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = file.Position;
        Write($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) Write($"{offset:0000000000} 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }

    private static object? Invoke(object target, string name, params object[] args) =>
        target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
    private static object? Get(object target, string name) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
    private static void Set(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
        _checks++;
        Console.WriteLine("PASS: " + message);
    }
    private static async Task Throws<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { Check(true, typeof(T).Name); return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
    private static async Task WaitFor(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("Timed out waiting for external process or UI state.");
            await Task.Delay(40);
        }
    }
}

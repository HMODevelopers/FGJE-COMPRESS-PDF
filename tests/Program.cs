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

internal static class Program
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
                await TestWindow();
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
        if (input.Contains("SLOW")) Thread.Sleep(30000);
        if (input.Contains("FAIL"))
        {
            Console.Out.Write(new string('o', 100000));
            Console.Error.Write("Simulated PDF failure " + new string('e', 100000));
            return 1;
        }
        var length = input.Contains("LARGE") ? 8192 : input.Contains("EQUAL") ? new FileInfo(args[^1]).Length : 64;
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

        var sameFolder = await service.CompressAsync(source, null, "/printer", default);
        Check(Path.GetDirectoryName(sameFolder.OutputPath) == RunDirectory, "Default output beside original");
        var large = await service.CompressAsync(Input("grande.pdf", "LARGE"), destination, "/ebook", default);
        Check(!large.HasReduction && large.ChangePercent > 0 && large.Summary.Contains("más"), "Larger output reports actual growth");
        Check(File.Exists(large.OutputPath), "Larger output remains available to inspect");
        var equal = await service.CompressAsync(Input("igual.pdf", "EQUAL"), destination, "/ebook", default);
        Check(!equal.HasReduction && equal.ChangePercent == 0 && equal.Summary.Contains("sin reducción"), "Equal output is reported honestly");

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
        var task = service.CompressAsync(slow, destination, "/ebook", cancellation.Token);
        var partial = Path.Combine(destination, "cancelar-comprimido.pdf");
        await WaitFor(() => File.Exists(partial) && new FileInfo(partial).Length > 0);
        var timer = Stopwatch.StartNew();
        cancellation.Cancel();
        await Throws<OperationCanceledException>(() => task);
        Check(timer.Elapsed < TimeSpan.FromSeconds(5), "Active engine stops promptly on cancellation");
        Check(!File.Exists(partial) && File.Exists(slow), "Cancellation removes partial output and preserves original");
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
            var result = await service.CompressAsync(source, null, profile, default);
            Check(result.After > 0 && result.Before == bytes.Length, $"Ghostscript integration: {profile}");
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
        var window = new MainWindow();
        await (Task)Invoke(window, "RefreshEngineStatus")!;
        Check(window.AllowDrop, "Window accepts file drops");
        Set(window, "_enginePath", FakeEngine);
        var good = Input("lote-bueno.pdf");
        var bad = Input("lote-error.pdf", "FAIL");
        var large = Input("lote-grande.pdf", "LARGE");
        var slow = Input("lote-cancelar.pdf", "SLOW");
        var last = Input("lote-pendiente.PDF");
        Invoke(window, "AddFiles", new object[] { new[] { good, bad, large, slow, last, good, RunDirectory, "missing.txt" } });
        Check(window.Jobs.Count == 5, "Queue accepts multiple PDFs, ignores duplicates and unsupported paths");
        var destination = Path.Combine(RunDirectory, "lote destino");
        Directory.CreateDirectory(destination);
        Set(window, "_destination", destination);
        ((RadioButton)window.FindName("CustomDestination")).IsChecked = true;
        Check(((TextBlock)window.FindName("DestinationText")).Text == destination, "Selected destination is visible");
        var compress = (Button)window.FindName("CompressButton");
        compress.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!compress.IsEnabled && !((StackPanel)window.FindName("SettingsPanel")).IsEnabled, "Queue and settings locked during batch");
        await WaitFor(() => window.Jobs[3].Status == "Comprimiendo"
            && File.Exists(Path.Combine(destination, "lote-cancelar-comprimido.pdf"))
            && new FileInfo(Path.Combine(destination, "lote-cancelar-comprimido.pdf")).Length > 0);
        ((Button)window.FindName("CancelButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => Get(window, "_cancellation") is null);
        Check(window.Jobs[0].Status == "Comprimido" && window.Jobs[0].CanReveal, "Completed batch file is revealable");
        Check(window.Jobs[1].Status == "Error" && window.Jobs[2].Status == "Sin reducción", "Batch continues after PDF error and flags growth");
        Check(window.Jobs[3].Status == "Cancelado" && window.Jobs[4].Status == "Cancelado", "Current and pending files are cancelled");
        Check(!File.Exists(Path.Combine(destination, "lote-cancelar-comprimido.pdf")), "Batch cancellation cleans partial output");
        Check(compress.IsEnabled && ((StackPanel)window.FindName("SettingsPanel")).IsEnabled, "Retry controls restored after cancellation");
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
        Check(window.Jobs[0].Result!.OutputPath == firstOutput && Directory.GetFiles(destination, "lote-bueno-comprimido*.pdf").Length == 1, "Retry skips previously completed files");
        grid.SelectedItem = window.Jobs[0];
        ((Button)window.FindName("RemoveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.Jobs.Count == 4 && File.Exists(firstOutput), "Removing queue item preserves generated PDF");
        ((Button)window.FindName("ClearButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.Jobs.Count == 0 && !compress.IsEnabled, "Clearing queue resets action state");
        var closingInput = Input("cerrar-durante-compresion.pdf", "SLOW");
        Set(window, "_enginePath", FakeEngine);
        Invoke(window, "AddFiles", new object[] { new[] { closingInput } });
        compress.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var closingOutput = Path.Combine(destination, "cerrar-durante-compresion-comprimido.pdf");
        await WaitFor(() => File.Exists(closingOutput) && new FileInfo(closingOutput).Length > 0);
        window.Close();
        await WaitFor(() => Get(window, "_cancellation") is null);
        Check(window.Jobs[0].Status == "Cancelado" && !File.Exists(closingOutput), "Closing window cancels engine and removes partial output");
    }

    private static async Task Render(MainWindow window, string name, double width, double height)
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
        Check(((DataGrid)window.FindName("FilesGrid")).Columns[1].ActualWidth >= 80, "Result columns remain readable");
        var action = (Button)window.FindName("CompressButton");
        var actionPosition = action.TranslatePoint(new Point(0, 0), content);
        Check(actionPosition.Y >= 0 && actionPosition.Y + action.ActualHeight <= actualHeight, "Compression action stays visible without scrolling");
        window.Hide();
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

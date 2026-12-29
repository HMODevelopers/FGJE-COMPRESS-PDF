using ComprimePDF;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Interop;

internal static partial class Program
{
    private static string ToolsDirectory => Path.Combine(RunDirectory, "herramientas");
    private static string ToolA => Path.Combine(ToolsDirectory, "documento A.pdf");
    private static string ToolB => Path.Combine(ToolsDirectory, "documento B.pdf");

    private static async Task TestPageTools()
    {
        Directory.CreateDirectory(ToolsDirectory);
        WriteToolsFixture(ToolA, "A", 3, 600);
        WriteToolsFixture(ToolB, "B", 2, 700, rotateLast: true);
        var originalA = File.ReadAllBytes(ToolA);
        var originalB = File.ReadAllBytes(ToolB);
        var service = new PdfPageTools();
        var info = await service.InspectAsync(ToolA);
        Check(info.PageCount == 3 && info.Bytes == originalA.Length && info.Name == "documento A.pdf", "PDF tool reads page count and size locally");
        var outputDirectory = Path.Combine(ToolsDirectory, "resultados");
        Directory.CreateDirectory(outputDirectory);
        var existing = Path.Combine(outputDirectory, "unido.pdf");
        File.WriteAllText(existing, "EXISTING FILE");
        var progress = new ToolProgressRecorder();
        var merged = await service.MergeAsync([ToolB, ToolA], outputDirectory, "unido.pdf", progress: progress);
        Check(merged.PageCount == 5 && merged.Path.EndsWith("unido-2.pdf"), "Merge combines documents and chooses a unique output name");
        Check(File.ReadAllText(existing) == "EXISTING FILE", "Merge never overwrites an existing target");
        Check(Widths(merged.Path).SequenceEqual(Widths(ToolB).Concat(Widths(ToolA))), "Merge preserves the selected document and page order");
        using (var document = PdfReader.Open(merged.Path, PdfDocumentOpenMode.Import))
            Check(document.Pages[1].Rotate == 90, "Merge preserves page rotation");
        var mergedText = Path.Combine(ToolsDirectory, "texto-unido.txt");
        await RunEngine(CompressionService.FindGhostscript()!, "-dSAFER", "-dBATCH", "-dNOPAUSE", "-sDEVICE=txtwrite", $"-sOutputFile={mergedText}", "-f", merged.Path);
        var text = File.ReadAllText(mergedText);
        Check(text.IndexOf("Doc B Page 1", StringComparison.Ordinal) < text.IndexOf("Doc A Page 1", StringComparison.Ordinal) && text.Contains("Doc A Page 3"), "Merged PDF retains selectable text in document order");
        Check(progress.Values[^1].Percent == 100 && progress.Values[^1].Completed == merged, "Merge reports 100 only with the saved output");
        CheckToolProgress(progress, "Merge progress");

        var plan = PdfSplitPlan.Create(5, PdfSplitMode.Ranges, "1-4, 5");
        var splitProgress = new ToolProgressRecorder();
        var split = await service.SplitAsync(merged.Path, outputDirectory, plan, progress: splitProgress);
        Check(split.Count == 2 && split.Select(result => result.PageCount).SequenceEqual([4, 1]), "Custom ranges create one PDF per range");
        Check(Widths(split[0].Path).SequenceEqual(Widths(merged.Path).Take(4)), "Split preserves content order inside a range");
        Check(Widths(split[1].Path).SequenceEqual(Widths(merged.Path).Skip(4)), "Split selects the exact final range");
        CheckToolProgress(splitProgress, "Uneven range progress");
        var everyPage = await service.SplitAsync(ToolA, outputDirectory, PdfSplitPlan.Create(3, PdfSplitMode.EveryPage));
        Check(everyPage.Count == 3 && everyPage.All(result => result.PageCount == 1), "Every-page split produces separate one-page PDFs");
        var groups = PdfSplitPlan.Create(5, PdfSplitMode.Groups, groupSize: 2);
        Check(groups.Select(range => range.Count).SequenceEqual([2, 2, 1]), "Page groups keep the shorter final group");
        var grouped = await service.SplitAsync(merged.Path, outputDirectory, groups);
        Check(grouped.Select(result => result.PageCount).SequenceEqual([2, 2, 1]), "Grouped output files match their planned page counts");
        Check(PdfSplitPlan.Create(5, PdfSplitMode.Ranges, " 2 - 3 ; 1 ").Select(range => range.Label).SequenceEqual(["2-3", "1"]), "Range parsing accepts spaces and semicolons while retaining requested order");
        foreach (var invalid in new[] { "", "0", "6", "3-1", "1-9", "1,", "abc", "999999999999" })
            await Throws<ArgumentException>(() => Task.FromResult(PdfSplitPlan.Create(5, PdfSplitMode.Ranges, invalid)));
        await Throws<ArgumentException>(() => Task.FromResult(PdfSplitPlan.Create(5, PdfSplitMode.Groups, groupSize: 0)));
        await Throws<ArgumentException>(() => service.SplitAsync(ToolA, outputDirectory, [new PdfPageRange(1, 4)]));
        await Throws<ArgumentException>(() => service.MergeAsync([ToolA], outputDirectory, "single.pdf"));
        await Throws<ArgumentException>(() => service.MergeAsync([ToolA, ToolB], outputDirectory, "../unsafe.pdf"));
        await Throws<DirectoryNotFoundException>(() => service.MergeAsync([ToolA, ToolB], Path.Combine(ToolsDirectory, "missing"), "output.pdf"));
        var broken = Path.Combine(ToolsDirectory, "dañado.pdf");
        File.WriteAllText(broken, "NOT A PDF");
        await Throws<InvalidDataException>(() => service.InspectAsync(broken));
        await Throws<InvalidDataException>(() => service.MergeAsync([ToolA, broken], outputDirectory, "broken-output.pdf"));
        Check(!File.Exists(Path.Combine(outputDirectory, "broken-output.pdf")), "Unreadable merge input leaves no incomplete result");

        var photo = Path.Combine(RunDirectory, "foto-150ppp.pdf");
        var photoMerge = await service.MergeAsync([photo, ToolA], outputDirectory, "imagen-unida.pdf");
        Check(ImageBytes(photo).SequenceEqual(ImageBytes(photoMerge.Path)), "Merge preserves encoded image data without recompression");
        var photoSplit = await service.SplitAsync(photoMerge.Path, outputDirectory, [new PdfPageRange(1, 1)]);
        Check(ImageBytes(photo).SequenceEqual(ImageBytes(photoSplit[0].Path)), "Split preserves encoded image data without recompression");

        var concurrent = await Task.WhenAll(service.MergeAsync([ToolA, ToolB], outputDirectory, "concurrente.pdf"), service.MergeAsync([ToolB, ToolA], outputDirectory, "concurrente.pdf"));
        Check(concurrent.Select(result => result.Path).Distinct().Count() == 2, "Concurrent merges cannot overwrite each other");
        var besideOriginal = await service.MergeAsync([ToolA, ToolB], ToolsDirectory, Path.GetFileName(ToolA));
        Check(besideOriginal.Path != ToolA, "Selecting an original filename generates a separate result");

        var cancelledDirectory = Path.Combine(ToolsDirectory, "cancelados");
        Directory.CreateDirectory(cancelledDirectory);
        using (var cancellation = new CancellationTokenSource())
        {
            var cancelProgress = new ToolProgressRecorder(value => { if (value.Message.StartsWith("Uniendo", StringComparison.Ordinal)) cancellation.Cancel(); });
            await Throws<OperationCanceledException>(() => service.MergeAsync([ToolA, ToolB], cancelledDirectory, "cancelado.pdf", cancellation.Token, cancelProgress));
            Check(!Directory.EnumerateFiles(cancelledDirectory).Any(), "Cancelling merge before save leaves no result or temporary file");
        }
        using (var cancellation = new CancellationTokenSource())
        {
            var cancelSave = new ToolProgressRecorder(value => { if (value.Message.StartsWith("Guardando", StringComparison.Ordinal)) cancellation.Cancel(); });
            await Throws<OperationCanceledException>(() => service.MergeAsync([ToolA, ToolB], cancelledDirectory, "cancelar-guardado.pdf", cancellation.Token, cancelSave));
            Check(!Directory.EnumerateFiles(cancelledDirectory).Any(), "Cancelling at the save boundary leaves no partial PDF");
        }
        using (var cancellation = new CancellationTokenSource())
        {
            var cancelSplit = new ToolProgressRecorder(value => { if (value.Completed is not null) cancellation.Cancel(); });
            await Throws<OperationCanceledException>(() => service.SplitAsync(ToolA, cancelledDirectory, PdfSplitPlan.Create(3, PdfSplitMode.EveryPage), cancellation.Token, cancelSplit));
            Check(Directory.GetFiles(cancelledDirectory, "*.pdf").Length == 1 && cancelSplit.Values.Count(value => value.Completed is not null) == 1, "Cancelling split preserves only the completed part");
            Check(!Directory.GetFiles(cancelledDirectory, "*.tmp").Any(), "Cancelled split cleans temporary files");
        }
        Check(originalA.SequenceEqual(File.ReadAllBytes(ToolA)) && originalB.SequenceEqual(File.ReadAllBytes(ToolB)), "All merge and split operations preserve original bytes");
    }

    private static async Task TestPageToolsView()
    {
        var directory = Path.Combine(ToolsDirectory, "interfaz-resultados");
        Directory.CreateDirectory(directory);
        var merge = new PdfToolsView(PdfToolMode.Merge, directory);
        var mergeHost = TestHost(merge);
        await merge.LoadFilesAsync([ToolA, ToolB, ToolA]);
        Check(merge.Inputs.Count == 2, "Merge window loads PDFs and skips duplicates");
        var grid = (DataGrid)merge.FindName("SourcesGrid");
        grid.SelectedItem = merge.Inputs[1];
        ((Button)merge.FindName("MoveUpButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(merge.Inputs[0].Path == ToolB, "Merge window reorders selected documents");
        ((TextBox)merge.FindName("MergeNameText")).Text = "union-desde-interfaz.pdf";
        await Render(mergeHost, "herramienta-unir.png", 890, 760);
        var run = (Button)merge.FindName("RunButton");
        Check(run.IsEnabled, "Merge action enabled with two valid documents");
        mergeHost.Show();
        run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => Get(merge, "_cancellation") is null);
        Check(merge.Outputs.Count == 1 && Widths(merge.Outputs[0].Path).SequenceEqual(Widths(ToolB).Concat(Widths(ToolA))), "Merge window saves documents in its displayed order");
        Check(((ProgressBar)merge.FindName("WorkProgress")).Value == 100 && ((TextBlock)merge.FindName("PercentText")).Text == "100%", "Merge window shows completed storage percentage");
        var saved = merge.Outputs[0].Path;
        await Render(mergeHost, "herramienta-unir-resultados.png", 890, 760);
        grid.SelectedItem = merge.Inputs[0];
        ((Button)merge.FindName("RemoveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(merge.Inputs.Count == 1 && merge.Outputs.Count == 0 && !run.IsEnabled && File.Exists(saved), "Removing merge input resets results without deleting the saved PDF");
        CheckToolUiReset(merge, "Remove merge input");
        ((Button)merge.FindName("ClearButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(merge.Inputs.Count == 0, "Clear merge resets input list");
        CheckToolUiReset(merge, "Clear merge");
        mergeHost.Close();

        var split = new PdfToolsView(PdfToolMode.Split, directory);
        var splitHost = TestHost(split);
        await split.LoadFilesAsync([ToolA, ToolB]);
        Check(split.Inputs.Count == 0, "Split window rejects selecting multiple source documents");
        await split.LoadFilesAsync([ToolA]);
        ((TextBox)split.FindName("RangesText")).Text = "1-2, 3";
        await Render(splitHost, "herramienta-dividir.png", 890, 800);
        var splitRun = (Button)split.FindName("RunButton");
        Check(splitRun.IsEnabled && ((TextBlock)split.FindName("PlanText")).Text.Contains("2 archivo"), "Split window previews output count for custom ranges");
        splitHost.Show();
        splitRun.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => Get(split, "_cancellation") is null);
        Check(split.Outputs.Select(output => output.PageCount).SequenceEqual([2, 1]), "Split window creates selected ranges");
        await Render(splitHost, "herramienta-dividir-resultados.png", 890, 800);
        ((TextBox)split.FindName("RangesText")).Text = "0-999";
        Check(!splitRun.IsEnabled && split.Outputs.Count == 0, "Invalid ranges disable execution and clear stale results");
        CheckToolUiReset(split, "Change split ranges");
        ((RadioButton)split.FindName("EveryPageMode")).IsChecked = true;
        Check(splitRun.IsEnabled, "Every-page option does not require valid custom ranges");
        splitRun.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => Get(split, "_cancellation") is null);
        Check(split.Outputs.Count == 3 && split.Outputs.All(output => output.PageCount == 1), "Every-page UI creates one output per page");
        ((RadioButton)split.FindName("GroupsMode")).IsChecked = true;
        ((TextBox)split.FindName("GroupSizeText")).Text = "2";
        splitRun.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => Get(split, "_cancellation") is null);
        Check(split.Outputs.Select(output => output.PageCount).SequenceEqual([2, 1]), "Group UI keeps the shorter final group");
        ((TextBox)split.FindName("GroupSizeText")).Text = "0";
        Check(!splitRun.IsEnabled, "Zero group size is rejected before execution");
        ((Button)split.FindName("ClearButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(split.Inputs.Count == 0, "Clearing split removes the current source");
        CheckToolUiReset(split, "Clear split");
        splitHost.Close();
    }

    private static Window TestHost(PdfToolsView view) => new()
    {
        Content = view, Style = (Style)Application.Current.FindResource(typeof(Window)),
        ShowActivated = false, ShowInTaskbar = false, Width = 890, Height = 760
    };

    private static void CheckToolUiReset(PdfToolsView window, string action) =>
        Check(((ProgressBar)window.FindName("WorkProgress")).Value == 0
            && ((TextBlock)window.FindName("PercentText")).Text == "0%"
            && ((Grid)window.FindName("ProgressPanel")).Visibility == Visibility.Collapsed,
            action + " resets progress and percentage");

    private static async Task TestSingleWindowNavigation()
    {
        var directory = Path.Combine(ToolsDirectory, "navegacion");
        Directory.CreateDirectory(directory);
        var main = new MainWindow(Path.Combine(directory, "settings.json")) { ShowActivated = false, ShowInTaskbar = false };
        await (Task)Invoke(main, "RefreshEngineStatus")!;
        Invoke(main, "ApplySettings", new AppSettings { OutputDirectory = directory });
        main.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Invoke(main, "ApplyFileSelection", new object[] { new[] { ToolA, ToolB }, true });
        ((Button)main.FindName("CompressButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => Get(main, "_cancellation") is null);
        Check(main.Jobs.All(job => job.Result is not null), "Compression completes before switching tools");
        var compressionJobs = main.Jobs.ToArray();
        var compressionResults = main.Jobs.Select(job => job.Result!.OutputPath).ToArray();
        var handle = new WindowInteropHelper(main).Handle;
        var geometry = (main.Left, main.Top, main.Width, main.Height);
        var windows = Application.Current.Windows.Count;

        ((MenuItem)main.FindName("MergePdfMenuItem")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var host = (ContentControl)main.FindName("ToolHost");
        var merge = (PdfToolsView)host.Content;
        await WaitFor(() => !merge.IsBusy);
        Check(merge.Mode == PdfToolMode.Merge && Window.GetWindow(merge) == main, "Merge is embedded in the existing main window");
        Check(Application.Current.Windows.Count == windows && new WindowInteropHelper(main).Handle == handle, "Opening Merge creates no additional native window");
        Check(geometry == (main.Left, main.Top, main.Width, main.Height), "Switching tools preserves window position and size");
        Check(merge.Inputs.Count == 2 && ((Border)main.FindName("DocumentsPanel")).Visibility == Visibility.Collapsed, "Merge replaces the compression workspace and reuses initial inputs");
        var grid = (DataGrid)merge.FindName("SourcesGrid");
        grid.SelectedItem = merge.Inputs[1];
        ((Button)merge.FindName("MoveUpButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ((TextBox)merge.FindName("MergeNameText")).Text = "estado-unir.pdf";
        ((Button)merge.FindName("RunButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => !merge.IsBusy);
        Check(merge.Outputs.Count == 1, "Embedded Merge saves its output");
        var mergeOutput = merge.Outputs[0].Path;
        await Render(main, "ventana-unica-unir.png", 1060, 800);
        main.Show();

        ((MenuItem)main.FindName("SplitPdfMenuItem")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var split = (PdfToolsView)host.Content;
        await WaitFor(() => !split.IsBusy);
        Check(split.Mode == PdfToolMode.Split && Window.GetWindow(split) == main && Application.Current.Windows.Count == windows, "Split uses the same main window without opening another");
        Check(split.Inputs.Count == 1 && split.Inputs[0].Path == ToolB, "First visit to Split reuses the selected source from Merge");
        ((TextBox)split.FindName("RangesText")).Text = "1, 2";
        ((Button)split.FindName("RunButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => !split.IsBusy);
        Check(split.Outputs.Count == 2, "Embedded Split produces the requested parts");
        var splitOutputs = split.Outputs.Select(output => output.Path).ToArray();
        await Render(main, "ventana-unica-dividir.png", 1060, 800);
        main.Show();

        ((MenuItem)main.FindName("CompressionPdfMenuItem")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(host.Visibility == Visibility.Collapsed && ((Border)main.FindName("DocumentsPanel")).Visibility == Visibility.Visible, "Compression workspace returns inside the same window");
        Check(main.Jobs.SequenceEqual(compressionJobs) && main.Jobs.Select(job => job.Result!.OutputPath).SequenceEqual(compressionResults), "Compression retains original rows and completed results during navigation");
        Check(((ProgressBar)main.FindName("BatchProgress")).Value == 100, "Compression retains its own completed percentage");
        ((MenuItem)main.FindName("MergePdfMenuItem")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(ReferenceEquals(host.Content, merge) && merge.Inputs[0].Path == ToolB, "Merge retains its view instance and document order when returning");
        Check(((TextBox)merge.FindName("MergeNameText")).Text == "estado-unir.pdf" && merge.Outputs.Single().Path == mergeOutput, "Merge retains the filename and saved result when returning");
        ((MenuItem)main.FindName("SplitPdfMenuItem")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(ReferenceEquals(host.Content, split) && ((TextBox)split.FindName("RangesText")).Text == "1, 2" && split.Outputs.Select(output => output.Path).SequenceEqual(splitOutputs), "Split retains ranges and outputs when returning");
        ((MenuItem)main.FindName("ClearButton")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(split.Inputs.Count == 0 && split.Outputs.Count == 0 && merge.Inputs.Count == 2 && main.Jobs.Count == 2, "Shared File menu clears only the active Split workspace");
        CheckToolUiReset(split, "Shared File menu Clear");
        ((MenuItem)main.FindName("MergePdfMenuItem")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        grid.SelectedItem = merge.Inputs[0];
        ((MenuItem)main.FindName("RemoveMenuItem")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(merge.Inputs.Count == 1 && main.Jobs.Count == 2 && File.Exists(mergeOutput), "Shared File menu removes only the active Merge selection");
        CheckToolUiReset(merge, "Shared File menu Remove");
        Check(new WindowInteropHelper(main).Handle == handle && Application.Current.Windows.Count == windows, "All navigation keeps a single main window");
        main.Close();

        var large = Path.Combine(ToolsDirectory, "cierre-grande.pdf");
        WriteToolsFixture(large, "Large", 1000, 600);
        foreach (var mode in new[] { PdfToolMode.Merge, PdfToolMode.Split })
        {
            var outputDirectory = Path.Combine(ToolsDirectory, "cerrar-" + mode);
            Directory.CreateDirectory(outputDirectory);
            var closing = new MainWindow(Path.Combine(outputDirectory, "settings.json")) { ShowActivated = false, ShowInTaskbar = false };
            Invoke(closing, "ApplySettings", new AppSettings { OutputDirectory = outputDirectory });
            closing.Show();
            ((MenuItem)closing.FindName(mode == PdfToolMode.Merge ? "MergePdfMenuItem" : "SplitPdfMenuItem")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var view = (PdfToolsView)((ContentControl)closing.FindName("ToolHost")).Content;
            await view.LoadFilesAsync(mode == PdfToolMode.Merge ? [large, ToolB] : [large]);
            if (mode == PdfToolMode.Split) ((RadioButton)view.FindName("EveryPageMode")).IsChecked = true;
            ((Button)view.FindName("RunButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(view.IsBusy && !((MenuItem)closing.FindName("ToolsMenu")).IsEnabled, "Navigation is disabled while " + mode + " is running");
            ((MenuItem)closing.FindName("CompressionPdfMenuItem")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(ReferenceEquals(((ContentControl)closing.FindName("ToolHost")).Content, view), "Busy tool cannot be replaced before cancelling or finishing");
            closing.Close();
            await WaitFor(() => !view.IsBusy);
            Check(!closing.IsVisible && !Directory.GetFiles(outputDirectory, "*.tmp").Any(), "Closing main window cancels embedded " + mode + " and cleans temporary output");
            Check(view.Outputs.All(output => File.Exists(output.Path)), "Closing keeps completed " + mode + " outputs available");
        }
    }

    private static void CheckToolProgress(ToolProgressRecorder recorder, string label)
    {
        var values = recorder.Values.Where(value => value.Percent.HasValue).Select(value => value.Percent!.Value).ToArray();
        Check(values.Length > 0 && values[^1] == 100 && values.SequenceEqual(values.Order()), label + " is monotonic through final save");
    }

    private static double[] Widths(string path)
    {
        using var document = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        return document.Pages.Cast<PdfPage>().Select(page => page.Width.Point).ToArray();
    }

    private static byte[] ImageBytes(string path)
    {
        using var document = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        var resources = document.Pages[0].Elements.GetDictionary("/Resources")!;
        var objects = resources.Elements.GetDictionary("/XObject")!;
        foreach (var value in objects.Elements.Values)
        {
            var dictionary = value is PdfReference reference ? reference.Value as PdfDictionary : value as PdfDictionary;
            if (dictionary?.Elements.GetName("/Subtype") == "/Image") return dictionary.Stream.Value.ToArray();
        }
        throw new Exception("No image stream found in fixture.");
    }

    private sealed class ToolProgressRecorder(Action<PdfToolProgress>? callback = null) : IProgress<PdfToolProgress>
    {
        public List<PdfToolProgress> Values { get; } = [];
        public void Report(PdfToolProgress value) { Values.Add(value); callback?.Invoke(value); }
    }

    private static void WriteToolsFixture(string path, string prefix, int pages, int widthBase, bool rotateLast = false)
    {
        using var file = File.Create(path);
        void Write(string value) => file.Write(Encoding.ASCII.GetBytes(value));
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{string.Join(' ', Enumerable.Range(0, pages).Select(index => $"{4 + index * 2} 0 R"))}] /Count {pages} >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
        };
        for (var index = 0; index < pages; index++)
        {
            var rotation = rotateLast && index == pages - 1 ? " /Rotate 90" : "";
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {widthBase + index + 1} 792]{rotation} /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + index * 2} 0 R >>");
            var content = $"BT /F1 20 Tf 40 740 Td (Doc {prefix} Page {index + 1}) Tj ET\n";
            objects.Add($"<< /Length {content.Length} >>\nstream\n{content}endstream");
        }
        Write("%PDF-1.4\n");
        var offsets = new List<long> { 0 };
        for (var index = 0; index < objects.Count; index++)
        {
            offsets.Add(file.Position);
            Write($"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }
        var xref = file.Position;
        Write($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) Write($"{offset:0000000000} 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }
}

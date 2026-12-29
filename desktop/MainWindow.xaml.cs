using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;

namespace ComprimePDF;

public partial class MainWindow : Window
{
    private string? _inputPath;
    private string? _outputPath;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            FitToVisibleWorkArea();
            await RefreshEngineStatus();
        };
        Activated += async (_, _) => await RefreshEngineStatus();
    }

    private void FitToVisibleWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        const double safetyMargin = 20;
        const double absoluteMinimumWidth = 320;
        const double absoluteMinimumHeight = 320;
        var availableWidth = Math.Max(absoluteMinimumWidth, workArea.Width - safetyMargin);
        var availableHeight = Math.Max(absoluteMinimumHeight, workArea.Height - safetyMargin);

        // Reduce los mínimos si el monitor es pequeño: de este modo Windows no
        // puede ubicar los controles de la barra de título fuera de la pantalla.
        MinWidth = Math.Min(MinWidth, availableWidth);
        MinHeight = Math.Min(MinHeight, availableHeight);
        MaxWidth = workArea.Width;
        MaxHeight = workArea.Height;
        Width = Math.Min(Width, availableWidth);
        Height = Math.Min(Height, availableHeight);
        Left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2);
        Top = workArea.Top + Math.Max(0, (workArea.Height - Height) / 2);
    }

    private async Task RefreshEngineStatus()
    {
        var installed = await Task.Run(FindGhostscript);
        var bundledInstaller = HasBundledInstaller();
        EngineText.Text = installed is null ? "○ Ghostscript requerido" : "● Motor de compresión listo";
        EngineText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(installed is null ? "#A05A25" : "#17634F"));
        InstallEngineButton.Visibility = installed is null && bundledInstaller ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InstallEngineButton_Click(object sender, RoutedEventArgs e)
    {
        string installer;
        try { installer = EnsureBundledInstaller(); }
        catch (Exception ex)
        {
            StatusText.Text = $"No se pudo preparar el instalador incluido: {ex.Message}";
            return;
        }
        StatusText.Text = "Se abrirá el instalador de Ghostscript. Lee y acepta su licencia; al terminar, vuelve a ComprimePDF.";
        Process.Start(new ProcessStartInfo(installer) { UseShellExecute = true });
    }

    private void PickButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Archivos PDF|*.pdf", Title = "Selecciona un PDF", Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        _inputPath = dialog.FileName;
        var info = new FileInfo(_inputPath);
        FileName.Text = info.Name;
        FileSize.Text = FormatSize(info.Length);
        FileCard.Visibility = Visibility.Visible;
        ResultCard.Visibility = Visibility.Collapsed;
        CompressButton.IsEnabled = true;
        StatusText.Text = "Archivo listo para comprimir.";
    }

    private async void CompressButton_Click(object sender, RoutedEventArgs e)
    {
        if (_inputPath is null) return;
        CompressButton.IsEnabled = false;
        ResultCard.Visibility = Visibility.Collapsed;
        StatusText.Text = "Comprimiendo PDF localmente…";
        WorkingText.Text = "Optimizando el documento; puede tardar unos momentos.";
        WorkingOverlay.Visibility = Visibility.Visible;
        try
        {
            var profile = Conservative.IsChecked == true ? "/printer" : Balanced.IsChecked == true ? "/ebook" : "/screen";
            var result = await Task.Run(() => Compress(_inputPath, profile));
            _outputPath = result.OutputPath;
            var saved = Math.Max(0, (int)Math.Round((1 - (double)result.After / result.Before) * 100));
            ResultInfo.Text = $"{FormatSize(result.Before)} → {FormatSize(result.After)} ({saved}% menos)";
            ResultCard.Visibility = Visibility.Visible;
            StatusText.Text = "Listo. El PDF comprimido se guardó junto al original.";
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
        finally
        {
            WorkingOverlay.Visibility = Visibility.Collapsed;
            CompressButton.IsEnabled = true;
        }
    }

    private void RevealButton_Click(object sender, RoutedEventArgs e)
    {
        if (_outputPath is not null) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_outputPath}\"") { UseShellExecute = true });
    }

    private static (string OutputPath, long Before, long After) Compress(string inputPath, string profile)
    {
        var gs = FindGhostscript() ?? throw new InvalidOperationException("Ghostscript no está instalado. Instálalo y vuelve a abrir ComprimePDF.");
        var output = GetOutputPath(inputPath);
        var before = new FileInfo(inputPath).Length;
        var start = new ProcessStartInfo(gs) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-dSAFER", "-dBATCH", "-dNOPAUSE", "-dQUIET", "-sDEVICE=pdfwrite", "-dCompatibilityLevel=1.4", $"-dPDFSETTINGS={profile}", "-dDetectDuplicateImages=true", "-dCompressFonts=true", $"-sOutputFile={output}", inputPath }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar Ghostscript.");
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0 || !File.Exists(output)) throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "No se pudo comprimir este PDF." : error.Trim());
        return (output, before, new FileInfo(output).Length);
    }

    private static string? FindGhostscript()
    {
        foreach (var name in new[] { "gswin64c.exe", "gswin32c.exe" })
        {
            var fromPath = FindOnPath(name);
            if (fromPath is not null) return fromPath;
        }
        foreach (var root in new[] { @"C:\Program Files\gs", @"C:\Program Files (x86)\gs" })
            if (Directory.Exists(root)) foreach (var dir in Directory.EnumerateDirectories(root).OrderDescending()) foreach (var name in new[] { "gswin64c.exe", "gswin32c.exe" }) { var candidate = Path.Combine(dir, "bin", name); if (File.Exists(candidate)) return candidate; }
        return null;
    }

    private static bool HasBundledInstaller() => Assembly.GetExecutingAssembly().GetManifestResourceInfo("ComprimePDF.GhostscriptInstaller") is not null;

    private static string EnsureBundledInstaller()
    {
        const string resourceName = "ComprimePDF.GhostscriptInstaller";
        var targetFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ComprimePDF", "engine-installer");
        var target = Path.Combine(targetFolder, "ghostscript-installer.exe");
        if (File.Exists(target)) return target;
        Directory.CreateDirectory(targetFolder);
        using var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName) ?? throw new FileNotFoundException("Recurso Ghostscript no incluido.");
        using var destination = File.Create(target);
        source.CopyTo(destination);
        return target;
    }

    private static string? FindOnPath(string name)
    {
        try { using var process = Process.Start(new ProcessStartInfo("where.exe", name) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true }); var output = process?.StandardOutput.ReadToEnd(); process?.WaitForExit(); return output?.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(); } catch { return null; }
    }

    private static string GetOutputPath(string input) { var directory = Path.GetDirectoryName(input)!; var name = Path.GetFileNameWithoutExtension(input) + "-comprimido"; var result = Path.Combine(directory, name + ".pdf"); for (var i = 2; File.Exists(result); i++) result = Path.Combine(directory, $"{name}-{i}.pdf"); return result; }
    private static string FormatSize(long bytes) => bytes < 1024 * 1024 ? $"{bytes / 1024d:F1} KB" : $"{bytes / 1024d / 1024d:F2} MB";
}

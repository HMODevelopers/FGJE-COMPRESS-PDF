using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ComprimePDF;

public partial class MainWindow : Window
{
    public ObservableCollection<PdfJob> Jobs { get; } = [];
    private CancellationTokenSource? _cancellation;
    private string? _destination;
    private string? _enginePath;
    private bool _refreshingEngine;
    private bool _closeWhenFinished;
    private bool IsBusy => _cancellation is not null;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        Loaded += async (_, _) => { FitToVisibleWorkArea(); await RefreshEngineStatus(); };
        Activated += async (_, _) => await RefreshEngineStatus();
    }

    private void FitToVisibleWorkArea()
    {
        var area = SystemParameters.WorkArea;
        var width = Math.Max(320, area.Width - 20);
        var height = Math.Max(320, area.Height - 20);
        MinWidth = Math.Min(MinWidth, width);
        MinHeight = Math.Min(MinHeight, height);
        MaxWidth = area.Width;
        MaxHeight = area.Height;
        Width = Math.Min(Width, width);
        Height = Math.Min(Height, height);
        Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
        Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
    }

    private async Task RefreshEngineStatus()
    {
        if (_refreshingEngine || IsBusy) return;
        _refreshingEngine = true;
        try
        {
            _enginePath = await Task.Run(CompressionService.FindGhostscript);
            EngineText.Text = _enginePath is null ? "○ Ghostscript requerido" : "● Motor de compresión listo";
            EngineText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_enginePath is null ? "#A05A25" : "#17634F"));
            InstallEngineButton.Visibility = _enginePath is null && HasBundledInstaller() ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex) { StatusText.Text = $"No se pudo comprobar Ghostscript: {ex.Message}"; }
        finally { _refreshingEngine = false; UpdateActions(); }
    }

    private void InstallEngineButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(EnsureBundledInstaller()) { UseShellExecute = true });
            StatusText.Text = "Completa el instalador de Ghostscript y vuelve a esta ventana para activar la compresión.";
        }
        catch (Exception ex) { StatusText.Text = $"No se pudo abrir el instalador: {ex.Message}"; }
    }

    private void PickButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Archivos PDF|*.pdf", Title = "Selecciona uno o varios PDFs", Multiselect = true };
        if (dialog.ShowDialog(this) == true) AddFiles(dialog.FileNames);
    }

    private void AddFiles(IEnumerable<string> paths)
    {
        if (IsBusy) return;
        var added = 0;
        var ignored = 0;
        foreach (var path in paths)
        {
            try
            {
                var fullPath = Path.GetFullPath(path);
                if (!File.Exists(fullPath) || !string.Equals(Path.GetExtension(fullPath), ".pdf", StringComparison.OrdinalIgnoreCase)
                    || Jobs.Any(job => string.Equals(job.InputPath, fullPath, StringComparison.OrdinalIgnoreCase)))
                { ignored++; continue; }
                Jobs.Add(new PdfJob(fullPath, new FileInfo(fullPath).Length));
                added++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { ignored++; }
        }
        StatusText.Text = $"{added} PDF(s) agregados." + (ignored > 0 ? $" {ignored} omitido(s): duplicados, inaccesibles o con otro formato." : "");
        UpdateActions();
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !IsBusy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!IsBusy && e.Data.GetData(DataFormats.FileDrop) is string[] paths) AddFiles(paths);
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy) return;
        foreach (var job in FilesGrid.SelectedItems.Cast<PdfJob>().ToArray()) Jobs.Remove(job);
        UpdateActions();
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy) return;
        Jobs.Clear();
        BatchProgress.Visibility = Visibility.Collapsed;
        StatusText.Text = "Lista vacía. Los archivos guardados se conservan.";
        UpdateActions();
    }

    private void FilesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ShowSelectedDetail();
        UpdateActions();
    }

    private void ShowSelectedDetail()
    {
        if (DetailText is null) return;
        DetailText.Text = FilesGrid.SelectedItem is PdfJob job
            ? $"{job.InputPath}\n{job.Status}" + (string.IsNullOrEmpty(job.Detail) ? "" : $": {job.Detail}")
                + (job.Result is null ? "" : $"\nGuardado en: {job.Result.OutputPath}")
            : "Los originales se conservan. Cada resultado tendrá el sufijo -comprimido.";
    }

    private void Destination_Changed(object sender, RoutedEventArgs e)
    {
        if (DestinationText is null) return;
        DestinationText.Text = CustomDestination.IsChecked == true
            ? _destination ?? "Elige una carpeta antes de comprimir."
            : "Se guardarán junto a los originales.";
        UpdateActions();
    }

    private void ChooseDestination_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Elige dónde guardar los PDFs comprimidos", Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        _destination = dialog.FolderName;
        CustomDestination.IsChecked = true;
        Destination_Changed(sender, e);
    }

    private async void CompressButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || _enginePath is null) return;
        var pending = Jobs.Where(job => job.NeedsProcessing).ToArray();
        if (pending.Length == 0) return;
        var destination = CustomDestination.IsChecked == true ? _destination : null;
        if (CustomDestination.IsChecked == true && (destination is null || !Directory.Exists(destination)))
        { StatusText.Text = "Elige una carpeta de destino válida."; return; }

        var profile = Conservative.IsChecked == true ? "/printer" : Balanced.IsChecked == true ? "/ebook" : "/screen";
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        var service = new CompressionService(_enginePath);
        var completed = 0;
        var warnings = 0;
        var errors = 0;
        foreach (var job in pending) job.SetStatus("Pendiente");
        BatchProgress.Maximum = pending.Length;
        BatchProgress.Value = 0;
        BatchProgress.Visibility = Visibility.Visible;
        CancelButton.Visibility = Visibility.Visible;
        CancelButton.IsEnabled = true;
        UpdateActions();
        try
        {
            for (var index = 0; index < pending.Length; index++)
            {
                if (cancellation.IsCancellationRequested) break;
                var job = pending[index];
                job.SetStatus("Comprimiendo");
                StatusText.Text = $"Archivo {index + 1} de {pending.Length}: {job.Name}. Puedes cancelar el lote.";
                ShowSelectedDetail();
                try
                {
                    var result = await service.CompressAsync(job.InputPath, destination, profile, cancellation.Token);
                    job.Complete(result);
                    completed++;
                    if (!result.HasReduction) warnings++;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                { job.SetStatus("Cancelado", "Se eliminó la salida incompleta. El original se conserva."); break; }
                catch (Exception ex) { job.SetStatus("Error", ex.Message); errors++; }
                BatchProgress.Value = index + 1;
                ShowSelectedDetail();
            }
        }
        finally
        {
            if (cancellation.IsCancellationRequested)
                foreach (var job in pending.Where(job => job.Status is "Pendiente" or "Comprimiendo"))
                    job.SetStatus("Cancelado", "Puedes volver a procesar este archivo.");
            StatusText.Text = $"{(cancellation.IsCancellationRequested ? "Lote cancelado" : "Lote terminado")}. {completed} guardado(s), {warnings} sin reducción, {errors} error(es)."
                + (warnings > 0 ? " Revisa los archivos sin reducción: puede convenir conservar solo el original." : "")
                + (cancellation.IsCancellationRequested ? " Los archivos ya terminados se conservan; puedes reanudar los pendientes." : "");
            _cancellation = null;
            CancelButton.Visibility = Visibility.Collapsed;
            UpdateActions();
            ShowSelectedDetail();
            if (_closeWhenFinished) Close();
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _cancellation?.Cancel();
        CancelButton.IsEnabled = false;
        StatusText.Text = "Cancelando… Se conservarán los documentos ya terminados.";
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!IsBusy) return;
        // Wait for the child process to stop and its partial output to be removed.
        e.Cancel = true;
        _closeWhenFinished = true;
        CancelButton_Click(this, new RoutedEventArgs());
    }

    private void UpdateActions()
    {
        if (CompressButton is null || FilesGrid is null) return;
        SelectionPanel.IsEnabled = !IsBusy;
        SettingsPanel.IsEnabled = !IsBusy;
        InstallEngineButton.IsEnabled = !IsBusy;
        RemoveButton.IsEnabled = !IsBusy && FilesGrid.SelectedItems.Count > 0;
        ClearButton.IsEnabled = !IsBusy && Jobs.Count > 0;
        var pending = Jobs.Count(job => job.NeedsProcessing);
        QueueText.Text = $"{Jobs.Count} PDF(s) · {pending} pendiente(s)";
        CompressButton.IsEnabled = !IsBusy && _enginePath is not null && pending > 0
            && (CustomDestination.IsChecked != true || _destination is not null);
        CompressButton.Content = $"Comprimir pendientes ({pending})";
    }

    private void RevealButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PdfJob { Result: { } result } }) return;
        try
        {
            if (!File.Exists(result.OutputPath)) { StatusText.Text = "El archivo se movió o eliminó después de comprimirlo."; return; }
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{result.OutputPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { StatusText.Text = $"No se pudo mostrar el archivo: {ex.Message}"; }
    }

    private static bool HasBundledInstaller() => Assembly.GetExecutingAssembly().GetManifestResourceInfo("ComprimePDF.GhostscriptInstaller") is not null;

    private static string EnsureBundledInstaller()
    {
        const string resourceName = "ComprimePDF.GhostscriptInstaller";
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ComprimePDF", "engine-installer");
        var target = Path.Combine(folder, "ghostscript-installer.exe");
        if (File.Exists(target)) return target;
        Directory.CreateDirectory(folder);
        using var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName) ?? throw new FileNotFoundException("Recurso Ghostscript no incluido.");
        using var file = File.Create(target);
        source.CopyTo(file);
        return target;
    }
}

using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;

namespace ComprimePDF;

public partial class MainWindow : Window
{
    public ObservableCollection<PdfJob> Jobs { get; } = [];
    private CancellationTokenSource? _cancellation;
    private AppSettings _settings;
    private readonly string _settingsPath;
    private bool? _multipleFiles;
    private string? _enginePath;
    private bool _refreshingEngine;
    private bool _closeWhenFinished;
    private PdfToolsView? _mergeView;
    private PdfToolsView? _splitView;
    private PdfToolsView? _activePageTool;
    private bool IsBusy => _cancellation is not null || _mergeView?.IsBusy == true || _splitView?.IsBusy == true;

    public MainWindow() : this(AppSettingsStore.DefaultPath) { }

    public MainWindow(string settingsPath)
    {
        _settingsPath = settingsPath;
        _settings = AppSettingsStore.Load(settingsPath);
        InitializeComponent();
        DataContext = this;
        UpdateSettingsSummary();
        UpdateActions();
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
            UpdateEngineDisplay();
        }
        catch (Exception ex) { StatusText.Text = $"No se pudo comprobar Ghostscript: {ex.Message}"; }
        finally { _refreshingEngine = false; UpdateActions(); }
    }

    private void UpdateEngineDisplay()
    {
        var pageTool = _activePageTool is not null;
        EngineText.Text = pageTool ? IsBusy ? "Procesando documentos localmente…" : "● Procesamiento local listo"
            : _enginePath is null ? "○ Ghostscript requerido" : "● Motor de compresión listo";
        EngineText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(!pageTool && _enginePath is null ? "#9A6B34" : "#B74E21"));
        InstallEngineButton.Visibility = !pageTool && _enginePath is null && HasBundledInstaller() ? Visibility.Visible : Visibility.Collapsed;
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
        if (IsBusy) return;
        if (_activePageTool is { } pageTool) { pageTool.OpenFilePicker(); return; }
        if (AskSelectionMode() is { } multiple) ChooseFiles(multiple);
    }

    private bool? AskSelectionMode()
    {
        var choice = new SelectionModeWindow { Owner = this };
        return choice.ShowDialog() == true ? choice.MultipleFiles : null;
    }

    private void SingleFile_Click(object sender, RoutedEventArgs e) => ChooseFiles(false);
    private void MultipleFiles_Click(object sender, RoutedEventArgs e) => ChooseFiles(true);
    private void ChooseFiles(bool multiple)
    {
        if (IsBusy) return;
        var dialog = new OpenFileDialog
        {
            Filter = "Archivos PDF|*.pdf", Multiselect = multiple,
            Title = multiple ? "Selecciona varios PDFs" : "Selecciona un PDF"
        };
        if (dialog.ShowDialog(this) == true) ApplyFileSelection(dialog.FileNames, multiple);
    }

    private void ApplyFileSelection(IEnumerable<string> paths, bool multiple)
    {
        if (IsBusy) return;
        var files = paths.ToArray();
        var valid = files.Where(path => File.Exists(path) && string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (!multiple && valid.Length != 1)
        { StatusText.Text = "En modo Un archivo debes seleccionar un solo PDF. Elige Varios archivos para trabajar con un lote."; return; }
        if (valid.Length == 0) { StatusText.Text = "No se encontraron archivos PDF accesibles."; return; }
        if (!multiple) Jobs.Clear();
        _multipleFiles = multiple;
        AddFiles(files);
        if (Jobs.Count > 0) FilesGrid.SelectedItem = Jobs[0];
    }

    private void OpenCommand_Executed(object sender, ExecutedRoutedEventArgs e) => PickButton_Click(sender, e);
    private void OpenCommand_CanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = !IsBusy;
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();
    private void CompressionTool_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy) return;
        SelectWorkspace(null);
    }
    private void MergePdf_Click(object sender, RoutedEventArgs e) => OpenPageTool(PdfToolMode.Merge);
    private void SplitPdf_Click(object sender, RoutedEventArgs e) => OpenPageTool(PdfToolMode.Split);
    private void OpenPageTool(PdfToolMode mode)
    {
        if (IsBusy) return;
        var previous = _activePageTool;
        var existingView = mode == PdfToolMode.Merge ? _mergeView : _splitView;
        var view = existingView ?? new PdfToolsView(mode, _settings.OutputDirectory);
        if (existingView is null)
        {
            if (mode == PdfToolMode.Merge) _mergeView = view; else _splitView = view;
            view.StateChanged += PageTool_StateChanged;
        }
        var paths = mode == PdfToolMode.Merge
            ? previous is not null ? previous.Inputs.Select(input => input.Path).ToArray() : Jobs.Select(job => job.InputPath).ToArray()
            : previous?.SelectedInputPath is { } selectedPath ? [selectedPath]
            : previous?.Inputs.Count == 1 ? [previous.Inputs[0].Path]
            : FilesGrid.SelectedItem is PdfJob selected ? [selected.InputPath]
            : Jobs.Count == 1 ? [Jobs[0].InputPath] : Array.Empty<string>();
        SelectWorkspace(view);
        if (existingView is null)
        {
            var existing = paths.Where(File.Exists).ToArray();
            if (existing.Length > 0) _ = view.LoadFilesAsync(existing);
        }
    }

    private void SelectWorkspace(PdfToolsView? view)
    {
        _activePageTool = view;
        ToolHost.Content = view;
        ToolHost.Visibility = view is null ? Visibility.Collapsed : Visibility.Visible;
        var compressionVisibility = view is null ? Visibility.Visible : Visibility.Collapsed;
        DocumentToolbar.Visibility = DocumentsPanel.Visibility = FooterPanel.Visibility = compressionVisibility;
        Title = view is null ? "FGJE COMPRESS PDF" : $"FGJE COMPRESS PDF — {(view.Mode == PdfToolMode.Merge ? "Unir PDF" : "Dividir PDF")}";
        CompressionPdfMenuItem.IsChecked = view is null;
        MergePdfMenuItem.IsChecked = view?.Mode == PdfToolMode.Merge;
        SplitPdfMenuItem.IsChecked = view?.Mode == PdfToolMode.Split;
        UpdateSettingsSummary();
        UpdateEngineDisplay();
        UpdateActions();
    }

    private void PageTool_StateChanged(object? sender, EventArgs e)
    {
        UpdateActions();
        UpdateEngineDisplay();
        if (_closeWhenFinished && !IsBusy) Close();
    }
    private void About_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "FGJE COMPRESS PDF\nCompresión, unión y división local de documentos PDF.\n\nArchivo: abrir uno o varios documentos.\nHerramientas: comprimir, unir y dividir PDF.\nConfiguración: calidad y carpeta de resultados.\n\nLos originales se conservan.",
        "Acerca de", MessageBoxButton.OK, MessageBoxImage.Information);

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy) return;
        var dialog = new SettingsWindow(_settings) { Owner = this };
        if (dialog.ShowDialog() == true) ApplySettings(dialog.Settings);
    }

    private bool ApplySettings(AppSettings settings)
    {
        if (IsBusy) return false;
        try
        {
            AppSettingsStore.Save(_settingsPath, settings);
            _settings = settings;
            UpdateSettingsSummary();
            StatusText.Text = "Configuración guardada. Se aplicará a los documentos pendientes.";
            UpdateActions();
            return true;
        }
        catch (Exception ex) { StatusText.Text = $"No se pudo guardar la configuración: {ex.Message}"; return false; }
    }

    private void UpdateSettingsSummary()
    {
        SettingsSummary.Text = _activePageTool is null ? $"{_settings.ProfileName} · {_settings.DestinationLabel}"
            : _activePageTool.Mode == PdfToolMode.Merge ? "Unir PDF · procesamiento local" : "Dividir PDF · procesamiento local";
        SettingsSummary.ToolTip = SettingsSummary.Text;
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
        if (added > 0) ResetBatchProgress();
        UpdateActions();
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !IsBusy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (IsBusy || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        if (_activePageTool is { } pageTool) { await pageTool.LoadFilesAsync(paths); return; }
        var multiple = _multipleFiles;
        if (multiple is null || (multiple == false && paths.Length > 1)) multiple = AskSelectionMode();
        if (multiple is { } mode) ApplyFileSelection(paths, mode);
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy) return;
        if (_activePageTool is { } pageTool) { pageTool.RemoveSelection(); return; }
        var selected = FilesGrid.SelectedItems.Cast<PdfJob>().ToArray();
        if (selected.Length == 0) return;
        foreach (var job in selected) Jobs.Remove(job);
        if (Jobs.Count == 0) _multipleFiles = null;
        ResetBatchProgress();
        StatusText.Text = Jobs.Count == 0 ? "Lista vacía. Elige un archivo o varios para empezar." : $"{selected.Length} documento(s) retirados de la lista.";
        UpdateActions();
        ShowSelectedDetail();
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy) return;
        if (_activePageTool is { } pageTool) { pageTool.ClearList(); return; }
        Jobs.Clear();
        _multipleFiles = null;
        ResetBatchProgress();
        StatusText.Text = "Lista vacía. Los archivos guardados se conservan.";
        UpdateActions();
        ShowSelectedDetail();
    }

    private void ResetBatchProgress()
    {
        BatchProgress.Value = 0;
        BatchPercentText.Text = "0%";
        BatchProgressPanel.Visibility = Visibility.Collapsed;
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

    private async void CompressButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || _enginePath is null) return;
        var pending = Jobs.Where(job => job.NeedsProcessing).ToArray();
        if (pending.Length == 0) return;
        var destination = _settings.OutputDirectory;
        if (destination is not null && !Directory.Exists(destination))
        { StatusText.Text = "La carpeta de resultados ya no existe. Elige otra en Configuración."; return; }

        var profile = _settings.Profile;
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        var service = new CompressionService(_enginePath);
        var completed = 0;
        var warnings = 0;
        var minimal = 0;
        var errors = 0;
        foreach (var job in pending) job.SetStatus("Pendiente");
        BatchProgress.Value = 0;
        BatchPercentText.Text = "0%";
        BatchProgressPanel.Visibility = Visibility.Visible;
        CancelButton.Visibility = Visibility.Visible;
        CancelButton.IsEnabled = true;
        UpdateActions();
        try
        {
            for (var index = 0; index < pending.Length; index++)
            {
                if (cancellation.IsCancellationRequested) break;
                var job = pending[index];
                var position = index;
                job.SetStatus("Comprimiendo");
                FilesGrid.ScrollIntoView(job);
                StatusText.Text = $"Archivo {index + 1} de {pending.Length}: {job.Name}. Puedes cancelar el lote.";
                ShowSelectedDetail();
                try
                {
                    var progress = new Progress<CompressionProgress>(value =>
                    {
                        job.ReportProgress(value);
                        if (_cancellation == cancellation && job.Status == "Comprimiendo" && value.Percent is { } percent)
                            UpdateBatchProgress(position + percent / 100d, pending.Length);
                    });
                    var result = await service.CompressAsync(job.InputPath, destination, profile, cancellation.Token, progress);
                    job.Complete(result);
                    completed++;
                    if (!result.HasReduction) warnings++;
                    else if (result.HasMinimalReduction) minimal++;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                { job.SetStatus("Cancelado", "Se eliminó la salida incompleta. El original se conserva."); break; }
                catch (Exception ex) { job.SetStatus("Error", ex.Message); errors++; }
                UpdateBatchProgress(index + 1, pending.Length);
                UpdateActions();
                ShowSelectedDetail();
            }
        }
        finally
        {
            if (cancellation.IsCancellationRequested)
                foreach (var job in pending.Where(job => job.Status is "Pendiente" or "Comprimiendo"))
                    job.SetStatus("Cancelado", "Puedes volver a procesar este archivo.");
            StatusText.Text = $"{(cancellation.IsCancellationRequested ? "Trabajo cancelado" : "Trabajo terminado")}. {completed} guardado(s), {minimal} con reducción mínima, {warnings} sin reducción, {errors} error(es)."
                + (minimal > 0 ? " Prueba Fuerte si aceptas menor calidad de imagen." : "")
                + (warnings > 0 ? " Revisa los archivos sin reducción: puede convenir conservar solo el original." : "")
                + (cancellation.IsCancellationRequested ? " Los archivos ya terminados se conservan; puedes reanudar los pendientes." : "");
            _cancellation = null;
            CancelButton.Visibility = Visibility.Collapsed;
            UpdateActions();
            ShowSelectedDetail();
            if (_closeWhenFinished && !IsBusy) Close();
        }
    }

    private void UpdateBatchProgress(double completed, int total)
    {
        var value = Math.Clamp(completed * 100d / total, 0, 100);
        BatchProgress.Value = value;
        BatchPercentText.Text = $"{(int)value}%";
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
        if (_cancellation is not null) CancelButton_Click(this, new RoutedEventArgs());
        if (_mergeView?.IsBusy == true) _mergeView.CancelWork();
        if (_splitView?.IsBusy == true) _splitView.CancelWork();
    }

    private void UpdateActions()
    {
        if (CompressButton is null || FilesGrid is null) return;
        SelectionPanel.IsEnabled = !IsBusy;
        EmptyState.IsEnabled = !IsBusy;
        ConfigMenu.IsEnabled = !IsBusy;
        ToolsMenu.IsEnabled = !IsBusy;
        AddFilesMenuItem.IsEnabled = !IsBusy;
        InstallEngineButton.IsEnabled = !IsBusy;
        RemoveButton.IsEnabled = !IsBusy && FilesGrid.SelectedItems.Count > 0;
        RemoveMenuItem.IsEnabled = !IsBusy && (_activePageTool?.CanRemoveSelection ?? FilesGrid.SelectedItems.Count > 0);
        ClearButton.IsEnabled = !IsBusy && (_activePageTool?.Inputs.Count ?? Jobs.Count) > 0;
        AddFilesMenuItem.Header = _activePageTool?.Mode == PdfToolMode.Merge ? "_Agregar PDFs…" : "_Abrir PDF…";
        var pending = Jobs.Count(job => job.NeedsProcessing);
        QueueText.Text = $"{Jobs.Count} documento(s) · {pending} pendiente(s)";
        ModeText.Text = _multipleFiles switch { true => "Varios archivos", false => "Un archivo", null => "Documentos" };
        EmptyState.Visibility = Jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FilesGrid.Visibility = Jobs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        DetailsPanel.Visibility = FilesGrid.Visibility;
        UpdateLayoutDensity();
        CompressButton.IsEnabled = !IsBusy && _enginePath is not null && pending > 0;
        CompressButton.Content = IsBusy ? "Comprimiendo…" : pending > 1 ? $"Comprimir ({pending})" : "Comprimir PDF";
        CommandManager.InvalidateRequerySuggested();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateLayoutDensity();
    private void UpdateLayoutDensity()
    {
        if (OriginalColumn is null || DetailsPanel is null || HeaderPanel is null) return;
        var narrow = ActualWidth is > 0 and < 820;
        OriginalColumn.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        ResultColumn.Visibility = OriginalColumn.Visibility;
        FilesGrid.Tag = narrow;
        var shortWindow = ActualHeight is > 0 and < 570;
        DetailsPanel.Visibility = Jobs.Count > 0 && !shortWindow ? Visibility.Visible : Visibility.Collapsed;
        HeaderPanel.Margin = shortWindow ? new Thickness(16, 8, 16, 8) : new Thickness(24, 20, 24, 18);
        var margin = shortWindow ? new Thickness(16, 0, 16, 10) : new Thickness(24, 0, 24, 12);
        DocumentToolbar.Margin = DocumentsPanel.Margin = FooterPanel.Margin = margin;
        SettingsSummary.Visibility = shortWindow ? Visibility.Collapsed : Visibility.Visible;
        FilesGrid.RowHeight = shortWindow ? 64 : 76;
        StatusText.MaxHeight = shortWindow ? 30 : 49;
        FooterPanel.Padding = shortWindow ? new Thickness(12, 10, 12, 10) : new Thickness(16, 13, 16, 13);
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

using Microsoft.Win32;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace ComprimePDF;

public partial class PdfToolsWindow : Window
{
    public ObservableCollection<PdfSourceInfo> Inputs { get; } = [];
    public ObservableCollection<PdfToolOutput> Outputs { get; } = [];
    private readonly PdfPageTools _service = new();
    private PdfToolMode _mode;
    private string? _destination;
    private CancellationTokenSource? _cancellation;
    private bool _initializing = true;
    private bool _closeWhenFinished;
    private int _generation;
    private bool IsBusy => _cancellation is not null;

    public PdfToolsWindow(PdfToolMode mode, string? outputDirectory = null)
    {
        _mode = mode;
        _destination = outputDirectory;
        InitializeComponent();
        DataContext = this;
        _initializing = false;
        MaxHeight = Math.Max(480, SystemParameters.WorkArea.Height - 30);
        MaxWidth = Math.Max(540, SystemParameters.WorkArea.Width - 30);
        UpdateUi();
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy) return;
        var dialog = new OpenFileDialog { Filter = "Archivos PDF|*.pdf", Multiselect = _mode == PdfToolMode.Merge, Title = _mode == PdfToolMode.Merge ? "Agregar PDFs para unir" : "Elegir PDF para dividir" };
        if (dialog.ShowDialog(this) == true) _ = LoadFilesAsync(dialog.FileNames);
    }

    public async Task LoadFilesAsync(IEnumerable<string> paths)
    {
        if (IsBusy) return;
        var files = paths.ToArray();
        if (_mode == PdfToolMode.Split && files.Length != 1)
        { StatusText.Text = "Para dividir, selecciona un solo documento PDF."; return; }
        if (files.Length == 0) return;
        InvalidateResults();
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        BeginWork();
        var errors = new List<string>();
        var added = 0;
        try
        {
            foreach (var path in files)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                StatusText.Text = $"Leyendo {Path.GetFileName(path)}…";
                try
                {
                    if (_mode == PdfToolMode.Merge && Inputs.Any(input => string.Equals(input.Path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))) continue;
                    var input = await _service.InspectAsync(path, cancellation.Token);
                    if (_mode == PdfToolMode.Split) Inputs.Clear();
                    Inputs.Add(input);
                    added++;
                    _destination ??= Path.GetDirectoryName(input.Path);
                    if (_mode == PdfToolMode.Split) RangesText.Text = input.PageCount == 1 ? "1" : $"1-{input.PageCount}";
                }
                catch (Exception ex) when (!cancellation.IsCancellationRequested) { errors.Add($"{Path.GetFileName(path)}: {ex.Message}"); }
            }
            StatusText.Text = $"{added} documento(s) agregado(s)." + (errors.Count > 0 ? $" {errors.Count} no se pudieron leer. {errors[0]}" : "");
        }
        catch (OperationCanceledException) { StatusText.Text = "Carga cancelada."; }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally
        {
            WorkProgress.IsIndeterminate = false;
            WorkProgress.Value = 0;
            PercentText.Text = "0%";
            ProgressPanel.Visibility = Visibility.Collapsed;
            FinishWork();
        }
    }

    private void MergeMode_Click(object sender, RoutedEventArgs e) => ChangeMode(PdfToolMode.Merge);
    private void SplitMode_Click(object sender, RoutedEventArgs e) => ChangeMode(PdfToolMode.Split);
    private void ChangeMode(PdfToolMode mode)
    {
        if (IsBusy) return;
        if (mode == _mode) { UpdateUi(); return; }
        _mode = mode;
        if (mode == PdfToolMode.Split && Inputs.Count > 1)
        {
            var selected = SourcesGrid.SelectedItem as PdfSourceInfo ?? Inputs[0];
            Inputs.Clear();
            Inputs.Add(selected);
        }
        if (mode == PdfToolMode.Split && Inputs.Count == 1) RangesText.Text = $"1-{Inputs[0].PageCount}";
        InvalidateResults();
        StatusText.Text = mode == PdfToolMode.Merge ? "Ordena los documentos antes de unirlos." : "Elige cómo dividir el documento.";
        UpdateUi();
    }

    private void Sources_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_initializing) UpdateUi(); }
    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveSelected(1);
    private void MoveSelected(int direction)
    {
        if (IsBusy || _mode != PdfToolMode.Merge || SourcesGrid.SelectedItem is not PdfSourceInfo selected) return;
        var index = Inputs.IndexOf(selected);
        var target = index + direction;
        if (target < 0 || target >= Inputs.Count) return;
        Inputs.Move(index, target);
        SourcesGrid.SelectedItem = selected;
        SourcesGrid.ScrollIntoView(selected);
        InvalidateResults();
        StatusText.Text = "Orden actualizado. La unión seguirá el orden de la lista.";
        UpdateUi();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || SourcesGrid.SelectedItem is not PdfSourceInfo input) return;
        Inputs.Remove(input);
        InvalidateResults();
        StatusText.Text = "Documento retirado de la lista.";
        UpdateUi();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy) return;
        Inputs.Clear();
        InvalidateResults();
        StatusText.Text = "Lista vacía. Los resultados guardados se conservan.";
        UpdateUi();
    }

    private void Options_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing || IsBusy) return;
        InvalidateResults();
        StatusText.Text = "Opciones actualizadas.";
        UpdateUi();
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Carpeta de resultados", Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        _destination = dialog.FolderName;
        InvalidateResults();
        StatusText.Text = "Carpeta de resultados actualizada.";
        UpdateUi();
    }

    private IReadOnlyList<PdfPageRange> CurrentPlan()
    {
        if (Inputs.Count != 1) throw new ArgumentException("Elige un documento para dividir.");
        var mode = EveryPageMode.IsChecked == true ? PdfSplitMode.EveryPage : GroupsMode.IsChecked == true ? PdfSplitMode.Groups : PdfSplitMode.Ranges;
        var groupSize = 1;
        if (mode == PdfSplitMode.Groups && (!int.TryParse(GroupSizeText.Text, out groupSize) || groupSize < 1))
            throw new ArgumentException("Escribe un número de páginas por grupo mayor que cero.");
        return PdfSplitPlan.Create(Inputs[0].PageCount, mode, RangesText.Text, groupSize);
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy) return;
        IReadOnlyList<PdfPageRange>? plan = null;
        string fileName;
        try
        {
            if (_destination is null || !Directory.Exists(_destination)) throw new ArgumentException("Elige una carpeta de resultados válida.");
            if (_mode == PdfToolMode.Merge && Inputs.Count < 2) throw new ArgumentException("Selecciona al menos dos PDFs para unir.");
            if (_mode == PdfToolMode.Split) plan = CurrentPlan();
            fileName = _mode == PdfToolMode.Merge ? PdfPageTools.NormalizeFileName(MergeNameText.Text) : "";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; return; }
        InvalidateResults();
        var generation = _generation;
        var committed = new ConcurrentQueue<PdfToolOutput>();
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        BeginWork();
        var displayProgress = new Progress<PdfToolProgress>(value =>
        {
            if (_generation != generation) return;
            if (value.Completed is { } output) AddOutput(output);
            if (_cancellation != cancellation) return;
            WorkProgress.IsIndeterminate = value.Percent is null;
            if (value.Percent is { } percent) { WorkProgress.Value = percent; PercentText.Text = $"{percent}%"; }
            else PercentText.Text = "…";
            StatusText.Text = value.Message;
        });
        var progress = new InlineProgress(value =>
        {
            if (value.Completed is { } output) committed.Enqueue(output);
            ((IProgress<PdfToolProgress>)displayProgress).Report(value);
        });
        try
        {
            if (_mode == PdfToolMode.Merge)
            {
                var result = await _service.MergeAsync(Inputs.Select(input => input.Path).ToArray(), _destination!, fileName, cancellation.Token, progress);
                AddOutput(result);
            }
            else
            {
                var results = await _service.SplitAsync(Inputs[0].Path, _destination!, plan!, cancellation.Token, progress);
                foreach (var result in results) AddOutput(result);
            }
            WorkProgress.Value = 100;
            PercentText.Text = "100%";
            StatusText.Text = $"Listo. {Outputs.Count} archivo(s) guardado(s). Pulsa Ver para localizarlos.";
        }
        catch (Exception) when (cancellation.IsCancellationRequested)
        { StatusText.Text = $"Trabajo cancelado. Se conservan {committed.Count} archivo(s) ya guardado(s)."; }
        catch (Exception ex) { StatusText.Text = $"No se pudo completar el trabajo: {ex.Message}"; }
        finally
        {
            foreach (var result in committed) AddOutput(result);
            WorkProgress.IsIndeterminate = false;
            FinishWork();
            if (Outputs.Count > 0 && !_closeWhenFinished)
                _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => ResultsSection.BringIntoView()));
        }
    }

    private void AddOutput(PdfToolOutput output)
    {
        if (!Outputs.Any(existing => string.Equals(existing.Path, output.Path, StringComparison.OrdinalIgnoreCase))) Outputs.Add(output);
        ResultsSection.Visibility = Outputs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InvalidateResults()
    {
        _generation++;
        Outputs.Clear();
        ResultsSection.Visibility = Visibility.Collapsed;
        WorkProgress.Value = 0;
        WorkProgress.IsIndeterminate = false;
        PercentText.Text = "0%";
        ProgressPanel.Visibility = Visibility.Collapsed;
    }

    private void BeginWork()
    {
        ProgressPanel.Visibility = Visibility.Visible;
        WorkProgress.IsIndeterminate = true;
        PercentText.Text = "…";
        CancelButton.Visibility = Visibility.Visible;
        CancelButton.IsEnabled = true;
        UpdateUi();
    }

    private void FinishWork()
    {
        WorkProgress.IsIndeterminate = false;
        PercentText.Text = $"{(int)WorkProgress.Value}%";
        _cancellation = null;
        CancelButton.Visibility = Visibility.Collapsed;
        UpdateUi();
        if (_closeWhenFinished) Close();
    }

    private void UpdateUi()
    {
        if (_initializing) return;
        var merge = _mode == PdfToolMode.Merge;
        Title = ToolTitle.Text = merge ? "Unir PDF" : "Dividir PDF";
        ToolSubtitle.Text = merge ? "Agrega documentos y usa Subir o Bajar para elegir el orden final." : "Separa tu documento por rangos, por página o en grupos.";
        MergeModeMenu.IsChecked = merge;
        SplitModeMenu.IsChecked = !merge;
        MergeOptions.Visibility = merge ? Visibility.Visible : Visibility.Collapsed;
        SplitOptions.Visibility = merge ? Visibility.Collapsed : Visibility.Visible;
        MoveUpButton.Visibility = MoveDownButton.Visibility = merge ? Visibility.Visible : Visibility.Collapsed;
        AddButton.Content = merge ? "+ Agregar PDFs" : "+ Elegir PDF";
        EmptyText.Text = merge ? "Agrega o arrastra los PDFs que quieres unir." : "Elige o arrastra un documento PDF para dividir.";
        EmptyText.Visibility = Inputs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        InputSummary.Text = $"{Inputs.Count} documento(s) · {Inputs.Sum(input => (long)input.PageCount)} página(s)";
        OutputFolderText.Text = _destination ?? "Se usará la carpeta del primer documento.";
        InputActions.IsEnabled = PlanSettings.IsEnabled = AddMenu.IsEnabled = ModeMenu.IsEnabled = !IsBusy;
        SourcesGrid.IsEnabled = !IsBusy;
        SourcesGrid.Height = merge ? 158 : 104;
        var selected = SourcesGrid.SelectedItem as PdfSourceInfo;
        var index = selected is null ? -1 : Inputs.IndexOf(selected);
        MoveUpButton.IsEnabled = !IsBusy && index > 0;
        MoveDownButton.IsEnabled = !IsBusy && index >= 0 && index < Inputs.Count - 1;
        RemoveButton.IsEnabled = !IsBusy && selected is not null;
        ClearButton.IsEnabled = ClearMenu.IsEnabled = !IsBusy && Inputs.Count > 0;
        RangesText.IsEnabled = RangesMode.IsChecked == true;
        GroupSizeText.IsEnabled = GroupsMode.IsChecked == true;
        RunButton.Content = IsBusy ? "Procesando…" : merge ? "Unir PDF" : "Dividir PDF";
        try
        {
            if (merge)
            {
                PdfPageTools.NormalizeFileName(MergeNameText.Text);
                if (Inputs.Count < 2) throw new ArgumentException("Selecciona al menos dos documentos para unir.");
                PlanText.Text = $"Se creará un PDF con {Inputs.Sum(input => (long)input.PageCount)} páginas, siguiendo el orden de la lista.";
            }
            else
            {
                var plan = CurrentPlan();
                PlanText.Text = $"Se crearán {plan.Count} archivo(s) con {plan.Sum(range => (long)range.Count)} página(s) en total.";
            }
            RunButton.IsEnabled = !IsBusy && _destination is not null && Directory.Exists(_destination);
        }
        catch (ArgumentException ex) { PlanText.Text = ex.Message; RunButton.IsEnabled = false; }
    }

    private void Files_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !IsBusy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }
    private async void Files_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!IsBusy && e.Data.GetData(DataFormats.FileDrop) is string[] paths) await LoadFilesAsync(paths);
    }
    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _cancellation?.Cancel();
        CancelButton.IsEnabled = false;
        StatusText.Text = "Cancelando… Se conservarán los resultados ya guardados.";
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!IsBusy) return;
        e.Cancel = true;
        _closeWhenFinished = true;
        Cancel_Click(this, new RoutedEventArgs());
    }
    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PdfToolOutput output }) return;
        try
        {
            if (!File.Exists(output.Path)) { StatusText.Text = "El archivo se movió o eliminó."; return; }
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{output.Path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }
    private sealed class InlineProgress(Action<PdfToolProgress> report) : IProgress<PdfToolProgress>
    {
        public void Report(PdfToolProgress value) => report(value);
    }
}

public sealed class OneBasedIndexConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is int index ? index + 1 : value;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

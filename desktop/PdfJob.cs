using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace ComprimePDF;

public sealed class PdfJob(string inputPath, long size) : INotifyPropertyChanged
{
    public string InputPath { get; } = inputPath;
    public string Name => Path.GetFileName(InputPath);
    public string OriginalSize => CompressionResult.FormatSize(size);
    public CompressionResult? Result { get; private set; }
    public bool CanReveal => Result is not null;
    public bool NeedsProcessing => Result is null;
    private string _status = "Pendiente";
    private string _detail = "";
    public int ProgressPercent { get; private set; }
    public bool IsProgressIndeterminate { get; private set; }
    public string ProgressStage { get; private set; } = "Pendiente";
    public string ProgressText => IsProgressIndeterminate ? "…" : $"{ProgressPercent}%";
    public string Status { get => _status; private set { _status = value; Notify(); } }
    public string Detail { get => _detail; private set { _detail = value; Notify(); } }
    public string OutputSize => Result is null ? "—" : CompressionResult.FormatSize(Result.After);
    public string SizeSummary => Result is null ? OriginalSize : $"{CompressionResult.FormatSize(Result.Before)} → {OutputSize}";

    public void SetStatus(string status, string detail = "")
    {
        Status = status;
        Detail = detail;
        if (status is "Pendiente" or "Comprimiendo") ProgressPercent = 0;
        IsProgressIndeterminate = false;
        ProgressStage = status;
        NotifyProgress();
    }

    public void ReportProgress(CompressionProgress progress)
    {
        if (Status != "Comprimiendo") return;
        IsProgressIndeterminate = progress.Percent is null;
        if (progress.Percent is { } percent) ProgressPercent = Math.Max(ProgressPercent, Math.Clamp(percent, 0, 100));
        ProgressStage = progress.Stage;
        NotifyProgress();
    }

    private void NotifyProgress()
    {
        Notify(nameof(ProgressPercent));
        Notify(nameof(IsProgressIndeterminate));
        Notify(nameof(ProgressStage));
        Notify(nameof(ProgressText));
    }
    public void Complete(CompressionResult result)
    {
        Result = result;
        SetStatus(result.Status, result.Summary);
        ProgressPercent = 100;
        ProgressStage = !result.HasReduction ? "Guardado · sin reducción" : result.HasMinimalReduction ? "Guardado · reducción mínima" : "Guardado";
        NotifyProgress();
        Notify(nameof(CanReveal));
        Notify(nameof(OutputSize));
        Notify(nameof(SizeSummary));
        Notify(nameof(NeedsProcessing));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

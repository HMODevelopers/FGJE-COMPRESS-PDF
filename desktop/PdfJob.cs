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
    public string Status { get => _status; private set { _status = value; Notify(); } }
    public string Detail { get => _detail; private set { _detail = value; Notify(); } }
    public string OutputSize => Result is null ? "—" : CompressionResult.FormatSize(Result.After);

    public void SetStatus(string status, string detail = "") { Status = status; Detail = detail; }
    public void Complete(CompressionResult result)
    {
        Result = result;
        SetStatus(result.HasReduction ? "Comprimido" : "Sin reducción", result.Summary);
        Notify(nameof(CanReveal));
        Notify(nameof(OutputSize));
        Notify(nameof(NeedsProcessing));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

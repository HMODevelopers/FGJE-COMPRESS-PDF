using Microsoft.Win32;
using System.IO;
using System.Windows;

namespace ComprimePDF;

public partial class SettingsWindow : Window
{
    private string? _destination;
    public AppSettings Settings { get; private set; }

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        Settings = settings;
        _destination = settings.OutputDirectory;
        Conservative.IsChecked = settings.Profile == "/printer";
        Balanced.IsChecked = settings.Profile == "/ebook";
        Strong.IsChecked = settings.Profile == "/screen";
        OriginalDestination.IsChecked = _destination is null;
        CustomDestination.IsChecked = _destination is not null;
        UpdateDestination();
        MaxHeight = Math.Max(350, SystemParameters.WorkArea.Height - 30);
    }

    private void Destination_Changed(object sender, RoutedEventArgs e) => UpdateDestination();
    private void UpdateDestination()
    {
        if (DestinationText is null) return;
        DestinationText.Text = CustomDestination.IsChecked == true
            ? _destination ?? "Selecciona la carpeta de resultados."
            : "Cada resultado se guardará junto a su original.";
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Carpeta de resultados", Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        _destination = dialog.FolderName;
        CustomDestination.IsChecked = true;
        UpdateDestination();
        ValidationText.Text = "";
    }

    public bool TryGetSettings(out AppSettings settings)
    {
        settings = Settings;
        if (CustomDestination.IsChecked == true && (_destination is null || !Directory.Exists(_destination)))
        { ValidationText.Text = "Selecciona una carpeta de resultados que exista."; return false; }
        settings = new AppSettings
        {
            Profile = Conservative.IsChecked == true ? "/printer" : Balanced.IsChecked == true ? "/ebook" : "/screen",
            OutputDirectory = CustomDestination.IsChecked == true ? _destination : null
        };
        return true;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetSettings(out var settings)) return;
        Settings = settings;
        DialogResult = true;
    }
}

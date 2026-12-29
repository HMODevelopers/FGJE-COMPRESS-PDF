using System.Windows;

namespace ComprimePDF;

public partial class SelectionModeWindow : Window
{
    public bool MultipleFiles { get; private set; }
    public SelectionModeWindow()
    {
        InitializeComponent();
        MaxHeight = Math.Max(280, SystemParameters.WorkArea.Height - 30);
    }
    private void Single_Click(object sender, RoutedEventArgs e) { MultipleFiles = false; DialogResult = true; }
    private void Multiple_Click(object sender, RoutedEventArgs e) { MultipleFiles = true; DialogResult = true; }
}

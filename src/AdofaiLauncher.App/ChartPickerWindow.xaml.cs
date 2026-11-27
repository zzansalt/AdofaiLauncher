using System.Windows;
using System.Windows.Input;
using AdofaiLauncher.Core.Models;

namespace AdofaiLauncher.App;

public partial class ChartPickerWindow : Window
{
    public ChartPickerWindow(string mapTitle, IReadOnlyList<MapChartFile> charts)
    {
        InitializeComponent();
        MapTitleText.Text = mapTitle;
        ChartListBox.ItemsSource = charts;
        if (charts.Count > 0)
            ChartListBox.SelectedIndex = 0;
    }

    public MapChartFile? SelectedChart => ChartListBox.SelectedItem as MapChartFile;

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedChart is null)
            return;

        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void ChartListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedChart is not null)
        {
            DialogResult = true;
            Close();
        }
    }
}

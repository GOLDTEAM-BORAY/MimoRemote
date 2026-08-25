using System.ComponentModel;
using System.Windows;

namespace LanScreen.Server;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = true;
        Hide();
        base.OnClosing(e);
    }

    public void Restore()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.StartAsync();
    }

    private async void StopButton_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.StopAsync();
    }

    private void HideButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
    }
}

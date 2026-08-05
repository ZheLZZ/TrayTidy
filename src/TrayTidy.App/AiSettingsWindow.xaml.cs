using System.Windows;
using TrayTidy.App.ViewModels;

namespace TrayTidy.App;

public partial class AiSettingsWindow : Window
{
    private readonly AiSettingsViewModel _viewModel;

    public AiSettingsWindow(AiSettingsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        viewModel.PropertyChanged += ViewModelPropertyChanged;
        Loaded += async (_, _) => await viewModel.InitializeAsync();
        Closed += (_, _) =>
        {
            viewModel.PropertyChanged -= ViewModelPropertyChanged;
            viewModel.Dispose();
        };
    }

    private void ApiKeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is AiSettingsViewModel viewModel) viewModel.ApiKey = ApiKeyBox.Password;
    }

    private void ViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AiSettingsViewModel.ApiKey) &&
            _viewModel.ApiKey.Length == 0 && ApiKeyBox.Password.Length > 0)
            ApiKeyBox.Clear();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

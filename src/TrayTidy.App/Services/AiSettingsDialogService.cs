using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using TrayTidy.App.ViewModels;

namespace TrayTidy.App.Services;

public sealed class AiSettingsDialogService(IServiceProvider services) : IAiSettingsDialogService
{
    public Task ShowAsync()
    {
        var window = services.GetRequiredService<AiSettingsWindow>();
        window.Owner = System.Windows.Application.Current?.Windows
            .OfType<MainWindow>()
            .FirstOrDefault(item => item.IsVisible);
        window.ShowDialog();
        return Task.CompletedTask;
    }
}

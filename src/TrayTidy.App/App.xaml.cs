using System.IO;
using System.Net.Http;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using TrayTidy.App.Services;
using TrayTidy.App.ViewModels;
using TrayTidy.Core;
using TrayTidy.Infrastructure.AI;
using TrayTidy.Infrastructure.Windows;
using TrayTidy.Persistence;
using MessageBox = System.Windows.MessageBox;

namespace TrayTidy.App;

public partial class App : System.Windows.Application
{
    private ServiceProvider? _services;
    private CancellationTokenSource? _lifetime;
    private ISingleInstanceService? _singleInstance;
    private TrayIconService? _tray;
    private MainWindow? _window;
    private bool _isExiting;
    private int _fatalErrorHandling;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var paths = LocalDataPaths.CreateDefault();
        ConfigureLogging(paths);
        RegisterGlobalErrorHandlers();
        try
        {
            _services = ConfigureServices(paths);
            if (ElevatedTerminationService.TryGetRequest(e.Args, out var elevationRequestPath,
                    out var elevationRequestHash))
            {
                await ElevatedTerminationService.ProcessRequestAsync(_services, elevationRequestPath,
                    elevationRequestHash);
                await ExitAsync();
                return;
            }

            _lifetime = new CancellationTokenSource();
            _singleInstance = _services.GetRequiredService<ISingleInstanceService>();
            if (!_singleInstance.TryAcquire())
            {
                await _singleInstance.NotifyExistingAsync();
                await _singleInstance.DisposeAsync();
                Shutdown();
                return;
            }

            await _services.GetRequiredService<SqliteDatabase>().InitializeAsync();
            _window = _services.GetRequiredService<MainWindow>();
            _window.Closing += WindowClosing;
            _singleInstance.ActivationRequested += (_, _) => Dispatcher.Invoke(ShowMainWindow);
            _ = _singleInstance.RunListenerAsync(_lifetime.Token);
            _tray = new TrayIconService(ShowMainWindow, () => _ = ScanFromTrayAsync(), () => _ = ExitAsync());
            _tray.SetVisible(true);

            var settings = await _services.GetRequiredService<ISettingsRepository>().GetAsync();
            var background = e.Args.Any(arg => arg.Equals("--background", StringComparison.OrdinalIgnoreCase));
            Log.Information("TrayTidy startup; background={Background}", background);
            if (background && !settings.StartWithWindows)
            {
                Log.Information("Ignored background launch because startup is disabled");
                await ExitAsync();
                return;
            }

            if (!background) ShowMainWindow();
            await _window.ViewModel.InitializeAsync(startScan: !background);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Application startup failed");
            if (TryBeginFatalErrorHandling())
                MessageBox.Show("后台整理启动失败。错误已写入本地日志。", "后台整理",
                    MessageBoxButton.OK, MessageBoxImage.None);
            await ExitAsync();
        }
    }

    private static ServiceProvider ConfigureServices(LocalDataPaths paths)
    {
        var services = new ServiceCollection();
        services.AddSingleton(paths);
        services.AddSingleton<SqliteDatabase>();
        services.AddSingleton<SqliteStore>();
        services.AddSingleton<IAppRuleRepository>(provider => provider.GetRequiredService<SqliteStore>());
        services.AddSingleton<IAppDecisionHistoryRepository>(provider => provider.GetRequiredService<SqliteStore>());
        services.AddSingleton<ICleanupHistoryRepository>(provider => provider.GetRequiredService<SqliteStore>());
        services.AddSingleton<IManualGroupRepository>(provider => provider.GetRequiredService<SqliteStore>());
        services.AddSingleton<ISettingsRepository>(provider => provider.GetRequiredService<SqliteStore>());
        services.AddSingleton<IAiInsightCacheRepository>(provider => provider.GetRequiredService<SqliteStore>());
        services.AddSingleton(new RecommendationOptions());
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IApplicationGrouper, ApplicationGrouper>();
        services.AddSingleton<IRecommendationEngine, RecommendationEngine>();
        services.AddSingleton<IAnomalyDetector, AnomalyDetector>();
        services.AddSingleton<ISystemProcessGuard, SystemProcessGuard>();
        services.AddSingleton<IProcessSnapshotProvider, WindowsProcessSnapshotProvider>();
        services.AddSingleton<IProcessActivitySampler, ProcessActivitySampler>();
        services.AddSingleton<IForegroundWindowProvider, ForegroundWindowProvider>();
        services.AddSingleton<IApplicationActivationService, ApplicationActivationService>();
        services.AddSingleton<IApplicationTerminationService, ApplicationTerminationService>();
        services.AddSingleton<IElevatedTerminationService, ElevatedTerminationService>();
        services.AddSingleton<IStartupRegistrationService, StartupRegistrationService>();
        services.AddSingleton<ISingleInstanceService, SingleInstanceService>();
        services.AddSingleton<IApplicationIconProvider, ApplicationIconProvider>();
        services.AddSingleton<IOnDemandScanService, OnDemandScanService>();
        services.AddSingleton<IAiSecretStore, WindowsCredentialManagerSecretStore>();
        services.AddSingleton(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        });
        services.AddSingleton<EndpointValidator>();
        services.AddSingleton<AiPayloadSanitizer>();
        services.AddSingleton<AiResponseParser>();
        services.AddSingleton<AiAdviceSafetyFilter>();
        services.AddSingleton<IAiApplicationAdvisor, OpenAiCompatibleApplicationAdvisor>();
        services.AddSingleton<IAiAnalysisCoordinator, AiAnalysisCoordinator>();
        services.AddSingleton<IAiSettingsDialogService, AiSettingsDialogService>();
        services.AddTransient<AiSettingsViewModel>();
        services.AddTransient<AiSettingsWindow>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
        return services.BuildServiceProvider();
    }

    private static void ConfigureLogging(LocalDataPaths paths)
    {
        Directory.CreateDirectory(paths.LogsDirectory);
        Log.Logger = new LoggerConfiguration().MinimumLevel.Information()
            .WriteTo.File(Path.Combine(paths.LogsDirectory, "traytidy-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                fileSizeLimitBytes: 5 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }

    private void RegisterGlobalErrorHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Fatal(args.Exception, "Unhandled dispatcher exception");
            args.Handled = true;
            if (!TryBeginFatalErrorHandling()) return;

            MessageBox.Show("后台整理遇到界面错误，即将退出。错误已写入本地日志。", "后台整理",
                MessageBoxButton.OK, MessageBoxImage.None);
            _ = ExitAsync();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Fatal(args.ExceptionObject as Exception, "Unhandled domain exception");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };
    }

    private bool TryBeginFatalErrorHandling() => Interlocked.Exchange(ref _fatalErrorHandling, 1) == 0;

    private void WindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isExiting) return;
        e.Cancel = true;
        _window?.Hide();
        _tray?.SetVisible(true);
    }

    private void ShowMainWindow()
    {
        if (_window is null) return;
        Log.Information("Showing main window");
        var area = SystemParameters.WorkArea;
        _window.Left = Math.Max(area.Left, area.Right - _window.Width - 12);
        _window.Top = Math.Max(area.Top, area.Bottom - _window.Height - 12);
        if (!_window.IsVisible) _window.Show();
        Log.Information("Main window shown; visible={Visible}", _window.IsVisible);
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _window.Topmost = true;
        _window.Topmost = false;
        _window.Focus();
    }

    private async Task ScanFromTrayAsync()
    {
        ShowMainWindow();
        if (_window is not null) await _window.ViewModel.RequestScanAsync();
    }

    private async Task ExitAsync()
    {
        if (_isExiting) return;
        _isExiting = true;
        try
        {
            _lifetime?.Cancel();
            _tray?.Dispose();
            _tray = null;
            if (_services is not null)
            {
                await _services.DisposeAsync();
                _services = null;
            }
            else if (_singleInstance is not null)
            {
                await _singleInstance.DisposeAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error while shutting down");
        }
        finally
        {
            _window?.Close();
            _lifetime?.Dispose();
            Log.CloseAndFlush();
            Shutdown();
        }
    }
}

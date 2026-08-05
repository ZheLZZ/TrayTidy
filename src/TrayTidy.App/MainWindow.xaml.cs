using System.Windows;
using System.Windows.Media.Animation;
using TrayTidy.App.ViewModels;

namespace TrayTidy.App;

public partial class MainWindow : Window
{
    private const string CleanupEnterStoryboardKey = "CleanupEnterStoryboard";
    private const string CleanupAmbientStoryboardKey = "CleanupAmbientStoryboard";
    private const string CleanupCompleteStoryboardKey = "CleanupCompleteStoryboard";
    private const string CleanupExitStoryboardKey = "CleanupExitStoryboard";
    private bool _isCleanupAnimationRunning;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    public MainViewModel ViewModel => (MainViewModel)DataContext;

    private async void CloseSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isCleanupAnimationRunning) return;

        var selectedCount = ViewModel.Applications.Count(item => item.IsSelected);
        if (selectedCount == 0) return;

        _isCleanupAnimationRunning = true;
        CleanupCountText.Text = selectedCount.ToString();
        CleanupTitleText.Text = "正在释放后台空间";
        CleanupSubtitleText.Text = "安全关闭已选应用，请稍候";

        if (!SystemParameters.ClientAreaAnimation)
        {
            _isCleanupAnimationRunning = false;
            return;
        }

        CleanupOverlay.Visibility = Visibility.Visible;
        Storyboard(CleanupEnterStoryboardKey).Begin(this, HandoffBehavior.SnapshotAndReplace, true);
        Storyboard(CleanupAmbientStoryboardKey).Begin(this, HandoffBehavior.SnapshotAndReplace, true);

        try
        {
            // Yielding here lets Button execute its bound command after the Click event.
            await Task.Delay(280);
            var executionTask = ViewModel.CloseSelectedCommand.ExecutionTask;
            if (executionTask is not null) await executionTask;

            CleanupTitleText.Text = ViewModel.CanForceRemaining ? "第一轮处理完成" : "后台已经轻盈了";
            CleanupSubtitleText.Text = ViewModel.CanForceRemaining
                ? "仍有应用在运行，可选择彻底终止"
                : "已完成处理，应用列表正在更新";
            Storyboard(CleanupCompleteStoryboardKey).Begin(this, HandoffBehavior.SnapshotAndReplace, true);
            await Task.Delay(720);
        }
        catch
        {
            CleanupTitleText.Text = "本次处理未完成";
            CleanupSubtitleText.Text = "应用列表已保留，可以稍后重试";
            Storyboard(CleanupCompleteStoryboardKey).Begin(this, HandoffBehavior.SnapshotAndReplace, true);
            await Task.Delay(720);
        }
        finally
        {
            Storyboard(CleanupAmbientStoryboardKey).Stop(this);
            Storyboard(CleanupExitStoryboardKey).Begin(this, HandoffBehavior.SnapshotAndReplace, true);
            await Task.Delay(480);
            RemoveCleanupAnimations();
            CleanupOverlay.Visibility = Visibility.Collapsed;
            _isCleanupAnimationRunning = false;
        }
    }

    private Storyboard Storyboard(string key) => (Storyboard)FindResource(key);

    private void RemoveCleanupAnimations()
    {
        Storyboard(CleanupEnterStoryboardKey).Remove(this);
        Storyboard(CleanupAmbientStoryboardKey).Remove(this);
        Storyboard(CleanupCompleteStoryboardKey).Remove(this);
        Storyboard(CleanupExitStoryboardKey).Remove(this);
    }
}

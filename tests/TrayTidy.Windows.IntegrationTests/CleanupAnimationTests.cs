using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using TrayTidy.App;

namespace TrayTidy.Windows.IntegrationTests;

public sealed class CleanupAnimationTests
{
    [Fact]
    public void MainWindow_CleanupStoryboards_LoadAndResolveTheirTargets()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new MainWindow(null!);
                var storyboardKeys = new[]
                {
                    "CleanupEnterStoryboard",
                    "CleanupAmbientStoryboard",
                    "CleanupCompleteStoryboard",
                    "CleanupExitStoryboard"
                };

                foreach (var key in storyboardKeys)
                {
                    var storyboard = Assert.IsType<Storyboard>(window.FindResource(key));
                    storyboard.Begin(window, HandoffBehavior.SnapshotAndReplace, true);
                    storyboard.Remove(window);
                }

                var capturePath = Environment.GetEnvironmentVariable("TRAYTIDY_CLEANUP_QA_FRAME");
                if (!string.IsNullOrWhiteSpace(capturePath)) CaptureCleanupFrame(window, capturePath);

                window.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "WPF animation check timed out.");
        Assert.Null(failure);
    }

    private static void CaptureCleanupFrame(MainWindow window, string outputPath)
    {
        var root = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        var overlay = Assert.IsType<Grid>(window.FindName("CleanupOverlay"));
        var appSurface = Assert.IsType<Grid>(window.FindName("AppSurface"));
        var core = Assert.IsType<Border>(window.FindName("CleanupCore"));
        var titlePanel = Assert.IsType<StackPanel>(window.FindName("CleanupTitlePanel"));
        var countText = Assert.IsType<TextBlock>(window.FindName("CleanupCountText"));

        overlay.Visibility = Visibility.Visible;
        overlay.Opacity = 1;
        appSurface.Opacity = 0.28;
        ((ScaleTransform)appSurface.RenderTransform).ScaleX = 0.975;
        ((ScaleTransform)appSurface.RenderTransform).ScaleY = 0.975;
        core.Opacity = 1;
        titlePanel.Opacity = 1;
        countText.Text = "3";

        var size = new Size(720, 760);
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();

        var bitmap = new RenderTargetBitmap(720, 760, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }
}

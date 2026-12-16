using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using YuGiOhOverlay.Application;
using YuGiOhOverlay.Domain;
using YuGiOhOverlay.Infrastructure;
using YuGiOhOverlay.Windows;

namespace YuGiOhOverlay.UI.Tests;

public sealed class CalibrationTests
{
    private const int PixelLimit = 8000000;
    private static readonly ClientGeometry Geometry = new(-1920, 40, 1920, 1080, 144);
    private static readonly CaptureProfile Hand = new(new(.25, .75, .5, .25), 16d / 9, 144);

    [Fact]
    public Task FieldCanBeRedrawnAndTouchHandAt150Percent() => GuideSelectionTests.OnDispatcher(_ =>
    {
        var dialog = new CalibrationWindow(Geometry, ObservationArea.AlliedField, AssistantSettings.Default with { Capture = Hand });
        var canvas = (Canvas)dialog.Content;
        canvas.Measure(new Size(1280, 720));
        canvas.Arrange(new Rect(0, 0, 1280, 720));
        var hint = Assert.Single(canvas.Children.OfType<TextBlock>());
        Assert.Null(dialog.Draw(new(300, 400), new(302, 405)));
        Assert.Contains("petite", hint.Text);
        Assert.Null(dialog.Draw(new(100, 200), new(1100, 541)));
        Assert.Contains("recouvre la main", hint.Text);
        var profile = Assert.IsType<CaptureProfile>(dialog.Draw(new(1100, 540), new(100, 200)));
        Assert.Equal(new System.Drawing.Rectangle(150, 300, 1500, 510),
            profile.CaptureBounds(Geometry, PixelLimit, ObservationArea.AlliedField));
        Assert.Equal(new System.Drawing.Rectangle(200, 400, 2000, 680),
            profile.CaptureBounds(Geometry with { Width = 2560, Height = 1440 }, PixelLimit, ObservationArea.AlliedField));
        Assert.Contains("terrain allié", Assert.Throws<InvalidOperationException>(() =>
            profile.CaptureBounds(Geometry with { Dpi = 96 }, PixelLimit, ObservationArea.AlliedField)).Message);
        dialog.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public async Task FieldAndHandSurviveRestartAndCancelledReplacement()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "calibration-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AssistantSettingsStore(Path.Combine(folder, "assistant.json"));
            var field = new CaptureProfile(new(.1, .4, .8, .35), 16d / 9, 144);
            var settings = AssistantSettings.Default.WithCalibration(field, true);
            await store.SaveAsync(settings, default);
            var loaded = await new AssistantSettingsStore(Path.Combine(folder, "assistant.json")).LoadAsync(default);
            Assert.Equal(field, loaded.FieldCapture);
            var both = loaded.WithCalibration(Hand, false);
            await store.SaveAsync(both, default);
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                store.SaveAsync(AssistantSettings.Default, cancel.Token));
            Assert.Equal(both, await new AssistantSettingsStore(Path.Combine(folder, "assistant.json")).LoadAsync(default));
            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        }
        finally
        {
            File.Delete(Path.Combine(folder, "assistant.json"));
            if (Directory.Exists(folder)) Directory.Delete(folder);
        }
    }

    private sealed class Clock : IClock { public DateTimeOffset UtcNow => DateTimeOffset.UtcNow; }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();

    [Fact]
    public Task ModalSelectionCanBeRetriedSavedAndReopened() => GuideSelectionTests.OnDispatcher(async dispatcher =>
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "calibration-" + Guid.NewGuid().ToString("N"));
        var target = new Window
        {
            Width = 640,
            Height = 400,
            Left = 80,
            Top = 60,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = Brushes.DarkBlue,
            Content = new Border { Background = Brushes.Lime, Margin = new Thickness(80, 120, 80, 120) }
        };
        var configuration = new Window { Width = 400, Height = 300, Left = 100, Top = 100, ShowInTaskbar = false };
        TargetWindow Describe(Window window) => new(new WindowInteropHelper(window).Handle, (uint)Environment.ProcessId, window.Title);
        CalibrationWindow Dialog() => PresentationSource.CurrentSources.OfType<HwndSource>()
            .Where(s => s.Dispatcher == dispatcher).Select(s => s.RootVisual).OfType<CalibrationWindow>().Single();
        try
        {
            target.Show();
            configuration.Show();
            await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var game = Describe(target);
            var geometry = WindowCatalog.Geometry(game);
            var hand = new CaptureProfile(new(.25, .75, .5, .25), geometry.Width / (double)geometry.Height, geometry.Dpi);
            var edit = dispatcher.InvokeAsync(() =>
            {
                var dialog = Dialog();
                try
                {
                    Assert.False(configuration.IsVisible);
                    Assert.Equal(geometry, WindowCatalog.Geometry(Describe(dialog)));
                    var canvas = (Canvas)dialog.Content;
                    Assert.NotNull(canvas.InputHitTest(new Point(120, 140)));
                    dialog.BeginSelection(new(100, 140));
                    Assert.True(dialog.IsMouseCaptured);
                    dialog.FinishSelection(new(400, 340));
                    Assert.Null(dialog.Selection);
                    dialog.BeginSelection(new(100, 140));
                    dialog.FinishSelection(new(500, 260));
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            var settings = AssistantSettings.Default with { Capture = hand };
            var field = CalibrationWindow.SelectRegion(configuration, game, ObservationArea.AlliedField, settings);
            await edit;
            Assert.True(configuration.IsVisible);
            Assert.NotNull(field);
            await new AssistantSettingsStore(Path.Combine(folder, "assistant.json")).SaveAsync(settings.WithCalibration(field.Value.Profile, true), default);
            var loaded = await new AssistantSettingsStore(Path.Combine(folder, "assistant.json")).LoadAsync(default);
            Assert.Equal(hand, loaded.Capture);
            Assert.Equal(field.Value.Profile, loaded.FieldCapture);
            var savedField = Assert.IsType<CaptureProfile>(loaded.FieldCapture);
            var bounds = savedField.CaptureBounds(geometry, PixelLimit, ObservationArea.AlliedField);
            Assert.Equal((int)Math.Round(geometry.Width * 400d / 640), bounds.Width);
            Assert.Equal((int)Math.Round(geometry.Height * 120d / 400), bounds.Height);
            var cancel = dispatcher.InvokeAsync(() =>
            {
                var dialog = Dialog();
                try
                {
                    var canvas = (Canvas)dialog.Content;
                    var saved = Assert.Single(canvas.Children.OfType<System.Windows.Shapes.Rectangle>()
                        .Where(r => r.Stroke == Brushes.Aquamarine && !r.IsHitTestVisible));
                    Assert.Equal(100, Canvas.GetLeft(saved), 1);
                    Assert.Equal(140, Canvas.GetTop(saved), 1);
                    Assert.Equal(400, saved.Width, 1);
                    Assert.Equal(120, saved.Height, 1);
                    dialog.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog)!, 0, Key.Escape)
                    { RoutedEvent = Keyboard.KeyDownEvent });
                    Assert.False(dialog.IsVisible);
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.Null(CalibrationWindow.SelectRegion(configuration, game, ObservationArea.AlliedField, loaded));
            await cancel;
            Assert.True(configuration.IsVisible);

            var recover = dispatcher.InvokeAsync(() =>
            {
                var dialog = Dialog();
                try
                {
                    dialog.BeginSelection(new(500, 260));
                    dialog.UpdateSelection(new(100, 140));
                    dialog.ReleaseMouseCapture();
                    Assert.Null(dialog.Selection);
                    dialog.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog)!, 0, Key.Enter)
                    { RoutedEvent = Keyboard.KeyDownEvent });
                    Assert.Equal(loaded.FieldCapture, dialog.Selection);
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            var recovered = CalibrationWindow.SelectRegion(configuration, game, ObservationArea.AlliedField, loaded);
            await recover;
            Assert.Equal(field, recovered);

            // Screen capture requires an interactive foreground desktop, unlike calibration.
            if (Environment.GetEnvironmentVariable("YUGIOH_TEST_DESKTOP_CAPTURE") == "1")
            {
                configuration.Hide();
                await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                target.Activate();
                for (var attempt = 0; GetForegroundWindow() != game.Handle && attempt < 40; attempt++)
                    await Task.Delay(100);
                Assert.True(GetForegroundWindow() == game.Handle, "La fenêtre de test doit rester au premier plan pour la capture GDI.");
                var capture = new WindowCapture(game, savedField, new Clock(), PixelLimit, ObservationArea.AlliedField);
                var frame = await capture.CaptureAsync(default);
                using var stream = new MemoryStream(frame.Png);
                var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Assert.Equal(bounds.Width, bitmap.PixelWidth);
                Assert.Equal(bounds.Height, bitmap.PixelHeight);
                var pixels = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr24, null, 0);
                var center = new byte[3];
                pixels.CopyPixels(new Int32Rect(bitmap.PixelWidth / 2, bitmap.PixelHeight / 2, 1, 1), center, 3, 0);
                Assert.Equal(new byte[] { 0, 255, 0 }, center);
            }
        }
        finally
        {
            configuration.Close();
            target.Close();
            if (Directory.Exists(folder))
            {
                File.Delete(Path.Combine(folder, "assistant.json"));
                Directory.Delete(folder);
            }
        }
    });
}

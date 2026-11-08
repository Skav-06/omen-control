#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace OmenControl;

/// <summary>
/// Debug-only: lets a non-elevated dev shell screenshot or close this elevated app via request files in
/// %TEMP%\OmenControlDev (snap.req -> snap.png, quit.req -> exit). UIPI blocks the usual ways.
/// </summary>
static class DevHooks
{
    static readonly string Dir = Path.Combine(Path.GetTempPath(), "OmenControlDev");

    public static void Start(Window window)
    {
        Directory.CreateDirectory(Dir);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) =>
        {
            string snap = Path.Combine(Dir, "snap.req"), quit = Path.Combine(Dir, "quit.req"), select = Path.Combine(Dir, "select.req");
            if (File.Exists(quit)) { File.Delete(quit); ((App)Application.Current).ExitApp(); return; }
            string fade = Path.Combine(Dir, "fade.req");
            if (File.Exists(fade)) { File.Delete(fade); _ = FadeTest(); return; }
            if (File.Exists(select))
            {
                // select.req holds the x:Name of a RadioButton/CheckBox to check (e.g. TabPower).
                // Or "ComboName=Item text" to pick a dropdown item.
                string name = File.ReadAllText(select).Trim();
                File.Delete(select);
                string[] parts = name.Split('=', 2);
                if (parts.Length == 2 && Find(window, parts[0]) is System.Windows.Controls.ComboBox cb)
                    cb.SelectedItem = cb.Items.Cast<object>().FirstOrDefault(i => i?.ToString() == parts[1]);
                else if (Find(window, name) is System.Windows.Controls.Primitives.ToggleButton t) t.IsChecked = true;
                return;
            }
            if (!File.Exists(snap)) return;
            string target = File.ReadAllText(snap).Trim();
            File.Delete(snap);
            Save(window, target.Length > 0 ? target : Path.Combine(Dir, "snap.png"));
        };
        timer.Start();
    }

    /// <summary>Fades to solid blue and back to the current lighting, logging how long each fade took.</summary>
    static async Task FadeTest()
    {
        var svc = App.Lighting;
        var original = Services.LightingSchedule.Clone(svc.L);
        var blue = Services.LightingSchedule.Clone(svc.L);
        blue.KeyboardMode = Services.LightMode.Static;
        blue.KeyColors = Enumerable.Repeat("#0050FF", Hardware.KeyboardLighting.LedCount).ToArray();
        blue.LightBarFollowsKeyboard = false;
        blue.LightBarMode = Services.LightMode.Static;
        blue.LightBarZones = Enumerable.Repeat("#0050FF", 4).ToArray();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await svc.TransitionToAsync(blue, 4);
        Services.Log.Write($"Fade test: to blue took {sw.ElapsedMilliseconds} ms");
        await Task.Delay(1000);
        sw.Restart();
        await svc.TransitionToAsync(original, 4);
        Services.Log.Write($"Fade test: back took {sw.ElapsedMilliseconds} ms");
    }

    static FrameworkElement? Find(DependencyObject root, string name)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && fe.Name == name) return fe;
            if (Find(child, name) is { } hit) return hit;
        }
        return null;
    }

    static void Save(Window window, string path)
    {
        var root = (FrameworkElement)window.Content;
        var dpi = VisualTreeHelper.GetDpi(root);
        var rtb = new RenderTargetBitmap((int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle(window.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        rtb.Render(bg);
        rtb.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
#endif

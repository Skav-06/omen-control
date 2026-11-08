using System.Drawing;
using System.Windows.Forms;
using OmenControl.Services;

namespace OmenControl;

/// <summary>System tray icon: double-click opens the window; menu has Open, Start with Windows and Exit.</summary>
sealed class TrayIcon : IDisposable
{
    readonly NotifyIcon _icon;

    public TrayIcon(Action open, Action exit)
    {
        var autostart = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true, Checked = Autostart.IsEnabled() };
        autostart.Click += (_, _) =>
        {
            bool ok = autostart.Checked ? Autostart.Enable() : Autostart.Disable();
            if (!ok) autostart.Checked = !autostart.Checked;
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open OMEN Control", null, (_, _) => open());
        menu.Items.Add(autostart);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit (fans return to BIOS control)", null, (_, _) => exit());

        _icon = new NotifyIcon
        {
            Icon = DrawIcon(),
            Text = "OMEN Control",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => open();
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) open(); };
    }

    /// <summary>The app icon (Assets/OmenControl.ico) at the tray's size for the current DPI.</summary>
    static Icon DrawIcon()
    {
        var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/OmenControl.ico"));
        using var stream = res!.Stream;
        return new Icon(stream, SystemInformation.SmallIconSize);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}

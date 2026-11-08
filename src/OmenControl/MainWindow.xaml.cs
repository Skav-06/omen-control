using System.Windows;
using System.Windows.Controls;
using OmenControl.Views;

namespace OmenControl;

public partial class MainWindow : Window
{
    static readonly string[] Sections =
    {
        "System Vitals", "Performance Control", "Advanced Performance Tuning",
        "Lighting", "Graphics Switcher", "Network Booster", "Key Assignments",
    };

    readonly Dictionary<string, FrameworkElement> _pages = new();
    readonly List<RadioButton> _sidebar = new(), _tabs = new();
    bool _syncing;

    public MainWindow()
    {
        InitializeComponent();
        foreach (var name in Sections)
        {
            var side = new RadioButton { Content = name, Style = (Style)FindResource("SidebarItem"), GroupName = "side",
                                         Name = "Nav" + name.Replace(" ", "") };
            var tab = new RadioButton { Content = name, Style = (Style)FindResource("TopTab"), GroupName = "tab" };
            side.Checked += (_, _) => Navigate(name);
            tab.Checked += (_, _) => Navigate(name);
            SidebarItems.Children.Add(side);
            TabItems.Children.Add(tab);
            _sidebar.Add(side);
            _tabs.Add(tab);
        }
        _sidebar[1].IsChecked = true; // Performance Control

        // Closing the window frees it and its pages; fan curves and power logic keep running in the tray, which
        // opens a new window on demand. Tray > Exit quits. Pages have to let go of the services or they'd stay in memory.
        Closed += (_, _) =>
        {
            foreach (var page in _pages.Values.OfType<IDisposable>()) page.Dispose();
        };
    }

    void Navigate(string name)
    {
        if (_syncing) return;
        _syncing = true;
        int i = Array.IndexOf(Sections, name);
        _sidebar[i].IsChecked = true;
        _tabs[i].IsChecked = true;
        _syncing = false;

        if (!_pages.TryGetValue(name, out var page))
        {
            page = name switch
            {
                "Performance Control" => new PerformanceControlView(),
                "Lighting" => new LightingView(),
                _ => new PlaceholderView(name),
            };
            _pages[name] = page;
        }
        PageHost.Content = page;
    }
}

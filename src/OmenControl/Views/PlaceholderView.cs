using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OmenControl.Views;

/// <summary>Stand-in for sections that are not built yet.</summary>
public sealed class PlaceholderView : Grid
{
    public PlaceholderView(string section)
    {
        Background = (Brush)Application.Current.FindResource("PageBg");
        Children.Add(new TextBlock
        {
            Text = $"{section} is coming in a later build.",
            Foreground = (Brush)Application.Current.FindResource("TextSecondary"),
            FontSize = 20,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
    }
}

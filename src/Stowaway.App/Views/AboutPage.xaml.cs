using System.Reflection;
using System.Windows.Controls;
using Stowaway.Core.Sync;

namespace Stowaway.App.Views;

public partial class AboutPage : Page
{
    public AboutPage()
    {
        InitializeComponent();
        var v = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "dev";
        VersionText.Text = $"Stowaway v{v}   (WPF + WPF-UI, .NET 9)";
        PresetsList.ItemsSource = ExclusionPresetInfo.All;
    }
}

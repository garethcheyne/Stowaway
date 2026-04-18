using System.Windows.Media;
using Stowaway.Core.Ipc;
using Wpfui = Wpf.Ui.Controls;

namespace Stowaway.App;

public partial class MainWindow : Wpfui.FluentWindow
{
    public MainWindow()
    {
        InitializeComponent();

        App.Ipc.Connected    += () => SetConnectionState(true, "Connected");
        App.Ipc.Disconnected += () => SetConnectionState(false, "Disconnected");
        App.Ipc.StatusChanged += OnStatus;

        Loaded += (_, _) => RootNavigation.Navigate(typeof(Views.DashboardPage));
    }

    private void OnStatus(StatusPayload s)
    {
        var color = s.State switch
        {
            ServiceState.Syncing       => Colors.DodgerBlue,
            ServiceState.Idle          => Colors.LimeGreen,
            ServiceState.Paused        => Colors.Goldenrod,
            ServiceState.AwayFromHome  => Colors.OrangeRed,
            ServiceState.Error         => Colors.Red,
            _                          => Colors.Gray,
        };
        StatusDot.Fill = new SolidColorBrush(color);
        StatusText.Text = $"{s.State}" + (string.IsNullOrEmpty(s.Message) ? "" : $" — {s.Message}");
        LocationText.Text = s.NasReachable ? "At home • NAS reachable" : "Away from home";
    }

    private void SetConnectionState(bool ok, string msg)
    {
        if (!ok)
        {
            StatusDot.Fill = new SolidColorBrush(Colors.Gray);
            StatusText.Text = msg;
            LocationText.Text = "";
        }
    }
}

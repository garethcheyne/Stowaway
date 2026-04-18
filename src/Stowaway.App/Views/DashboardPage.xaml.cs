using System.Windows;
using System.Windows.Controls;
using Stowaway.Core.Ipc;

namespace Stowaway.App.Views;

public partial class DashboardPage : Page
{
    private bool _paused;

    public DashboardPage()
    {
        InitializeComponent();
        App.Ipc.StatusChanged += OnStatus;
        App.Ipc.Progress += OnProgress;
        App.Ipc.StorageChanged += OnStorage;
        Loaded += async (_, _) =>
        {
            if (App.Ipc.IsConnected) await RequestRefreshAsync();
        };
        Unloaded += (_, _) =>
        {
            App.Ipc.StatusChanged -= OnStatus;
            App.Ipc.Progress -= OnProgress;
            App.Ipc.StorageChanged -= OnStorage;
        };
    }

    private void OnStatus(StatusPayload s)
    {
        StateText.Text = s.State.ToString();
        StateDetail.Text = s.Message ?? "";
        LastSyncText.Text = s.LastSyncUtc?.ToLocalTime().ToString("g") ?? "—";
        NextSyncText.Text = s.NextSyncUtc?.ToLocalTime().ToString("T") ?? "—";
        NasText.Text = s.NasReachable ? "Reachable" : "Unreachable";
        _paused = s.State == ServiceState.Paused;
        PauseButton.Content = _paused ? "Resume" : "Pause";
        if (s.CurrentFolder is not null) ProgressFolderText.Text = "Syncing: " + s.CurrentFolder;
    }

    private void OnProgress(ProgressPayload p)
    {
        ProgressFolderText.Text = p.Completed ? $"Completed: {p.FolderName}" : $"Syncing: {p.FolderName}";
        ProgressFileText.Text = p.CurrentFile ?? "";
        if (p.BytesTotal > 0)
        {
            ProgressBarBytes.Value = (double)p.BytesDone * 100 / p.BytesTotal;
        }
        else
        {
            ProgressBarBytes.Value = p.Completed ? 100 : 0;
        }
        ProgressNumbersText.Text =
            $"{p.FilesDone}/{p.FilesTotal} files  •  {HumanBytes(p.BytesDone)} / {HumanBytes(p.BytesTotal)}";
    }

    private void OnStorage(StoragePayload s)
    {
        if (s.LocalDrive is { } l)
        {
            var pctUsed = l.TotalBytes > 0 ? (double)l.UsedBytes * 100 / l.TotalBytes : 0;
            LocalDriveText.Text = $"Local {l.Path}:  {HumanBytes(l.UsedBytes)} used / {HumanBytes(l.TotalBytes)} total  ({pctUsed:0.0}%)";
            LocalDriveBar.Value = pctUsed;
        }
        if (s.NasDrive is { } n)
            NasDriveText.Text = $"NAS {n.Path}:  {HumanBytes(n.TotalBytes)} in backups";
        else
            NasDriveText.Text = "NAS: unavailable";
    }

    private async void SyncNow_Click(object sender, RoutedEventArgs e)
    {
        try { await App.Ipc.FireAndForgetAsync(Commands.SyncNow); }
        catch { /* ignored */ }
    }

    private async void Pause_Click(object sender, RoutedEventArgs e)
    {
        try { await App.Ipc.FireAndForgetAsync(_paused ? Commands.Resume : Commands.Pause); }
        catch { /* ignored */ }
    }

    private async void RefreshStorage_Click(object sender, RoutedEventArgs e) => await RequestRefreshAsync();

    private static async Task RequestRefreshAsync()
    {
        try
        {
            _ = await App.Ipc.RequestAsync(Commands.GetStorage);
            _ = await App.Ipc.RequestAsync(Commands.GetStatus);
        }
        catch { /* ignored */ }
    }

    private static string HumanBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double val = bytes; int i = 0;
        while (val >= 1024 && i < units.Length - 1) { val /= 1024; i++; }
        return $"{val:0.##} {units[i]}";
    }
}

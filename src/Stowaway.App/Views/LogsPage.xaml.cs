using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Stowaway.Core.Ipc;

namespace Stowaway.App.Views;

public partial class LogsPage : Page
{
    private const int MaxDisplay = 1000;
    public ObservableCollection<RunRow> RunRows { get; } = new();

    public LogsPage()
    {
        InitializeComponent();
        RunsGrid.ItemsSource = RunRows;
        App.Ipc.LogReceived += OnLog;
        App.Ipc.RunCompleted += OnRunCompleted;
        Loaded += async (_, _) => { await LoadRecentAsync(); await LoadRunsAsync(); };
        Unloaded += (_, _) =>
        {
            App.Ipc.LogReceived -= OnLog;
            App.Ipc.RunCompleted -= OnRunCompleted;
        };
    }

    private async Task LoadRecentAsync()
    {
        try
        {
            if (!App.Ipc.IsConnected) return;
            var reply = await App.Ipc.RequestAsync(Commands.GetRecentLogs);
            var list = IpcFraming.DeserializePayload<List<LogPayload>>(reply);
            if (list is null) return;
            LogList.Items.Clear();
            foreach (var p in list) AddLine(p);
        }
        catch { /* ignore */ }
    }

    private async Task LoadRunsAsync()
    {
        try
        {
            if (!App.Ipc.IsConnected) return;
            var reply = await App.Ipc.RequestAsync(Commands.GetRecentRuns);
            var runs = IpcFraming.DeserializePayload<List<SyncRunSummaryPayload>>(reply);
            RunRows.Clear();
            if (runs is null) return;
            foreach (var r in runs)
                foreach (var f in r.Folders)
                    RunRows.Add(RunRow.From(r, f));
        }
        catch { /* ignore */ }
    }

    private void OnRunCompleted(SyncRunSummaryPayload run)
    {
        Dispatcher.BeginInvoke(() =>
        {
            foreach (var f in run.Folders) RunRows.Insert(0, RunRow.From(run, f));
            while (RunRows.Count > 200) RunRows.RemoveAt(RunRows.Count - 1);
        });
    }

    private void OnLog(LogPayload p) => AddLine(p);

    private void AddLine(LogPayload p)
    {
        var line = $"[{p.Timestamp:yyyy-MM-dd HH:mm:ss}] [{p.Level,-5}] [{p.Category}] {p.Message}";
        LogList.Items.Add(line);
        while (LogList.Items.Count > MaxDisplay) LogList.Items.RemoveAt(0);
        if (LogList.Items.Count > 0)
            LogList.ScrollIntoView(LogList.Items[^1]);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await LoadRecentAsync();
        await LoadRunsAsync();
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => LogList.Items.Clear();

    public sealed class RunRow
    {
        public string StartedLocal { get; set; } = "";
        public string FolderName { get; set; } = "";
        public string CopiedText { get; set; } = "";
        public string QuarantinedText { get; set; } = "";
        public long CopyErrors { get; set; }
        public string SafetyText { get; set; } = "";

        public static RunRow From(SyncRunSummaryPayload run, SyncFolderRunSummary f) => new()
        {
            StartedLocal = run.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
            FolderName = f.FolderName,
            CopiedText = $"{f.FilesCopied:N0} ({FormatBytes(f.BytesCopied)})",
            QuarantinedText = f.FilesQuarantined == 0 ? "—" : $"{f.FilesQuarantined:N0} ({FormatBytes(f.BytesQuarantined)})",
            CopyErrors = f.CopyErrors,
            SafetyText = f.SafetyTripped ? $"⚠ {f.SafetyReason}" : "OK",
        };

        private static string FormatBytes(long b)
        {
            string[] u = { "B", "KB", "MB", "GB", "TB" };
            double v = b; int i = 0;
            while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
            return $"{v:0.##} {u[i]}";
        }
    }
}

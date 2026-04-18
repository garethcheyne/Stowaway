using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Stowaway.Core.Configuration;
using Stowaway.Core.Ipc;
using Stowaway.Core.Sync;

namespace Stowaway.App.Views;

public partial class SettingsPage : Page
{
    private StowawayConfig? _config;
    private readonly List<(ExclusionPreset Preset, CheckBox Check)> _checks = new();

    public SettingsPage()
    {
        InitializeComponent();
        BuildPresetChecks();
        StartOnBootCheck.IsChecked = StartupRegistration.IsEnabled();
        DataPathText.Text = "Shared data folder: " + ConfigStore.DataDirectory;
        Loaded += async (_, _) => await LoadAsync();
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
        => OpenPath(ConfigStore.DataDirectory);

    private void OpenRunLogs_Click(object sender, RoutedEventArgs e)
        => OpenPath(System.IO.Path.Combine(ConfigStore.DataDirectory, "logs", "runs"));

    private static void OpenPath(string path)
    {
        try
        {
            System.IO.Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch { /* swallow; best effort */ }
    }

    private async void StartOnBoot_Changed(object sender, RoutedEventArgs e)
    {
        try { StartupRegistration.SetEnabled(StartOnBootCheck.IsChecked == true); }
        catch (Exception ex) { await Dialogs.ErrorAsync("Could not update startup: " + ex.Message); }
    }

    private void BuildPresetChecks()
    {
        PresetsPanel.Children.Clear();
        _checks.Clear();
        foreach (var info in ExclusionPresetInfo.All)
        {
            var cb = new CheckBox
            {
                Content = info.Name,
                Margin = new Thickness(0, 0, 16, 8),
                ToolTip = info.Summary + "\n" + info.Reason,
                MinWidth = 180,
            };
            _checks.Add((info.Preset, cb));
            PresetsPanel.Children.Add(cb);
        }
    }

    private async Task LoadAsync()
    {
        try
        {
            if (!App.Ipc.IsConnected) return;
            var reply = await App.Ipc.RequestAsync(Commands.GetConfig);
            var cfg = IpcFraming.DeserializePayload<StowawayConfig>(reply);
            if (cfg is null) return;
            _config = cfg;
            NasRootBox.Text = cfg.NasRoot;
            NasHostBox.Text = cfg.NasHostOrIp;
            IntervalBox.Value = cfg.NetworkProbeIntervalSeconds;
            ParallelBox.Value = cfg.MaxParallelCopies;
            ThresholdBox.Value = Math.Round(cfg.DeleteSafetyThresholdPercent * 100);
            MinDeletesBox.Value = cfg.DeleteSafetyMinAbsoluteDeletes;
            QuarantineDaysBox.Value = cfg.QuarantineRetentionDays;
            foreach (var (p, cb) in _checks) cb.IsChecked = (cfg.DefaultExclusionPresets & p) != 0;
        }
        catch (Exception ex) { await Dialogs.ErrorAsync("Load failed: " + ex.Message); }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_config is null) return;
        _config.NasRoot = NasRootBox.Text?.Trim() ?? _config.NasRoot;
        _config.NasHostOrIp = NasHostBox.Text?.Trim() ?? _config.NasHostOrIp;
        _config.NetworkProbeIntervalSeconds = (int)(IntervalBox.Value ?? _config.NetworkProbeIntervalSeconds);
        _config.MaxParallelCopies = (int)(ParallelBox.Value ?? _config.MaxParallelCopies);
        _config.DeleteSafetyThresholdPercent = (ThresholdBox.Value ?? _config.DeleteSafetyThresholdPercent * 100) / 100.0;
        _config.DeleteSafetyMinAbsoluteDeletes = (int)(MinDeletesBox.Value ?? _config.DeleteSafetyMinAbsoluteDeletes);
        _config.QuarantineRetentionDays = (int)(QuarantineDaysBox.Value ?? _config.QuarantineRetentionDays);
        ExclusionPreset mask = ExclusionPreset.None;
        foreach (var (p, cb) in _checks) if (cb.IsChecked == true) mask |= p;
        _config.DefaultExclusionPresets = mask;

        try
        {
            var reply = await App.Ipc.RequestAsync(Commands.SaveConfig, _config);
            var ack = IpcFraming.DeserializePayload<AckPayload>(reply);
            if (ack?.Ok == true) await Dialogs.InfoAsync("Settings saved.");
            else                  await Dialogs.ErrorAsync("Save failed: " + (ack?.Message ?? ""));
        }
        catch (Exception ex) { await Dialogs.ErrorAsync("Save failed: " + ex.Message); }
    }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await LoadAsync();
}

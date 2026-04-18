using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Stowaway.Core.Configuration;
using Stowaway.Core.Ipc;
using Stowaway.Core.Sync;

namespace Stowaway.App.Views;

public partial class FoldersPage : Page
{
    private StowawayConfig? _config;
    public ObservableCollection<FolderRow> Rows { get; } = new();

    public FoldersPage()
    {
        InitializeComponent();
        FoldersGrid.ItemsSource = Rows;
        Loaded += async (_, _) => await LoadAsync();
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
            Rows.Clear();
            foreach (var f in cfg.Folders)
                Rows.Add(FolderRow.From(f));
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync("Failed to load config: " + ex.Message);
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Pick a folder to back up" };
        if (dlg.ShowDialog() == true && _config is not null)
        {
            var name = System.IO.Path.GetFileName(dlg.FolderName.TrimEnd('\\')) ?? "Folder";
            var folder = new SyncFolder
            {
                Name = name,
                LocalPath = dlg.FolderName,
                NasRelativePath = name, // default to folder name; user can edit in-place
                Enabled = true,
                ExclusionPresets = _config.DefaultExclusionPresets,
            };
            Rows.Add(FolderRow.From(folder));
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (FoldersGrid.SelectedItem is FolderRow r) Rows.Remove(r);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_config is null) return;
        _config.Folders = Rows.Select(r => r.ToModel()).ToList();
        try
        {
            var reply = await App.Ipc.RequestAsync(Commands.SaveConfig, _config);
            var ack = IpcFraming.DeserializePayload<AckPayload>(reply);
            if (ack?.Ok == true)
                await Dialogs.InfoAsync("Folder list saved.");
            else
                await Dialogs.ErrorAsync("Save failed: " + (ack?.Message ?? "unknown"));
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync("Save failed: " + ex.Message);
        }
    }

    // Row wrapper with change notification so the grid stays live.
    public sealed class FolderRow : INotifyPropertyChanged
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        private bool _enabled = true;
        private string _name = "";
        private string _localPath = "";
        private string _nasRelativePath = "";
        private bool _mirrorDeletes;
        private ExclusionPreset _exclusionPresets = ExclusionPreset.DeveloperDefaults;
        public List<string> ExcludeGlobs { get; set; } = new();

        public bool Enabled { get => _enabled; set { _enabled = value; Raise(); } }
        public string Name { get => _name; set { _name = value; Raise(); } }
        public string LocalPath { get => _localPath; set { _localPath = value; Raise(); } }
        public string NasRelativePath { get => _nasRelativePath; set { _nasRelativePath = value; Raise(); } }
        public bool MirrorDeletes { get => _mirrorDeletes; set { _mirrorDeletes = value; Raise(); } }
        public ExclusionPreset ExclusionPresets
        {
            get => _exclusionPresets;
            set { _exclusionPresets = value; Raise(); Raise(nameof(ExclusionSummary)); }
        }
        public string ExclusionSummary
        {
            get
            {
                var names = new List<string>();
                foreach (ExclusionPreset v in Enum.GetValues(typeof(ExclusionPreset)))
                    if (v != ExclusionPreset.None && v != ExclusionPreset.DeveloperDefaults
                        && (_exclusionPresets & v) != 0) names.Add(v.ToString());
                return names.Count == 0 ? "—" : string.Join(", ", names);
            }
        }

        public static FolderRow From(SyncFolder f) => new()
        {
            Id = f.Id, Enabled = f.Enabled, Name = f.Name,
            LocalPath = f.LocalPath, NasRelativePath = f.NasRelativePath,
            MirrorDeletes = f.MirrorDeletes,
            ExclusionPresets = f.ExclusionPresets, ExcludeGlobs = f.ExcludeGlobs ?? new(),
        };

        public SyncFolder ToModel() => new()
        {
            Id = Id, Enabled = Enabled, Name = Name,
            LocalPath = LocalPath, NasRelativePath = NasRelativePath,
            MirrorDeletes = MirrorDeletes,
            ExclusionPresets = ExclusionPresets, ExcludeGlobs = ExcludeGlobs,
        };

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise([CallerMemberName] string? n = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}

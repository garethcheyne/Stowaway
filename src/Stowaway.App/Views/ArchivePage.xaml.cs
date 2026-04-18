using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Stowaway.Core.Ipc;

namespace Stowaway.App.Views;

public partial class ArchivePage : Page
{
    public ArchivePage() { InitializeComponent(); }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Pick a folder to archive" };
        if (dlg.ShowDialog() == true) PathBox.Text = dlg.FolderName;
    }

    private async void Archive_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(PathBox.Text))
        {
            ResultText.Text = "Pick a folder first.";
            return;
        }
        var useBin = UseRecycleCheck.IsChecked == true;
        var ok = await Dialogs.ConfirmAsync(
            $"Archive '{PathBox.Text}'?\n\nStowaway will verify every file is on the NAS before "
            + (useBin ? "moving files to the Recycle Bin." : "PERMANENTLY deleting files."),
            useBin ? "Confirm archive" : "Permanent delete",
            primary: useBin ? "Archive" : "Delete permanently",
            secondary: "Cancel");
        if (!ok) return;

        ArchiveBtn.IsEnabled = false;
        ResultText.Text = "Verifying and archiving…";
        try
        {
            var reply = await App.Ipc.RequestAsync(Commands.ArchiveFolder,
                new ArchiveRequestPayload { LocalPath = PathBox.Text, UseRecycleBin = useBin },
                TimeSpan.FromMinutes(30));
            var r = IpcFraming.DeserializePayload<ArchiveResultPayload>(reply);
            if (r is null) { ResultText.Text = "Invalid response from service."; return; }
            if (r.Success)
                ResultText.Text = $"Archived. Verified {r.FilesVerified} files. "
                    + $"Removed {r.FilesRemoved} files / {HumanBytes(r.BytesRemoved)} from '{r.LocalPath}'.";
            else
                ResultText.Text = "Archive aborted: " + (r.Error ?? "unknown reason");
        }
        catch (Exception ex)
        {
            ResultText.Text = "Failed: " + ex.Message;
        }
        finally
        {
            ArchiveBtn.IsEnabled = true;
        }
    }

    private static string HumanBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double val = bytes; int i = 0;
        while (val >= 1024 && i < units.Length - 1) { val /= 1024; i++; }
        return $"{val:0.##} {units[i]}";
    }
}

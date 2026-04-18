using System.Threading.Tasks;
using System.Windows;
using Wpfui = Wpf.Ui.Controls;

namespace Stowaway.App;

/// <summary>
/// Thin wrapper around <see cref="Wpfui.MessageBox"/> so the rest of the app can show
/// Fluent-styled dialogs with a one-liner, and so the default theming matches the host window.
/// </summary>
internal static class Dialogs
{
    public static Task InfoAsync(string message, string title = "Stowaway")
        => ShowAsync(title, message, "OK", null);

    public static Task ErrorAsync(string message, string title = "Stowaway")
        => ShowAsync(title, message, "OK", null);

    /// <summary>Returns true when the user clicks the primary ("Yes"/"OK") button.</summary>
    public static async Task<bool> ConfirmAsync(string message, string title = "Confirm",
                                                string primary = "OK", string secondary = "Cancel")
    {
        var result = await ShowAsync(title, message, primary, secondary);
        return result == Wpfui.MessageBoxResult.Primary;
    }

    private static async Task<Wpfui.MessageBoxResult> ShowAsync(string title, string message,
                                                                string primary, string? secondary)
    {
        var mb = new Wpfui.MessageBox
        {
            Title = title,
            Content = message,
            PrimaryButtonText = primary,
            IsPrimaryButtonEnabled = true,
            CloseButtonText = secondary ?? "Close",
            MaxWidth = 520,
        };
        var owner = Application.Current?.MainWindow;
        if (owner is { IsVisible: true }) mb.Owner = owner;
        return await mb.ShowDialogAsync();
    }
}

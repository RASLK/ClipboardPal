using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Services;

namespace ClipboardPal;

/// <summary>Requests a local password for a single protection or decryption operation.</summary>
internal partial class PasswordPromptWindow : Window
{
    private readonly Func<string, string> _translate;
    private readonly bool _confirm;

    /// <summary>Configures password fields and localized labels for the requested operation.</summary>
    /// <param name="translate">Function that resolves a prompt label from its localization key</param>
    /// <param name="confirm">Whether a second entry must match before the password is accepted</param>
    private PasswordPromptWindow(Func<string, string> translate, bool confirm)
    {
        InitializeComponent();
        _translate = translate;
        _confirm = confirm;
        Title = translate(confirm ? "password.create" : "password.open");
        PasswordHint.Text = translate(confirm ? "password.createHint" : "password.openHint");
        PasswordLabel.Text = translate("password.label");
        ConfirmationLabel.Text = translate("password.confirmation");
        ConfirmationFields.IsVisible = confirm;
        PasswordInput.MaxLength = ConfirmationInput.MaxLength = PasswordProtection.MaxPasswordLength;
        AutomationProperties.SetLabeledBy(PasswordInput, PasswordLabel);
        AutomationProperties.SetLabeledBy(ConfirmationInput, ConfirmationLabel);
        ConfirmButton.Content = translate("password.continue");
        CancelButton.Content = translate("dialog.cancel");
    }

    /// <summary>Returns the confirmed password or null when the user dismisses the prompt.</summary>
    /// <param name="owner">Owner of the modal password prompt</param>
    /// <param name="loc">Localization service for the prompt labels</param>
    /// <param name="confirm">Whether a second entry must match before the password is accepted</param>
    /// <param name="cancellationToken">Cancellation token for the operation that owns the prompt</param>
    /// <returns>Accepted password, or null if the user dismisses the prompt</returns>
    public static Task<string?> RequestAsync(Window owner, ILocalizationService loc, bool confirm,
        CancellationToken cancellationToken = default) =>
        RequestAsync(
            owner: owner,
            translate: key => loc[key],
            confirm: confirm,
            cancellationToken: cancellationToken);

    /// <summary>Supports a view model that exposes the localization binding instead of the service.</summary>
    /// <param name="owner">Owner of the modal password prompt</param>
    /// <param name="loc">View-model localization binding used for the prompt labels</param>
    /// <param name="confirm">Whether a second entry must match before the password is accepted</param>
    /// <param name="cancellationToken">Cancellation token for the operation that owns the prompt</param>
    /// <returns>Accepted password, or null if the user dismisses the prompt</returns>
    internal static Task<string?> RequestAsync(Window owner, LocView loc, bool confirm, CancellationToken cancellationToken) =>
        RequestAsync(
            owner: owner,
            translate: key => loc[key],
            confirm: confirm,
            cancellationToken: cancellationToken);

    /// <summary>Closes the prompt through the owner dispatcher when its operation is cancelled.</summary>
    /// <param name="owner">Owner of the modal password prompt</param>
    /// <param name="translate">Function that resolves a prompt label from its localization key</param>
    /// <param name="confirm">Whether a second entry must match before the password is accepted</param>
    /// <param name="cancellationToken">Cancellation token for the operation that owns the prompt</param>
    /// <returns>Accepted password, or null if the user dismisses the prompt</returns>
    private static async Task<string?> RequestAsync(Window owner, Func<string, string> translate, bool confirm,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var dialog = new PasswordPromptWindow(translate, confirm);
        using var registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (dialog.IsVisible)
            {
                dialog.Close();
            }
        }));
        var result = await dialog.ShowDialog<string?>(owner);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Moves keyboard focus directly to the password field.</summary>
    /// <param name="e">Window opening notification</param>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        PasswordInput.Focus();
    }

    /// <summary>Accepts a valid password only after any required confirmation matches exactly.</summary>
    /// <param name="sender">Control that submits the entered password for validation</param>
    /// <param name="e">Routed click event</param>
    private void Confirm_Click(object? sender, RoutedEventArgs e)
    {
        var password = PasswordInput.Text;
        if (password is null || !PasswordProtection.IsValidPassword(password))
        {
            PasswordError.Text = _translate("password.invalid");
            PasswordError.IsVisible = true;
            PasswordInput.Focus();
            return;
        }
        if (_confirm && !string.Equals(password, ConfirmationInput.Text, StringComparison.Ordinal))
        {
            PasswordError.Text = _translate("password.mismatch");
            PasswordError.IsVisible = true;
            ConfirmationInput.Focus();
            return;
        }
        Close(password);
    }

    /// <summary>Dismisses the prompt without returning a password.</summary>
    /// <param name="sender">Control that dismisses the password prompt</param>
    /// <param name="e">Routed click event</param>
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Releases both field values when the prompt closes.</summary>
    /// <param name="e">Window closure notification</param>
    protected override void OnClosed(EventArgs e)
    {
        PasswordInput.Clear();
        ConfirmationInput.Clear();
        base.OnClosed(e);
    }
}

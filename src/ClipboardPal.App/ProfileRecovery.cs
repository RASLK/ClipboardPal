using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Platform;

namespace ClipboardPal;

/// <summary>A minimal desktop with no history, capture, input hooks or permission prompts.</summary>
internal sealed class ProfileRecovery
{
    private readonly ILocalizationService _text;
    private readonly Action _quit;
    private Window? _notice;

    /// <summary>Uses the OS language because a damaged profile cannot supply a trusted preference.</summary>
    internal ProfileRecovery(ILocalizationService text, Action quit)
    {
        _text = text;
        _quit = quit;
        _text.SetLanguage(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
        {
            "ru" => UiLanguage.Russian,
            "de" => UiLanguage.German,
            "fr" => UiLanguage.French,
            "zh" => UiLanguage.Chinese,
            "ja" => UiLanguage.Japanese,
            _ => UiLanguage.English
        });
    }

    /// <summary>Replaces all commands that depend on the missing profile, including destructive menu actions.</summary>
    internal void Attach(TrayIcon icon)
    {
        var explain = new NativeMenuItem { Header = _text["settings.unavailable"] };
        explain.Click += (_, _) => Dispatcher.UIThread.Post(() => Handle(DesktopCommand.Settings));
        var quit = new NativeMenuItem { Header = _text["tray.exit"] };
        quit.Click += (_, _) => Dispatcher.UIThread.Post(_quit);
        icon.Menu = new NativeMenu { Items = { explain, new NativeMenuItemSeparator(), quit } };
        icon.ToolTipText = "ClipboardPal · " + _text["settings.unavailable"];
        icon.IsVisible = true;
    }

    /// <summary>Only a deliberate request to see the panel or settings may foreground a notice.</summary>
    internal ActivationReply Handle(DesktopCommand command)
    {
        if (command is DesktopCommand.Panel or DesktopCommand.Settings)
        {
            _notice ??= CreateNotice();
            if (_notice.WindowState == WindowState.Minimized)
            {
                _notice.WindowState = WindowState.Normal;
            }
            if (!_notice.IsVisible)
            {
                _notice.Show();
            }
            _notice.Activate();
        }
        return new(ActivationResult.ProfileUnavailable);
    }

    /// <summary>Offers an exit path without silently resetting the file or revealing its location.</summary>
    private Window CreateNotice()
    {
        var exit = new Button { Content = _text["tray.exit"], HorizontalAlignment = HorizontalAlignment.Right };
        var window = new Window
        {
            Title = "ClipboardPal",
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            CanResize = false,
            Width = 430,
            SizeToContent = SizeToContent.Height,
            Content = new StackPanel
            {
                Margin = new Thickness(24),
                Spacing = 16,
                Children =
                {
                    new TextBlock { Text = _text["settings.unavailable"], FontSize = 19,
                        FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = _text["settings.unavailable.help"], TextWrapping = TextWrapping.Wrap },
                    exit
                }
            }
        };
        exit.Click += (_, _) => window.Close();
        window.Opened += (_, _) => exit.Focus();
        window.Closed += (_, _) =>
        {
            _notice = null;
            _quit();
        };
        return window;
    }
}

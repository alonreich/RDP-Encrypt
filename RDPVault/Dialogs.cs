using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Threading;

namespace RDPVault;

public static class Dialogs
{
    private static readonly IBrush Bg = UiPalette.Get("BgBrush");
    private static readonly IBrush Text = UiPalette.Get("TextBrush");
    private static readonly IBrush Dim = UiPalette.Get("DimTextBrush");
    private static readonly IBrush DangerText = UiPalette.Get("ErrorTextBrush");
    private static readonly IBrush Ok = UiPalette.Get("OkBrush");
    private static readonly IBrush Warn = UiPalette.Get("WarnBrush");

    private static Window Shell(string title, double width, double height)
    {
        var w = new Window
        {
            Title = title,
            Width = width,
            MinWidth = Math.Min(380, width),
            MaxWidth = Math.Max(720, width * 1.5),
            MinHeight = Math.Min(160, height),
            MaxHeight = 850,
            SizeToContent = SizeToContent.Height,
            CanResize = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Bg,
            Foreground = Text,
            FontFamily = new FontFamily("Inter, Arial"),
            ShowInTaskbar = false
        };
        w.AddHandler(InputElement.PointerPressedEvent, (_, _) => SessionManager.Current.Touch(),
                     Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(InputElement.KeyDownEvent, (_, _) => SessionManager.Current.Touch(),
                     Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        return w;
    }

    private static Grid CreateDialogContent(Control scrollableBody, Control bottomActionRow)
    {
        var root = new Grid
        {
            Margin = new Avalonia.Thickness(24),
            RowDefinitions = new RowDefinitions("*,Auto")
        };

        var scroller = new ScrollViewer
        {
            Content = scrollableBody,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 580
        };

        Grid.SetRow(scroller, 0);
        Grid.SetRow(bottomActionRow, 1);
        bottomActionRow.Margin = new Avalonia.Thickness(0, 16, 0, 0);

        root.Children.Add(scroller);
        root.Children.Add(bottomActionRow);
        return root;
    }

    private static TextBlock Live(TextBlock block, bool assertive)
    {
        Avalonia.Automation.AutomationProperties.SetLiveSetting(block,
            assertive ? Avalonia.Automation.AutomationLiveSetting.Assertive : Avalonia.Automation.AutomationLiveSetting.Polite);
        return block;
    }

    private static TextBlock Label(string text, double size = 13, IBrush? brush = null, bool bold = false)
        => new()
        {
            Text = text,
            FontSize = size,
            Foreground = brush ?? Text,
            FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
            TextWrapping = TextWrapping.Wrap
        };

    private static Button Btn(string text, bool accent = false, bool danger = false)
    {
        var b = new Button { Content = text, Padding = new Avalonia.Thickness(16, 8) };
        if (danger) b.Classes.Add("Danger");
        else if (accent) b.Classes.Add("Accent");
        return b;
    }

    private static TextBox Field(string watermark, bool password = false)
    {
        var box = new TextBox
        {
            Watermark = watermark,
            PasswordChar = password ? '•' : '\0'
        };
        Avalonia.Automation.AutomationProperties.SetName(box, watermark);
        return box;
    }

    private static StackPanel Labeled(string caption, TextBox box)
    {
        Avalonia.Automation.AutomationProperties.SetName(box, caption);
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(Label(caption, 12, Dim));
        panel.Children.Add(box);
        return panel;
    }


    public static Task<bool> ConfirmAsync(Window owner, string title, string message,
                                          string confirmText = "Continue", bool danger = false,
                                          string? typeToConfirm = null)
    {
        var w = Shell(title, 460, typeToConfirm == null ? 230 : 290);
        var confirm = Btn(confirmText, accent: !danger, danger: danger);
        var cancel = Btn("Cancel");
        var typed = Field(typeToConfirm ?? "");


        confirm.IsDefault = typeToConfirm == null && !danger;
        cancel.IsCancel = true;
        cancel.IsDefault = danger && typeToConfirm == null;
        confirm.IsEnabled = typeToConfirm == null;
        w.Opened += (_, _) =>
        {
            if (typeToConfirm != null) typed.Focus();
            else if (danger) cancel.Focus();
            else confirm.Focus();
        };
        if (typeToConfirm != null)
        {
            typed.TextChanged += (_, _) =>
            {
                bool matches = string.Equals(typed.Text?.Trim(), typeToConfirm, StringComparison.OrdinalIgnoreCase);
                confirm.IsEnabled = matches;
                confirm.IsDefault = matches;
            };
        }

        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(Label(title, 17, danger ? DangerText : Text, bold: true));
        body.Children.Add(Label(message, 13, Dim));
        if (typeToConfirm != null) body.Children.Add(Labeled($"Type {typeToConfirm} to confirm", typed));

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10
        };
        row.Children.Add(cancel);
        row.Children.Add(confirm);
        w.Content = CreateDialogContent(body, row);

        confirm.Click += (_, _) => w.Close(true);
        cancel.Click += (_, _) => w.Close(false);
        return w.ShowDialog<bool>(owner);
    }

    public static async Task<int> ChooseAsync(Window owner, string title, string message, string[] choices,
                                        int defaultIndex = 0, int dangerIndex = -1)
    {
        var w = Shell(title, 480, 230);
        var cancel = Btn("Cancel");
        cancel.IsCancel = true;
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10
        };
        row.Children.Add(cancel);
        Button? first = null;
        for (int i = 0; i < choices.Length; i++)
        {
            int index = i;
            var b = Btn(choices[i], accent: i == defaultIndex, danger: i == dangerIndex);
            b.IsDefault = i == defaultIndex;
            b.Click += (_, _) => w.Close((int?)index);
            row.Children.Add(b);
            if (i == defaultIndex) first = b;
        }
        cancel.Click += (_, _) => w.Close((int?)-1);
        w.Opened += (_, _) => (first ?? cancel).Focus();

        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(Label(title, 17, Text, bold: true));
        body.Children.Add(Label(message, 13, Dim));
        w.Content = CreateDialogContent(body, row);
        return await w.ShowDialog<int?>(owner) ?? -1;
    }

    public static Task MessageAsync(Window owner, string title, string message, bool isError = false)
    {
        var w = Shell(title, 460, 240);
        var close = Btn("OK", accent: true);
        close.IsDefault = true;
        close.IsCancel = true;
        var body = new StackPanel { Spacing = 14 };
        body.Children.Add(Label(title, 17, isError ? DangerText : Text, bold: true));
        body.Children.Add(Label(message, 13, Dim));
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { close }
        };
        w.Content = CreateDialogContent(body, row);
        close.Click += (_, _) => w.Close(true);
        return w.ShowDialog<bool>(owner);
    }


    public static Task<string?> CreateVaultAsync(Window owner)
    {
        var w = Shell("Create your vault", 470, 420);
        var pw1 = Field("Master password", password: true);
        var pw2 = Field("Type it again", password: true);
        var strength = Live(Label("", 12, Dim), assertive: false);
        var error = Live(Label("", 12, DangerText), assertive: true);
        var create = Btn("Create vault", accent: true);
        var cancel = Btn("Cancel");
        create.IsEnabled = false;
        create.IsDefault = true;
        cancel.IsCancel = true;

        void Validate()
        {
            string a = pw1.Text ?? "", b = pw2.Text ?? "";
            strength.Text = a.Length == 0 ? "" : $"Strength: {Describe(a)}";
            strength.Foreground = a.Length >= 14 ? Ok : a.Length >= 10 ? Warn : Dim;

            if (a.Length > 0 && a.Length < 10) { error.Text = "Use at least 10 characters."; create.IsEnabled = false; return; }
            if (b.Length > 0 && a != b) { error.Text = "The two passwords do not match."; create.IsEnabled = false; return; }
            error.Text = "";
            create.IsEnabled = a.Length >= 10 && a == b;
        }

        pw1.TextChanged += (_, _) => Validate();
        pw2.TextChanged += (_, _) => Validate();
        pw1.KeyDown += (_, e) => { if (e.Key == Key.Enter) pw2.Focus(); };
        pw2.KeyDown += (_, e) => { if (e.Key == Key.Enter && create.IsEnabled) w.Close(pw1.Text); };
        w.Opened += (_, _) => pw1.Focus();

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Label("Create your vault", 18, Text, bold: true));
        body.Children.Add(Label(
            "This password encrypts everything in the vault. Nobody - including this app - can read or reset it. " +
            "If you lose it, your only other way in is the Recovery Code shown on the next screen.",
            12, Dim));
        body.Children.Add(Labeled("Master password", pw1));
        body.Children.Add(Labeled("Confirm master password", pw2));
        body.Children.Add(strength);
        body.Children.Add(error);

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10
        };
        row.Children.Add(cancel);
        row.Children.Add(create);
        w.Content = CreateDialogContent(body, row);

        create.Click += (_, _) => w.Close(pw1.Text);
        cancel.Click += (_, _) => w.Close(null);
        return w.ShowDialog<string?>(owner);
    }

    private static string Describe(string pw)
    {
        int score = 0;
        if (pw.Length >= 10) score++;
        if (pw.Length >= 14) score++;
        if (pw.Length >= 20) score++;
        bool letters = false, digits = false, other = false;
        foreach (char c in pw)
        {
            if (char.IsLetter(c)) letters = true;
            else if (char.IsDigit(c)) digits = true;
            else other = true;
        }
        if (letters && digits) score++;
        if (other) score++;
        return score switch
        {
            <= 1 => "weak",
            2 or 3 => "reasonable",
            4 => "strong",
            _ => "very strong"
        };
    }


    public static Task<bool> ShowRecoveryCodeAsync(Window owner, string code, bool mustAcknowledge = true)
    {
        var w = Shell("Your Recovery Code", 560, 430);
        var done = Btn("I have saved it", accent: true);
        done.IsEnabled = !mustAcknowledge;

        bool acknowledged = !mustAcknowledge;
        w.Closing += (_, e) => { if (!acknowledged && SessionManager.Current.IsUnlocked) e.Cancel = true; };

        var codeBox = new TextBox
        {
            Text = code,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas, Courier New, monospace"),
            FontSize = 16,
            Foreground = Ok,
            Padding = new Avalonia.Thickness(12),
            MinHeight = 80
        };

        var ack = new CheckBox
        {
            Content = "I have written this code down or saved it somewhere safe",
            Foreground = Text,
            IsVisible = mustAcknowledge
        };
        ack.IsCheckedChanged += (_, _) =>
        {
            acknowledged = ack.IsChecked == true;
            done.IsEnabled = acknowledged;
        };

        var status = Live(Label("", 12, Dim), assertive: false);
        var copy = Btn("Copy for 60 seconds");

        DispatcherTimer? clipTimer = null;

        async Task ClearClipboardAsync()
        {
            clipTimer?.Stop();
            clipTimer = null;
            try
            {
                var clip = TopLevel.GetTopLevel(owner)?.Clipboard ?? TopLevel.GetTopLevel(w)?.Clipboard;
                if (clip != null)
                {
                    string? current = await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clip);
                    if (current != null && RecoveryCode.Normalize(current) == RecoveryCode.Normalize(code))
                        await clip.SetTextAsync("");
                }
            }
            catch { }
        }

        copy.Click += async (_, _) =>
        {
            try
            {
                var clip = TopLevel.GetTopLevel(w)?.Clipboard ?? TopLevel.GetTopLevel(owner)?.Clipboard;
                if (clip == null) { status.Text = "Could not access the clipboard."; return; }
                await clip.SetTextAsync(code);
                status.Text = "Copied. The clipboard is cleared again in 60 seconds - paste it somewhere safe now. " +
                              "Windows clipboard history (Win+V) may still hold a copy.";

                clipTimer?.Stop();
                clipTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
                clipTimer.Tick += async (_, _) =>
                {
                    await ClearClipboardAsync();
                    status.Text = "The clipboard has been cleared.";
                };
                clipTimer.Start();
            }
            catch { status.Text = "Could not access the clipboard."; }
        };

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Label("Your Recovery Code", 18, Text, bold: true));
        body.Children.Add(Label(
            "This is the only other way into your vault if you forget the master password. " +
            "Write it on paper and keep it somewhere safe. It is not stored anywhere you can read it again - " +
            "you can only replace it with a new one.",
            12, Dim));
        body.Children.Add(codeBox);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        tools.Children.Add(copy);
        body.Children.Add(tools);
        body.Children.Add(status);
        body.Children.Add(ack);

        done.IsDefault = true;

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { done }
        };
        w.Content = CreateDialogContent(body, row);

        done.Click += (_, _) => { acknowledged = true; w.Close(true); };
        return w.ShowDialog<bool>(owner);
    }

    public static Task<string?> AskRecoveryCodeAsync(Window owner)
    {
        var w = Shell("Unlock with a Recovery Code", 520, 300);
        var box = Field("XXXX-XXXX-XXXX-XXXX-...");
        box.FontFamily = new FontFamily("Consolas, Courier New, monospace");
        var hint = Label("", 12, Dim);
        var unlock = Btn("Unlock", accent: true);
        var cancel = Btn("Cancel");
        unlock.IsEnabled = false;
        unlock.IsDefault = true;
        cancel.IsCancel = true;

        box.TextChanged += (_, _) =>
        {
            string norm = RecoveryCode.Normalize(box.Text ?? "");
            bool ok = RecoveryCode.LooksWellFormed(box.Text ?? "");
            unlock.IsEnabled = ok;
            hint.Text = norm.Length == 0 ? "" : $"{norm.Length} of 52 characters";
            hint.Foreground = ok ? Ok : Dim;
        };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter && unlock.IsEnabled) w.Close(box.Text); };
        w.Opened += (_, _) => box.Focus();

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Label("Unlock with a Recovery Code", 17, Text, bold: true));
        body.Children.Add(Label(
            "Type the code exactly as printed. Dashes, spaces and upper/lower case do not matter.",
            12, Dim));
        body.Children.Add(Labeled("Recovery Code", box));
        body.Children.Add(hint);

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10
        };
        row.Children.Add(cancel);
        row.Children.Add(unlock);
        w.Content = CreateDialogContent(body, row);

        unlock.Click += (_, _) => w.Close(box.Text);
        cancel.Click += (_, _) => w.Close(null);
        return w.ShowDialog<string?>(owner);
    }


    public static Task<string?> AskPasswordAsync(Window owner, string title, string message, string caption, string okText)
    {
        var w = Shell(title, 480, 260);
        var box = Field(caption, password: true);
        var ok = Btn(okText, accent: true);
        var cancel = Btn("Cancel");
        ok.IsEnabled = false;
        ok.IsDefault = true;
        cancel.IsCancel = true;
        box.TextChanged += (_, _) => ok.IsEnabled = !string.IsNullOrEmpty(box.Text);
        w.Opened += (_, _) => box.Focus();

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Label(title, 17, Text, bold: true));
        body.Children.Add(Label(message, 12, Dim));
        body.Children.Add(Labeled(caption, box));

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10
        };
        row.Children.Add(cancel);
        row.Children.Add(ok);
        w.Content = CreateDialogContent(body, row);

        ok.Click += (_, _) => w.Close(box.Text);
        cancel.Click += (_, _) => w.Close(null);
        return w.ShowDialog<string?>(owner);
    }

    public static Task<(string Old, string New)?> ChangePasswordAsync(Window owner, bool requireOldPassword = true,
                                                                     Func<string?, string, Task<string?>>? apply = null)
    {
        var w = Shell("Change master password", 470, requireOldPassword ? 400 : 360);
        var oldPw = Field("Current master password", password: true);
        oldPw.IsVisible = requireOldPassword;
        var new1 = Field("New master password", password: true);
        var new2 = Field("Type the new one again", password: true);
        var error = Live(Label("", 12, DangerText), assertive: true);
        var save = Btn("Change password", accent: true);
        var cancel = Btn("Cancel");
        save.IsEnabled = false;
        save.IsDefault = true;
        cancel.IsCancel = true;

        void Validate()
        {
            string o = oldPw.Text ?? "", a = new1.Text ?? "", b = new2.Text ?? "";
            if (a.Length > 0 && a.Length < 10) { error.Text = "Use at least 10 characters."; save.IsEnabled = false; return; }
            if (b.Length > 0 && a != b) { error.Text = "The two new passwords do not match."; save.IsEnabled = false; return; }
            error.Text = "";
            save.IsEnabled = (!requireOldPassword || o.Length > 0) && a.Length >= 10 && a == b;
        }

        oldPw.TextChanged += (_, _) => Validate();
        new1.TextChanged += (_, _) => Validate();
        new2.TextChanged += (_, _) => Validate();
        bool applying = false;
        w.Closing += (_, e) => { if (applying) e.Cancel = true; };

        async Task SubmitAsync()
        {
            if (!save.IsEnabled || applying) return;
            string oldText = oldPw.Text ?? "", newText = new1.Text ?? "";
            if (apply == null) { w.Close(((string, string)?)(oldText, newText)); return; }

            applying = true;
            save.IsEnabled = false;
            cancel.IsEnabled = false;
            error.Text = "";
            string? failure;
            try { failure = await apply(requireOldPassword ? oldText : null, newText); }
            finally
            {
                applying = false;
                cancel.IsEnabled = true;
            }
            if (failure == null) { w.Close(((string, string)?)(oldText, newText)); return; }

            Validate();
            error.Text = failure;
            if (requireOldPassword) { oldPw.Focus(); oldPw.SelectAll(); }
            else new1.Focus();
        }

        oldPw.KeyDown += (_, e) => { if (e.Key == Key.Enter) new1.Focus(); };
        new1.KeyDown += (_, e) => { if (e.Key == Key.Enter) new2.Focus(); };
        new2.KeyDown += (_, e) => { if (e.Key == Key.Enter) _ = SubmitAsync(); };
        w.Opened += (_, _) => { if (requireOldPassword) oldPw.Focus(); else new1.Focus(); };

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Label("Change master password", 17, Text, bold: true));
        body.Children.Add(Label(
            requireOldPassword
                ? "Every Windows Hello quick unlock will be switched off and must be set up again on each PC. " +
                  "Your Recovery Code keeps working."
                : "You unlocked this vault with your Recovery Code, so the old master password is not needed. " +
                  "Every Windows Hello quick unlock will be switched off and must be set up again on each PC. " +
                  "Your Recovery Code keeps working.",
            12, Dim));
        var oldPanel = Labeled("Current master password", oldPw);
        oldPanel.IsVisible = requireOldPassword;
        body.Children.Add(oldPanel);
        body.Children.Add(Labeled("New master password", new1));
        body.Children.Add(Labeled("Confirm new master password", new2));
        body.Children.Add(error);

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10
        };
        row.Children.Add(cancel);
        row.Children.Add(save);
        w.Content = CreateDialogContent(body, row);

        save.Click += (_, _) => _ = SubmitAsync();

        cancel.Click += (_, _) => w.Close(null);
        return w.ShowDialog<(string Old, string New)?>(owner);
    }
}

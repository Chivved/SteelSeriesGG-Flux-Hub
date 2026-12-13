using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Flux;

public partial class MainWindow : Window
{
    readonly Hub _hub;
    AppSettingsForm? _form;
    bool _detailOpen;
    bool _toTray;   // set by minimize-to-tray so OnClosing goes to the tray whatever CloseToTray says

    static MainWindow()
    {
        // Enter in any text box commits it (bindings use LostFocus so typing "50" isn't clamped at "5").
        EventManager.RegisterClassHandler(typeof(TextBox), KeyDownEvent, new KeyEventHandler((s, e) =>
        {
            if (e.Key != Key.Enter || s is not TextBox tb) return;
            tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            tb.SelectAll();
        }));
    }

    public MainWindow(Hub hub)
    {
        _hub = hub;
        InitializeComponent();
        DataContext = hub;
        hub.Ticked += OnHubTicked;
        Closed += (_, _) => hub.Ticked -= OnHubTicked; // the hub outlives this window
        Activated += (_, _) => _hub.Scan();           // also covers reopening from the tray
        StateChanged += OnStateChanged;
        UpdatePin();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && PromptOverlay.Visibility == Visibility.Visible) { HidePrompt(); e.Handled = true; }
            else if (e.Key == Key.Enter && PromptOverlay.Visibility == Visibility.Visible && Keyboard.FocusedElement == PromptBox) { PromptOk_Click(this, e); e.Handled = true; }
            else if (e.Key == Key.Escape && _detailOpen && _form?.ShowEditor == true && _form.Editor!.ClearSelection()) e.Handled = true;
            else if (e.Key == Key.Escape && DeleteOverlay.Visibility == Visibility.Visible) { HideDelete(); e.Handled = true; }
            else if (e.Key == Key.Escape && ConfirmOverlay.Visibility == Visibility.Visible) { HideConfirm(); e.Handled = true; }
            else if (e.Key == Key.Escape && _detailOpen) { Back_Click(this, e); e.Handled = true; }
        };
        MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.XButton1 && _detailOpen) Back_Click(this, e); };
    }

    void OnHubTicked()
    {
        // The app was updated or rebuilt while its page is open: show the new settings in place.
        if (_form?.ReloadIfChanged() == true) HookEditor();
    }

    // ---- restarting under the user (update, rebuild): come back to the same place ----

    internal ResumeState CaptureState() => new(IsVisible, _detailOpen ? _form?.App.Name : null,
        WindowState == WindowState.Maximized, _detailOpen ? _form?.SelectedGroup?.Name : null, DateTime.UtcNow);

    internal void RestoreState(ResumeState r)
    {
        if (r.Maximized) WindowState = WindowState.Maximized;
        if (r.App is { } name && _hub.Apps.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) is { } app)
        {
            OpenDetail(app);
            if (r.Tab is { } tab) _form?.SelectGroupNamed(tab);
        }
    }

    // ---- window chrome ----

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        int dark = 1, round = 2, border = 0x00352A2A; // COLORREF 0x00BBGGRR = #2A2A35
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));  // DWMWA_WINDOW_CORNER_PREFERENCE = round
        DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int)); // DWMWA_BORDER_COLOR
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    void OnStateChanged(object? sender, EventArgs e)
    {
        Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
        MaxButton.ToolTip = WindowState == WindowState.Maximized ? "Restore" : "Maximize";
        if (_form != null && WindowState != WindowState.Minimized) _form.IsMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Minimized && _hub.Settings.MinimizeToTray) { _toTray = true; Close(); }
    }

    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Pin_Click(object sender, RoutedEventArgs e)
    {
        _hub.Settings.AlwaysOnTop = !_hub.Settings.AlwaysOnTop;
        _hub.Settings.Save();
        UpdatePin();
    }

    void UpdatePin()
    {
        bool on = _hub.Settings.AlwaysOnTop;
        Topmost = on;
        PinButton.Content = on ? "" : ""; // PinnedFill / Pin
        PinButton.ToolTip = on ? "Kept on top (click to unpin)" : "Keep on top";
        if (on) PinButton.Foreground = (Brush)FindResource("AccentHover");
        else PinButton.ClearValue(ForegroundProperty);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        var app = (App)Application.Current;
        if (app.IsExiting) { base.OnClosing(e); return; }
        CommitFocusedTextBox();
        _form?.Flush();
        if (_detailOpen && _form?.IsDirty == true && !_form.AutoApply)
        {
            // Closing destroys the page: ask about unsaved changes first (same prompt as Back).
            e.Cancel = true;
            _toTray = false;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            ShowConfirm();
            return;
        }
        if (_toTray || _hub.Settings.CloseToTray)
        {
            _form?.Close(); // the window goes: stop the key editor's preview
            app.ShowTrayHintOnce();
            base.OnClosing(e);   // really close: App frees the window and builds a new one on ShowMain
            return;
        }
        e.Cancel = true;
        app.ExitHub();
    }

    // ---- navigation ----

    void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (AppsView == null || HubSettingsView == null) return; // during InitializeComponent
        bool apps = AppsTab.IsChecked == true;
        AppsView.Visibility = apps ? Visibility.Visible : Visibility.Collapsed;
        HubSettingsView.Visibility = apps ? Visibility.Collapsed : Visibility.Visible;
        if (!apps) _hub.Options.RaiseAll(); // registry may have changed elsewhere
        Fade(apps ? AppsView : HubSettingsView);
    }

    static void Fade(UIElement el) =>
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));

    void AppCard_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is HubApp app) OpenDetail(app);
    }

    void OpenDetail(HubApp app)
    {
        _form?.Close();
        _form = new AppSettingsForm(app, _hub.Settings.AutoApplySettings);
        _form.Load();
        HookEditor();
        _form.IsMaximized = WindowState == WindowState.Maximized;
        DetailPage.DataContext = _form;
        DetailScroll.ScrollToTop();
        _detailOpen = true;
        Slide(DetailPage, HomePage, forward: true);
    }

    /// <summary>The key editor's Loop button is remembered in Flux's settings.</summary>
    void HookEditor()
    {
        if (_form?.Editor is { } editor)
        {
            // The preview's Loop button is remembered in Flux's settings.
            editor.Loop = _hub.Settings.PreviewLoop;
            editor.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(KeyEditor.Loop) || _hub.Settings.PreviewLoop == editor.Loop) return;
                _hub.Settings.PreviewLoop = editor.Loop;
                _hub.Settings.Save();
            };
        }
    }

    async void CheckAppUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_form?.App is { } app) await _hub.CheckForUpdateAsync(app);
    }

    async void CheckFluxUpdate_Click(object sender, RoutedEventArgs e) => await _hub.Options.CheckForFluxUpdateAsync();

    void Back_Click(object sender, RoutedEventArgs e)
    {
        if (!_detailOpen) return;
        CommitFocusedTextBox();
        _form?.Flush();
        if (_form?.IsDirty == true && !_form.AutoApply) { ShowConfirm(); return; }
        GoHome();
    }

    void GoHome()
    {
        _detailOpen = false;
        _form?.Close(); // stops the key editor's preview
        Keyboard.ClearFocus();
        Slide(HomePage, DetailPage, forward: false);
    }

    /// <summary>Slide/fade between the two pages inside this window.</summary>
    static void Slide(FrameworkElement show, FrameworkElement hide, bool forward)
    {
        double dir = forward ? 1 : -1;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(220);

        show.Visibility = Visibility.Visible;
        show.IsHitTestVisible = true;
        ((TranslateTransform)show.RenderTransform).BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(36 * dir, 0, duration) { EasingFunction = ease });
        show.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });

        hide.IsHitTestVisible = false;
        ((TranslateTransform)hide.RenderTransform).BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, -36 * dir, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) => { if (!hide.IsHitTestVisible) hide.Visibility = Visibility.Collapsed; };
        hide.BeginAnimation(OpacityProperty, fade);
    }

    void ShowConfirm()
    {
        ConfirmOverlay.Visibility = Visibility.Visible;
        Fade(ConfirmOverlay);
    }

    void HideConfirm() => ConfirmOverlay.Visibility = Visibility.Collapsed;

    void ConfirmDiscard_Click(object sender, RoutedEventArgs e) { HideConfirm(); _form?.Discard(); GoHome(); }
    void ConfirmCancel_Click(object sender, RoutedEventArgs e) => HideConfirm();
    void ConfirmApply_Click(object sender, RoutedEventArgs e)
    {
        HideConfirm();
        if (_form?.Apply() != false) GoHome();
    }

    // ---- app detail actions ----

    void Apply_Click(object sender, RoutedEventArgs e)
    {
        CommitFocusedTextBox();
        _form?.Apply();
    }

    void ResetDefaults_Click(object sender, RoutedEventArgs e)
    {
        if (_form is not { } form) return;
        ShowPrompt($"Reset {form.App.DisplayName} to its defaults?",
            "Every setting on every tab goes back to its default, including the effect and each key's own look. Saved presets are kept.",
            null, "Reset", true, _ =>
            {
                form.ResetToDefaults();
                return null;
            });
    }

    async void Restart_Click(object sender, RoutedEventArgs e)
    {
        if (_form != null) await _hub.RestartAppAsync(_form.App);
    }

    /// <summary>Settings › Uninstall: deletes Flux and every app, after the user types DELETE.</summary>
    void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        var names = string.Join(", ", _hub.Apps.Select(a => a.DisplayName));
        ShowPrompt("Delete Flux and all its apps?",
            "This permanently deletes:\n" +
            $"• every app in {_hub.AppsFolder}{(names.Length > 0 ? $" ({names})" : "")}, with their settings, presets and logs\n" +
            "• Flux itself, its settings, its shortcuts and Start with Windows\n" +
            "Each app is also removed from SteelSeries GG. This can't be undone.\n\nType DELETE to confirm.",
            "", "Delete everything", true, text =>
            {
                if (text.Trim() != "DELETE") return "Type DELETE (in capitals) to confirm.";
                _ = UninstallAsync();
                return null;
            });
    }

    async System.Threading.Tasks.Task UninstallAsync()
    {
        IsEnabled = false;
        var errors = await _hub.UninstallAppsAsync();
        if (errors.Count > 0)
        {
            IsEnabled = true;
            Notify("Some things couldn't be deleted", string.Join("\n", errors) + "\n\nClose anything using those files and try again.");
            return;
        }
        _hub.DeleteFluxAfterExit();
        ((App)Application.Current).ExitHub(resume: false);
    }

    void DeleteApp_Click(object sender, RoutedEventArgs e)
    {
        if (_form == null || _form.App.IsBusy) return;
        DeleteTitle.Text = $"Delete {_form.App.DisplayName}?";
        DeletePath.Text = _form.App.FolderDir;
        DeleteOverlay.Visibility = Visibility.Visible;
        Fade(DeleteOverlay);
        DeleteCancelButton.Focus(); // Enter right away cancels rather than deletes
    }

    void HideDelete() => DeleteOverlay.Visibility = Visibility.Collapsed;
    void DeleteCancel_Click(object sender, RoutedEventArgs e) => HideDelete();

    async void ConfirmDelete_Click(object sender, RoutedEventArgs e)
    {
        HideDelete();
        if (_form == null) return;
        var form = _form;
        form.Discard(); // the settings go with the app; don't ask about unsaved changes
        if (await _hub.DeleteAppAsync(form.App) != null) return; // failed: stay here, the status shows why
        if (_form == form && _detailOpen) { GoHome(); _form = null; }
    }

    void OpenAppFolder_Click(object sender, RoutedEventArgs e) { if (_form != null) OpenFolder(_form.App.Dir); }
    void OpenAppLog_Click(object sender, RoutedEventArgs e) { if (_form != null) OpenFile(_form.App.LogPath); }
    void OpenAppConfig_Click(object sender, RoutedEventArgs e) { if (_form != null) OpenFile(_form.App.ConfigPath); }

    static void CommitFocusedTextBox()
    {
        if (Keyboard.FocusedElement is TextBox tb) tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }

    // ---- key editor: presets and the small prompt ----

    Func<string, string?>? _promptOk;

    /// <summary>
    /// Shows the in-window prompt. With <paramref name="input"/> it asks for text (prefilled). <paramref name="ok"/>
    /// gets the text and returns an error to show, or null to close.
    /// </summary>
    void ShowPrompt(string title, string text, string? input, string okText, bool danger, Func<string, string?> ok)
    {
        PromptTitle.Text = title;
        PromptText.Text = text;
        PromptText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PromptBox.Visibility = input != null ? Visibility.Visible : Visibility.Collapsed;
        PromptBox.Text = input ?? "";
        PromptError.Visibility = Visibility.Collapsed;
        PromptOkButton.Content = okText;
        PromptOkButton.Style = (Style)FindResource(danger ? "DangerButton" : "AccentButton");
        _promptOk = ok;
        PromptOverlay.Visibility = Visibility.Visible;
        Fade(PromptOverlay);
        Dispatcher.BeginInvoke(() =>
        {
            if (input != null) { PromptBox.Focus(); PromptBox.SelectAll(); }
            else PromptCancelButton.Focus();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    void HidePrompt() { PromptOverlay.Visibility = Visibility.Collapsed; _promptOk = null; }
    void PromptCancel_Click(object sender, RoutedEventArgs e) => HidePrompt();

    void PromptOk_Click(object sender, RoutedEventArgs e)
    {
        var ok = _promptOk;
        if (ok == null) { HidePrompt(); return; }
        string? error = ok(PromptBox.Text);
        if (error == null) { if (_promptOk == ok) HidePrompt(); return; }
        PromptError.Text = error;
        PromptError.Visibility = Visibility.Visible;
    }

    KeyEditor? Editor => _form?.Editor;

    void PresetMenu_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is not { } ed || sender is not Button button || button.ContextMenu is not { } menu) return;
        // Rename and Delete are for your own presets only.
        foreach (var item in menu.Items.OfType<MenuItem>()) if (item.Tag as string == "custom") item.IsEnabled = ed.CurrentIsCustom;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // ---- normal page: "unsaved custom layout" bar ----

    void WarnCancel_Click(object sender, RoutedEventArgs e) => Editor?.WarnCancel();
    void WarnContinue_Click(object sender, RoutedEventArgs e) => Editor?.WarnContinue();
    void ExtraKeyboard_Click(object sender, RoutedEventArgs e) => Editor?.UseKeyboardExtra();
    void KeySettingsKeyboard_Click(object sender, RoutedEventArgs e) => Editor?.UseKeyboardSettings();

    void WarnSave_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is not { } ed) return;
        ShowPrompt("Save custom layout", "Saves your layout as it was before this change, keys included. Then the change goes ahead.", "", "Save", false, name =>
        {
            name = name.Trim();
            if (name.Length == 0) return "Type a name.";
            if (ed.IsCustomName(name)) return "A preset with this name already exists. Pick another.";
            ed.WarnSave(name);
            return null;
        });
    }

    /// <summary>Asks for a name, then saves; a saved preset of that name is overwritten only after asking.</summary>
    void AskSave(string prefill)
    {
        if (Editor is not { } ed) return;
        ShowPrompt("Save preset", "Saves the whole keyboard: its effect, settings and every key's own effect.", prefill, "Save", false, name =>
        {
            name = name.Trim();
            if (name.Length == 0) return "Type a name.";
            if (ed.IsCustomName(name))
            {
                ShowPrompt($"Replace \"{name}\"?", "A preset with this name already exists. Saving replaces it.", null, "Replace", true, _ =>
                {
                    ed.SavePreset(name);
                    return null;
                });
                return null;
            }
            ed.SavePreset(name);
            return null;
        });
    }

    void EditorSave_Click(object sender, RoutedEventArgs e) => AskSave(Editor?.CurrentCustomName ?? "");
    void PresetSaveNew_Click(object sender, RoutedEventArgs e) => AskSave("");

    void PresetRename_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is not { CurrentIsCustom: true } ed) return;
        string old = ed.CurrentCustomName;
        ShowPrompt("Rename preset", "", old, "Rename", false, name =>
        {
            name = name.Trim();
            if (name.Length == 0) return "Type a name.";
            if (ed.IsCustomName(name) && !string.Equals(name, old, StringComparison.OrdinalIgnoreCase)) return "Another preset already has this name.";
            ed.RenamePreset(old, name);
            return null;
        });
    }

    void PresetDelete_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is not { CurrentIsCustom: true } ed) return;
        string name = ed.CurrentCustomName;
        ShowPrompt($"Delete \"{name}\"?", "The preset is removed. The keyboard keeps showing what it shows now.", null, "Delete", true, _ =>
        {
            ed.DeletePreset(name);
            return null;
        });
    }

    /// <summary>The small prompt as a plain notice: one message, OK closes it.</summary>
    void Notify(string title, string text) => ShowPrompt(title, text, null, "OK", false, _ => null);

    /// <summary>Saves the loaded preset as a .fluxpreset file to send to someone.</summary>
    void PresetShare_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is not { CurrentIsCustom: true } ed || _form is not { } form) return;
        string name = ed.CurrentCustomName;
        if (ed.ExportPreset(name) is not { } json) return;
        string safe = string.Concat(name.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Share preset", FileName = $"{form.App.DisplayName} - {safe}.fluxpreset",
            Filter = "Flux preset (*.fluxpreset)|*.fluxpreset", AddExtension = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            System.IO.File.WriteAllText(dlg.FileName, json);
            Notify("Preset saved", $"Send {System.IO.Path.GetFileName(dlg.FileName)} to share \"{name}\". They add it with ⋯ › Import preset.");
        }
        catch (Exception ex) { Notify("Couldn't save the preset", ex.Message); }
    }

    /// <summary>Adds a preset from a .fluxpreset file and loads it.</summary>
    void PresetImport_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is not { } ed) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import preset", Filter = "Flux preset (*.fluxpreset)|*.fluxpreset|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var info = new System.IO.FileInfo(dlg.FileName);
            if (info.Length > 2_000_000) throw new InvalidOperationException("That file is too big to be a preset.");
            string name = ed.ImportPreset(System.IO.File.ReadAllText(dlg.FileName));
            Notify("Preset imported", $"Added \"{name}\" to your presets and loaded it.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        {
            Notify("Couldn't import the preset", ex.Message);
        }
    }

    void EditorReset_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is not { } ed) return;
        if (!ed.CanReset) return;
        ShowPrompt("Undo your changes?", ed.ResetDescription,
            null, "Undo changes", true, _ =>
            {
                ed.Reset();
                return null;
            });
    }

    // ---- home actions ----

    void Reload_Click(object sender, RoutedEventArgs e)
    {
        _hub.Scan();
        foreach (var app in _hub.Apps) app.Refresh();
    }

    async void CheckApps_Click(object sender, RoutedEventArgs e)
    {
        _hub.MoreAppsNote = "Checking…";
        var note = await _hub.FindAppsAsync();
        _hub.MoreAppsNote = note.Length > 0 ? note : "";
    }

    void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose the folder that holds your apps (each in <name>\\app\\)",
            InitialDirectory = Directory.Exists(_hub.AppsFolder) ? _hub.AppsFolder : null,
        };
        if (dlg.ShowDialog(this) == true) _hub.SetAppsFolder(dlg.FolderName);
    }

    void ResetFolder_Click(object sender, RoutedEventArgs e) => _hub.SetAppsFolder(null);
    void OpenAppsFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(_hub.AppsFolder);
    void OpenHubLog_Click(object sender, RoutedEventArgs e) => OpenFile(Log.FilePath);
    void Exit_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).ExitHub();

    static void OpenFolder(string path)
    {
        if (!Directory.Exists(path)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false })?.Dispose();
    }

    static void OpenFile(string path)
    {
        if (!File.Exists(path)) return;
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception) // no app associated with .json / .txt
        {
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = false })?.Dispose();
        }
    }
}

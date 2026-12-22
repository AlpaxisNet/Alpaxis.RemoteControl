using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RemoteControl.Core;
using RemoteControl.Ui.Common;

namespace RemoteControl.Ui.Scripts;

/// <summary>
/// The window in which the user makes keybind profiles for the script editor. A profile inherits the keys of a built-in editor; every
/// command is listed with its keys, which can be taken away, pressed anew or picked from any of the editors. Every change is saved at
/// once (<c>scriptkeyprofiles</c>), so open script editors that use the profile follow it.
/// </summary>
internal sealed partial class KeybindProfilesWindow : RcWindow
{
    private readonly AppServices? _services;
    private IReadOnlyList<KeybindProfile> _profiles = [];
    private string? _selected;
    private bool _loading;

    /// <summary>For the XAML previewer only.</summary>
    public KeybindProfilesWindow() : this(null)
    {
    }

    /// <summary>Creates the window; it opens with the profile in use.</summary>
    /// <param name="services">The application services.</param>
    public KeybindProfilesWindow(AppServices? services) : base(services)
    {
        InitializeComponent();
        _services = services;
        if (services is null) return;
        foreach ((string id, string title) in ProfileEditing.Bases) BaseBox.Items.Add(new ComboBoxItem { Content = title, Tag = id });
        var addFrom = new MenuFlyout();
        foreach ((string id, string title) in ProfileEditing.Bases.Where(item => Keymap.All.TryGetValue(item.Id, out Keymap? map) && map.Bindings.Any()))
        {
            var item = new MenuItem { Header = title, Tag = id };
            item.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => AddFrom(id), "keybinds add from");
            addFrom.Items.Add(item);
        }
        AddFromButton.Flyout = addFrom;
        ToolTip.SetTip(AddFromButton, "Adds the keys of an editor that do nothing in this profile yet");
        ProfileBox.SelectionChanged += UiSafe.Handler<SelectionChangedEventArgs>((_, _) =>
        {
            if (_loading || ProfileBox.SelectedItem is not ComboBoxItem { Tag: string name }) return;
            _selected = name;
            Say(string.Empty);
            Refresh();
        }, "keybinds profile");
        BaseBox.SelectionChanged += UiSafe.Handler<SelectionChangedEventArgs>((_, _) =>
        {
            if (!_loading && Profile is { } profile && BaseBox.SelectedItem is ComboBoxItem { Tag: string id }) Change(profile with { Base = id }, string.Empty);
        }, "keybinds base");
        UseBox.IsCheckedChanged += UiSafe.Handler<RoutedEventArgs>((_, _) => Use(UseBox.IsChecked == true), "keybinds use");
        SearchBox.TextChanged += UiSafe.Handler<TextChangedEventArgs>((_, _) => ShowRows(), "keybinds search");
        NewButton.Click += UiSafe.AsyncHandler<RoutedEventArgs>((_, _) => CreateAsync(), "keybinds new");
        FirstButton.Click += UiSafe.AsyncHandler<RoutedEventArgs>((_, _) => CreateAsync(), "keybinds first");
        RenameButton.Click += UiSafe.AsyncHandler<RoutedEventArgs>((_, _) => RenameAsync(), "keybinds rename");
        DeleteButton.Click += UiSafe.AsyncHandler<RoutedEventArgs>((_, _) => DeleteAsync(), "keybinds delete");
        ResetButton.Click += UiSafe.AsyncHandler<RoutedEventArgs>((_, _) => ResetAsync(), "keybinds reset");
        CopyButton.Click += UiSafe.AsyncHandler<RoutedEventArgs>((_, _) => CopyAsync(), "keybinds copy");
        ImportButton.Click += UiSafe.AsyncHandler<RoutedEventArgs>((_, _) => ImportAsync(), "keybinds import");
        CloseButton.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => Close(), "keybinds close");
        Listen<OptionsChangedEventArgs>(h => services.Options.Changed += h, h => services.Options.Changed -= h, (_, e) =>
        {
            if (!ReferenceEquals(e.Source, this) && e.Contains(OptionKeys.ScriptKeyProfiles, OptionKeys.ScriptKeymap, OptionKeys.ScriptKeybinds)) Refresh();
        }, "keybinds options");
        _selected = KeybindProfiles.Chosen(Options)?.Name;
        Refresh();
    }

    /// <summary>The profile being shown, or null when there is none.</summary>
    internal KeybindProfile? Profile => _profiles.FirstOrDefault(profile => profile.Name == _selected);

    private RcOptions Options => _services!.Options.Current;

    // ---- showing ---------------------------------------------------------------------------------------------------------

    private void Refresh()
    {
        _profiles = KeybindProfiles.Parse(Options.ScriptKeyProfiles);
        if (Profile is null) _selected = _profiles.FirstOrDefault()?.Name;
        KeybindProfile? profile = Profile;
        _loading = true;
        try
        {
            ProfileBox.Items.Clear();
            foreach (KeybindProfile item in _profiles) ProfileBox.Items.Add(new ComboBoxItem { Content = item.Name, Tag = item.Name });
            ProfileBox.SelectedIndex = profile is null ? -1 : _profiles.ToList().IndexOf(profile);
            BaseBox.SelectedItem = BaseBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag! == profile?.Base);
            UseBox.IsChecked = profile is not null && Options.ScriptKeybinds && Options.ScriptKeymap == profile.OptionValue;
        }
        finally
        {
            _loading = false;
        }
        bool any = profile is not null;
        ProfileBox.IsEnabled = RenameButton.IsEnabled = DeleteButton.IsEnabled = CopyButton.IsEnabled = any;
        ProfilePanel.IsVisible = any;
        EmptyPanel.IsVisible = !any;
        ResetButton.IsEnabled = profile is { Keys.Count: > 0 };
        ModesText.IsVisible = profile?.Base == Keymap.Neovim;
        ShowRows();
    }

    private void ShowRows()
    {
        Rows.Children.Clear();
        if (Profile is not { } profile) return;
        ILookup<EditorCommand, string> keys = Keymap.FromProfile(profile).Bindings.ToLookup(binding => binding.Command, binding => binding.Keys);
        string search = (SearchBox.Text ?? string.Empty).Trim();
        string? group = null;
        foreach (EditorCommandInfo info in EditorCommands.All)
        {
            if (search.Length > 0 && !info.Title.Contains(search, StringComparison.OrdinalIgnoreCase) && !keys[info.Command].Any(key => key.Contains(search, StringComparison.OrdinalIgnoreCase))) continue;
            if (info.Group != group) Rows.Children.Add(new TextBlock { Text = group = info.Group, Classes = { "group" } });
            Rows.Children.Add(Row(profile, info, keys[info.Command].ToArray()));
        }
        if (Rows.Children.Count == 0) Rows.Children.Add(new TextBlock { Text = "No command or key has \"" + search + "\".", Margin = new Thickness(0, 10, 0, 0) });
    }

    private Grid Row(KeybindProfile profile, EditorCommandInfo info, string[] keys)
    {
        var chips = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (string key in keys) chips.Children.Add(Chip(profile, info, key));
        var add = new Button { Name = "Add" + info.Command, Content = "+", Classes = { "small" }, Flyout = Choices(info, keys) };
        ToolTip.SetTip(add, "Add a key");
        AutomationProperties.SetName(add, "Add a key: " + info.Title);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("230,*,Auto"), ColumnSpacing = 8, MinHeight = 28 };
        var title = new TextBlock { Text = info.Title, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(chips, 1);
        Grid.SetColumn(add, 2);
        row.Children.AddRange([title, chips, add]);
        return row;
    }

    private Border Chip(KeybindProfile profile, EditorCommandInfo info, string keys)
    {
        bool own = profile.Keys.Any(change => change.Value.Length > 0 && ProfileEditing.Normalize(change.Key) == keys);
        var remove = new Button { Content = "×", Classes = { "small", "remove" }, Tag = keys };
        AutomationProperties.SetName(remove, "Remove " + keys + ": " + info.Title);
        remove.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => Remove(keys), "keybinds remove");
        var chip = new Border { Classes = { "key" }, Tag = keys, Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = keys, VerticalAlignment = VerticalAlignment.Center }, remove } } };
        chip.Classes.Set("own", own);
        ToolTip.SetTip(chip, own ? "Added by you" : "From " + ProfileEditing.TitleOf(profile.Base));
        return chip;
    }

    // Press a key, or take one that an editor has for the command.
    private MenuFlyout Choices(EditorCommandInfo info, string[] present)
    {
        var menu = new MenuFlyout();
        var press = new MenuItem { Header = "Press a key..." };
        press.Click += UiSafe.AsyncHandler<RoutedEventArgs>((_, _) => PressAsync(info.Command), "keybinds press");
        menu.Items.Add(press);
        bool separated = false;
        foreach ((string id, string title) in ProfileEditing.Bases)
        {
            if (!Keymap.All.TryGetValue(id, out Keymap? map)) continue;
            foreach ((string keys, _) in map.Bindings.Where(binding => binding.Command == info.Command && !present.Contains(binding.Keys)))
            {
                if (!separated) menu.Items.Add(new Separator());
                separated = true;
                var item = new MenuItem { Header = title + ":  " + keys, Tag = id + " " + keys };
                item.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => Bind(keys, info.Command), "keybinds pick");
                menu.Items.Add(item);
            }
        }
        return menu;
    }

    private void Say(string text) => StatusText.Text = text;

    // ---- changing --------------------------------------------------------------------------------------------------------

    /// <summary>Gives keys to a command, and says from which command they were taken.</summary>
    /// <param name="keys">The keys.</param>
    /// <param name="command">The command.</param>
    internal void Bind(string keys, EditorCommand command)
    {
        if (Profile is not { } profile) return;
        Change(ProfileEditing.Bind(profile, keys, command), Describe(ProfileEditing.Replaced(profile, keys, command)) is { Length: > 0 } replaced ? "Replaced " + replaced + "." : string.Empty);
    }

    /// <summary>Takes keys from their command.</summary>
    /// <param name="keys">The keys.</param>
    internal void Remove(string keys)
    {
        if (Profile is not { } profile) return;
        KeybindProfile next = ProfileEditing.Unbind(profile, keys);
        // Without the user's own binding, the one of the inherited keymap is there again.
        Change(next, Keymap.FromProfile(next).Bindings.FirstOrDefault(binding => binding.Keys == keys) is { Keys: not null } inherited
            ? keys + " is \"" + EditorCommands.Title(inherited.Command) + "\" again, as in " + ProfileEditing.TitleOf(next.Base) + "." : string.Empty);
    }

    /// <summary>Adds the keys of an editor that do nothing yet.</summary>
    /// <param name="id">The editor.</param>
    internal void AddFrom(string id)
    {
        if (Profile is not { } profile) return;
        (KeybindProfile next, int added) = ProfileEditing.AddFrom(profile, id);
        Change(next, added == 0 ? "Every key of " + ProfileEditing.TitleOf(id) + " is used already." : "Added " + added + (added == 1 ? " key" : " keys") + " of " + ProfileEditing.TitleOf(id) + "; keys that were used already stay as they are.");
    }

    /// <summary>The bindings in a sentence, for example <c>Alt+Up (Move lines up)</c>.</summary>
    /// <param name="bindings">The bindings.</param>
    /// <returns>The text.</returns>
    internal static string Describe(IReadOnlyList<(string Keys, EditorCommand Command)> bindings) =>
        string.Join(", ", bindings.Take(3).Select(binding => binding.Keys + " (" + EditorCommands.Title(binding.Command) + ")")) + (bindings.Count > 3 ? " and " + (bindings.Count - 3) + " more" : string.Empty);

    private void Change(KeybindProfile changed, string message)
    {
        Save(profiles => profiles.Select(profile => profile.Name == changed.Name ? changed : profile));
        Say(message);
        Refresh();
    }

    // The list is read again from the options each time, so that a window of another session does not lose what it changed.
    private void Save(Func<IReadOnlyList<KeybindProfile>, IEnumerable<KeybindProfile>> change, Func<RcOptions, RcOptions>? also = null) =>
        _services!.Options.Update(options =>
        {
            RcOptions next = options with { ScriptKeyProfiles = KeybindProfiles.Write(change(KeybindProfiles.Parse(options.ScriptKeyProfiles)).ToArray()) };
            return also is null ? next : also(next);
        }, this);

    private void Use(bool use)
    {
        if (_loading || Profile is not { } profile) return;
        _services!.Options.Update(options => use ? options with { ScriptKeybinds = true, ScriptKeymap = profile.OptionValue } : options with { ScriptKeybinds = false }, this);
        Say(use ? string.Empty : "The script editor has only its usual keys now.");
    }

    private async Task PressAsync(EditorCommand command)
    {
        if (Profile is not { } profile) return;
        string? keys = await KeyCaptureDialog.AskAsync(this, _services, profile, command).ConfigureAwait(true);
        if (keys is not null && !IsClosed) Bind(keys, command);
    }

    private async Task CreateAsync()
    {
        KeybindProfile? created = await NewProfileDialog.AskAsync(this, _services, _profiles, Options.ScriptKeymap).ConfigureAwait(true);
        if (created is not null && !IsClosed) Add(created);
    }

    private async Task CopyAsync()
    {
        if (Profile is not { } profile) return;
        bool copied = await ClipboardHelper.SetTextAsync(this, ProfileSharing.Export(profile)).ConfigureAwait(true);
        if (!IsClosed) Say(copied ? "\"" + profile.Name + "\" was copied as text. Paste it in a chat; the others add it with \"Import...\"." : "The clipboard could not be written.");
    }

    private async Task ImportAsync()
    {
        KeybindProfile? imported = await ImportProfileDialog.AskAsync(this, _services, _profiles).ConfigureAwait(true);
        if (imported is not null && !IsClosed) Add(imported);
    }

    // Whoever makes or takes a profile wants to use it: it is chosen at once, and the box says so.
    private void Add(KeybindProfile profile)
    {
        Save(profiles => profiles.Append(profile), options => options with { ScriptKeybinds = true, ScriptKeymap = profile.OptionValue });
        _selected = profile.Name;
        SearchBox.Text = string.Empty;
        Say("\"" + profile.Name + "\" is ready and in use. Every change is saved at once.");
        Refresh();
    }

    private async Task RenameAsync()
    {
        if (Profile is not { } profile) return;
        string? answer = await Dialogs.PromptAsync("Rename Profile", "Name:", profile.Name, this).ConfigureAwait(true);
        if (answer is null || IsClosed) return;
        string name = answer.Trim();
        if (name == profile.Name) return;
        if (KeybindProfiles.NameProblem(name, _profiles.Where(other => other.Name != profile.Name)) is { } problem)
        {
            Say(problem);
            return;
        }
        KeybindProfile renamed = profile with { Name = name };
        Save(profiles => profiles.Select(item => item.Name == profile.Name ? renamed : item),
            options => options.ScriptKeymap == profile.OptionValue ? options with { ScriptKeymap = renamed.OptionValue } : options);
        _selected = name;
        Say(string.Empty);
        Refresh();
    }

    private async Task DeleteAsync()
    {
        if (Profile is not { } profile) return;
        if (!await Dialogs.ConfirmAsync("Delete Profile", "Delete the keybind profile \"" + profile.Name + "\"?", this, "Delete").ConfigureAwait(true) || IsClosed) return;
        // The editor whose keys it inherited takes over where the profile was in use.
        Save(profiles => profiles.Where(item => item.Name != profile.Name), options => options.ScriptKeymap != profile.OptionValue ? options
            : Keymap.All.ContainsKey(profile.Base) ? options with { ScriptKeymap = profile.Base } : options with { ScriptKeybinds = false, ScriptKeymap = RcOptions.Defaults.ScriptKeymap });
        Say("\"" + profile.Name + "\" was deleted.");
        Refresh();
    }

    private async Task ResetAsync()
    {
        if (Profile is not { } profile) return;
        string what = profile.Base.Length == 0 ? "Remove every key of \"" + profile.Name + "\"?" : "Undo every change in \"" + profile.Name + "\"? It then has the keys of " + ProfileEditing.TitleOf(profile.Base) + ".";
        if (await Dialogs.ConfirmAsync("Undo Changes", what, this, "Undo changes").ConfigureAwait(true) && !IsClosed) Change(profile with { Keys = new Dictionary<string, string>() }, string.Empty);
    }
}

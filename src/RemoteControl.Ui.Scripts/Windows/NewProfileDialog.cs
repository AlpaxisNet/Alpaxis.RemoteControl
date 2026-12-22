using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RemoteControl.Core;
using RemoteControl.Ui.Common;

namespace RemoteControl.Ui.Scripts;

/// <summary>Asks for the name of a new keybind profile and what it starts with: the keys of a built-in editor, which it inherits, or a copy of another profile.</summary>
internal sealed class NewProfileDialog : RcWindow
{
    private readonly TaskCompletionSource<KeybindProfile?> _result = new();
    private readonly IReadOnlyList<KeybindProfile> _profiles;
    private readonly TextBox _name = new() { Name = "ProfileName", MaxLength = KeybindProfiles.MaximumNameLength };
    private readonly ComboBox _start = new() { Name = "ProfileStart", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _problem = new() { Name = "ProfileProblem", TextWrapping = TextWrapping.Wrap, IsVisible = false };

    /// <summary>For the XAML previewer only.</summary>
    public NewProfileDialog() : this(null, [], string.Empty)
    {
    }

    /// <summary>Creates the dialog.</summary>
    /// <param name="services">The application services.</param>
    /// <param name="profiles">The profiles there are.</param>
    /// <param name="keymap">The keymap in use (<c>scriptkeymap</c>), which is proposed as the start.</param>
    public NewProfileDialog(AppServices? services, IReadOnlyList<KeybindProfile> profiles, string keymap) : base(services)
    {
        _profiles = profiles;
        Title = "New Keybind Profile";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        foreach ((string id, string title) in ProfileEditing.Bases) _start.Items.Add(new ComboBoxItem { Content = title, Tag = new KeybindProfile(string.Empty, id, new Dictionary<string, string>()) });
        foreach (KeybindProfile profile in profiles) _start.Items.Add(new ComboBoxItem { Content = "A copy of \"" + profile.Name + "\"", Tag = profile });
        int current = ProfileEditing.Bases.Select(item => item.Id).ToList().IndexOf(keymap);
        _start.SelectedIndex = current > 0 ? current : 1;
        string name = "My keybinds";
        for (int number = 2; KeybindProfiles.NameProblem(name, profiles) is not null; number++) name = "My keybinds " + number;
        _name.Text = name;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), RowSpacing = 6, ColumnSpacing = 8 };
        var nameLabel = new TextBlock { Text = "Name:", VerticalAlignment = VerticalAlignment.Center };
        var startLabel = new TextBlock { Text = "Inherits the keys of:", VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_name, 1);
        Grid.SetRow(startLabel, 1);
        Grid.SetRow(_start, 1);
        Grid.SetColumn(_start, 1);
        grid.Children.AddRange([nameLabel, _name, startLabel, _start]);
        _problem[!TextBlock.ForegroundProperty] = _problem.GetResourceObservable("RcAlertBrush").ToBinding();
        var create = new Button { Name = "ProfileCreate", Content = "Create", MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true, Classes = { "accent" } };
        var cancel = new Button { Name = "ProfileCancel", Content = "Cancel", MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        create.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => Accept(), "new profile create");
        cancel.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => Finish(null), "new profile cancel");
        Content = new StackPanel
        {
            Margin = new Thickness(12),
            Spacing = 10,
            Children =
            {
                grid,
                _problem,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 6, Children = { cancel, create } },
            },
        };
        Opened += (_, _) =>
        {
            _name.Focus();
            _name.SelectAll();
        };
        Closed += (_, _) => _result.TrySetResult(null);
    }

    /// <summary>Shows the dialog and waits for the answer.</summary>
    /// <param name="owner">The owner window.</param>
    /// <param name="services">The application services.</param>
    /// <param name="profiles">The profiles there are.</param>
    /// <param name="keymap">The keymap in use.</param>
    /// <returns>The new profile, or null for Cancel.</returns>
    public static async Task<KeybindProfile?> AskAsync(Window owner, AppServices? services, IReadOnlyList<KeybindProfile> profiles, string keymap)
    {
        var dialog = new NewProfileDialog(services, profiles, keymap);
        if (owner.IsVisible) _ = dialog.ShowDialog(owner);
        else dialog.Show();
        return await dialog._result.Task.ConfigureAwait(true);
    }

    private void Accept()
    {
        string name = (_name.Text ?? string.Empty).Trim();
        _problem.Text = KeybindProfiles.NameProblem(name, _profiles);
        _problem.IsVisible = _problem.Text is not null;
        if (_problem.IsVisible || _start.SelectedItem is not ComboBoxItem { Tag: KeybindProfile start })
        {
            _name.Focus();
            return;
        }
        Finish(start with { Name = name });
    }

    private void Finish(KeybindProfile? profile)
    {
        _result.TrySetResult(profile);
        if (!IsClosed) Close();
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        Finish(null);
        e.Handled = true;
    }
}

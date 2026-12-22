using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RemoteControl.Core;
using RemoteControl.Ui.Common;

namespace RemoteControl.Ui.Scripts;

/// <summary>Takes a keybind profile somebody shared as text. It says what the text holds while it is pasted, and proposes a name that is still free.</summary>
internal sealed class ImportProfileDialog : RcWindow
{
    private readonly TaskCompletionSource<KeybindProfile?> _result = new();
    private readonly IReadOnlyList<KeybindProfile> _profiles;
    private readonly TextBox _text = new() { Name = "ImportText", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 140, VerticalContentAlignment = VerticalAlignment.Top, Watermark = "Paste the text of a keybind profile here" };
    private readonly TextBox _name = new() { Name = "ImportName", MaxLength = KeybindProfiles.MaximumNameLength, IsEnabled = false };
    private readonly TextBlock _found = new() { Name = "ImportFound", TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _problem = new() { Name = "ImportProblem", TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button _import = new() { Name = "ImportAccept", Content = "Import", MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true, IsEnabled = false, Classes = { "accent" } };
    private KeybindProfile? _read;

    /// <summary>For the XAML previewer only.</summary>
    public ImportProfileDialog() : this(null, [])
    {
    }

    /// <summary>Creates the dialog.</summary>
    /// <param name="services">The application services.</param>
    /// <param name="profiles">The profiles there are.</param>
    public ImportProfileDialog(AppServices? services, IReadOnlyList<KeybindProfile> profiles) : base(services)
    {
        _profiles = profiles;
        Title = "Import Keybind Profile";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var name = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        Grid.SetColumn(_name, 1);
        name.Children.AddRange([new TextBlock { Text = "Name:", VerticalAlignment = VerticalAlignment.Center }, _name]);
        _problem[!TextBlock.ForegroundProperty] = _problem.GetResourceObservable("RcAlertBrush").ToBinding();
        var cancel = new Button { Name = "ImportCancel", Content = "Cancel", MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        _text.TextChanged += UiSafe.Handler<TextChangedEventArgs>((_, _) => Read(), "import profile text");
        _name.TextChanged += UiSafe.Handler<TextChangedEventArgs>((_, _) => CheckName(), "import profile name");
        _import.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => Accept(), "import profile accept");
        cancel.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => Finish(null), "import profile cancel");
        Content = new StackPanel
        {
            Margin = new Thickness(12),
            Spacing = 10,
            Children =
            {
                _text,
                _found,
                _problem,
                name,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 6, Children = { cancel, _import } },
            },
        };
        Opened += (_, _) => UiSafe.Fire(async () =>
        {
            _text.Focus();
            // What was just copied is most likely what is to be imported; anything else on the clipboard stays there.
            string? copied = await ClipboardHelper.GetTextAsync(this).ConfigureAwait(true);
            if (!IsClosed && string.IsNullOrEmpty(_text.Text) && ProfileSharing.IsProfile(copied)) _text.Text = copied;
        }, "import profile open");
        Closed += (_, _) => _result.TrySetResult(null);
    }

    /// <summary>Shows the dialog and waits for the answer.</summary>
    /// <param name="owner">The owner window.</param>
    /// <param name="services">The application services.</param>
    /// <param name="profiles">The profiles there are.</param>
    /// <returns>The profile, or null for Cancel.</returns>
    public static async Task<KeybindProfile?> AskAsync(Window owner, AppServices? services, IReadOnlyList<KeybindProfile> profiles)
    {
        var dialog = new ImportProfileDialog(services, profiles);
        if (owner.IsVisible) _ = dialog.ShowDialog(owner);
        else dialog.Show();
        return await dialog._result.Task.ConfigureAwait(true);
    }

    private void Read()
    {
        ProfileImport import = ProfileSharing.Import(_text.Text);
        _read = import.Profile;
        _name.IsEnabled = _read is not null;
        if (_read is not { } profile)
        {
            _found.IsVisible = false;
            _name.Text = string.Empty;
            Problem(import.Message);
            return;
        }
        int own = profile.Keys.Count;
        _found.Text = (profile.Base.Length == 0 ? "Inherits nothing" : "Inherits the keys of " + ProfileEditing.TitleOf(profile.Base)) + ", with " + own + (own == 1 ? " change." : " changes.")
            + (import.Message.Length > 0 ? "\n" + import.Message : string.Empty);
        _found.IsVisible = true;
        string free = ProfileSharing.FreeName(profile.Name, _profiles);
        if (free != profile.Name) _found.Text += "\nYou have a profile \"" + profile.Name + "\" already; it stays as it is.";
        _name.Text = free;
        CheckName();
    }

    private void CheckName()
    {
        if (_read is not null) Problem(KeybindProfiles.NameProblem((_name.Text ?? string.Empty).Trim(), _profiles) ?? string.Empty);
    }

    private void Problem(string text)
    {
        _problem.Text = text;
        _problem.IsVisible = text.Length > 0;
        _import.IsEnabled = _read is not null && text.Length == 0;
    }

    private void Accept()
    {
        if (_read is { } profile && _import.IsEnabled) Finish(profile with { Name = (_name.Text ?? string.Empty).Trim() });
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

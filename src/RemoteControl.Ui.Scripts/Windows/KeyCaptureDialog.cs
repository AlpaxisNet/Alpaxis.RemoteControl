using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RemoteControl.Core;
using RemoteControl.Ui.Common;

namespace RemoteControl.Ui.Scripts;

/// <summary>
/// Asks for the keys of a command by pressing them: one stroke, or two one after the other. It says what the keys do in the profile
/// so far. Enter takes them, Escape cancels, Backspace starts again; these three do so only without Ctrl, Shift or Alt.
/// </summary>
internal sealed class KeyCaptureDialog : RcWindow
{
    private readonly TaskCompletionSource<string?> _result = new();
    private readonly KeybindProfile _profile;
    private readonly EditorCommand _command;
    private readonly List<KeyStroke> _strokes = [];
    private readonly TextBlock _keys = new() { Name = "CapturedKeys", FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _message = new() { Name = "CaptureMessage", TextWrapping = TextWrapping.Wrap, MinHeight = 36 };
    private readonly Button _use = new() { Name = "CaptureUse", Content = "Use", MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center, Focusable = false, Classes = { "accent" } };

    /// <summary>For the XAML previewer only.</summary>
    public KeyCaptureDialog() : this(null, new KeybindProfile(string.Empty, string.Empty, new Dictionary<string, string>()), EditorCommand.MoveLinesUp)
    {
    }

    /// <summary>Creates the dialog.</summary>
    /// <param name="services">The application services.</param>
    /// <param name="profile">The profile the keys are for.</param>
    /// <param name="command">The command that gets them.</param>
    public KeyCaptureDialog(AppServices? services, KeybindProfile profile, EditorCommand command) : base(services)
    {
        _profile = profile;
        _command = command;
        Title = "Press a Key";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Focusable = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var cancel = new Button { Name = "CaptureCancel", Content = "Cancel", MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center, Focusable = false };
        _use.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => Accept(), "capture use");
        cancel.Click += UiSafe.Handler<RoutedEventArgs>((_, _) => Finish(null), "capture cancel");
        Content = new StackPanel
        {
            Margin = new Thickness(12),
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Press the keys for \"" + EditorCommands.Title(command) + "\".", TextWrapping = TextWrapping.Wrap },
                _keys,
                _message,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 6, Children = { cancel, _use } },
            },
        };
        // Before anything in the window: a shortcut must not run while it is being given to a command.
        AddHandler(KeyDownEvent, UiSafe.Handler<KeyEventArgs>((_, e) => OnStroke(e), "capture key"), RoutingStrategies.Tunnel);
        Opened += (_, _) => Focus();
        Closed += (_, _) => _result.TrySetResult(null);
        Show(string.Empty);
    }

    /// <summary>The keys pressed so far.</summary>
    internal string Keys => string.Join(' ', _strokes);

    /// <summary>Shows the dialog and waits for the answer.</summary>
    /// <param name="owner">The owner window.</param>
    /// <param name="services">The application services.</param>
    /// <param name="profile">The profile.</param>
    /// <param name="command">The command.</param>
    /// <returns>The keys, or null for Cancel.</returns>
    public static async Task<string?> AskAsync(Window owner, AppServices? services, KeybindProfile profile, EditorCommand command)
    {
        var dialog = new KeyCaptureDialog(services, profile, command);
        if (owner.IsVisible) _ = dialog.ShowDialog(owner);
        else dialog.Show();
        return await dialog._result.Task.ConfigureAwait(true);
    }

    private void OnStroke(KeyEventArgs e)
    {
        if (KeyStroke.From(e) is not { } stroke) return;
        // The window can still be closed with the key of the system.
        if (stroke == new KeyStroke(KeyModifiers.Alt, "F4")) return;
        e.Handled = true;
        if (stroke.Modifiers == KeyModifiers.None)
        {
            switch (stroke.Name)
            {
                case "Enter": Accept(); return;
                case "Escape": Finish(null); return;
                case "Backspace":
                    _strokes.Clear();
                    Show(string.Empty);
                    return;
            }
        }
        if (!stroke.CanBind)
        {
            Show(stroke + " alone is needed for writing. Hold Ctrl or Alt with it, or use a function key.");
            return;
        }
        if (_strokes.Count == 2) _strokes.Clear();
        _strokes.Add(stroke);
        Show(string.Empty);
    }

    private void Show(string problem)
    {
        _keys.Text = _strokes.Count == 0 ? "..." : Keys;
        _use.IsEnabled = _strokes.Count > 0;
        if (problem.Length > 0 || _strokes.Count == 0)
        {
            _message.Text = problem.Length > 0 ? problem : "One key with Ctrl or Alt, a function key, or two such keys one after the other.";
            return;
        }
        string replaced = KeybindProfilesWindow.Describe(ProfileEditing.Replaced(_profile, Keys, _command));
        _message.Text = (replaced.Length > 0 ? "Replaces " + replaced + ". " : string.Empty)
            + (_strokes.Count == 1 ? "Enter to use it, or press a second key to make a pair." : "Enter to use them, Backspace to start again.");
    }

    private void Accept()
    {
        if (_strokes.Count > 0) Finish(Keys);
    }

    private void Finish(string? keys)
    {
        _result.TrySetResult(keys);
        if (!IsClosed) Close();
    }
}

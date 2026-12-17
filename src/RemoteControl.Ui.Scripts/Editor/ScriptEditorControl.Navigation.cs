using RemoteControl.Scripting;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;
using RemoteControl.Ui.Common;

namespace RemoteControl.Ui.Scripts;

// Go to definition (F12, Ctrl+click) and where a name is used (Shift+F12). A place in this script moves the caret here; a place in
// another script is raised as DefinitionRequested for the window to open. What finds nothing says why through
// NavigationStatusChanged, with the hover's words for a class that is missing or cannot be read.
public sealed partial class ScriptEditorControl
{
    /// <summary>The footer of the usages list: what was searched.</summary>
    internal const string UsagesFooterText = "Open scripts and classes read so far only.";

    private CancellationTokenSource? _usagesCancel;

    /// <summary>Whether the usages list is shown.</summary>
    internal bool IsUsagesOpen => _usages.IsOpen;

    /// <summary>The rows of the usages list, <c>script:line  text</c>.</summary>
    internal IReadOnlyList<string> UsageRows => _usages.Rows;

    /// <summary>The footer of the usages list.</summary>
    internal string UsagesFooter => _usages.Footer;

    /// <summary>The identifier at an offset, or the one that ends there; empty when there is none.</summary>
    /// <param name="offset">The offset.</param>
    /// <returns>The word.</returns>
    internal string WordAt(int offset)
    {
        string text = Text;
        int probe = Math.Clamp(offset, 0, text.Length);
        if ((probe >= text.Length || !Gs2Tokenizer.IsIdentifierPart(text[probe])) && probe > 0 && Gs2Tokenizer.IsIdentifierPart(text[probe - 1])) probe--;
        if (probe >= text.Length || !Gs2Tokenizer.IsIdentifierPart(text[probe])) return string.Empty;
        int start = probe;
        int end = probe;
        while (start > 0 && Gs2Tokenizer.IsIdentifierPart(text[start - 1]) && probe - start < 256) start--;
        while (end < text.Length && Gs2Tokenizer.IsIdentifierPart(text[end]) && end - probe < 256) end++;
        return text.Substring(start, end - start);
    }

    /// <summary>Goes to where the thing at an offset is declared (F12 and Ctrl+click); nothing when the option is off.</summary>
    /// <param name="offset">The offset.</param>
    /// <returns>Whether a definition was found.</returns>
    internal bool GoToDefinition(int offset)
    {
        if (!UseDefinition) return false;
        IntelligenceContext? context = ContextNow(explicitRequest: true);
        if (context is null)
        {
            Say("The script is still being analysed; try again in a moment.");
            return false;
        }
        DefinitionTarget? target = Navigation.Definition(context, offset);
        if (target is null)
        {
            // The script of a weapon or an NPC a finder returned is read from the server on this first request: the definition opens
            // by itself when it arrives, if the caret and the text are still where they were.
            if (ScriptBeingRead(context, offset) is { } reading)
            {
                _goToWhenRead = new PendingGoTo(offset, _editor.CaretOffset, _version);
                Say("Reading " + reading + " from the server; the definition opens when it arrives.");
                return false;
            }
            _goToWhenRead = null;
            Say(WhyNoDefinition(context, offset));
            return false;
        }
        _goToWhenRead = null;
        Say(string.Empty);
        if (target.Kind == DefinitionKind.ScriptSymbol && target.ScriptName.Length == 0)
        {
            Select(target.Offset, target.Length);
            _editor.TextArea.Focus();
        }
        else
        {
            DefinitionRequested?.Invoke(this, target);
        }
        return true;
    }

    /// <summary>Lists where the name at the caret is used (Shift+F12), in the background; nothing when the option is off.</summary>
    internal void ShowUsages()
    {
        if (!UseUsages) return;
        int caret = _editor.CaretOffset;
        string word = WordAt(caret);
        if (word.Length == 0)
        {
            Say("Put the caret on a name to list where it is used.");
            return;
        }
        IntelligenceContext? context = ContextNow(explicitRequest: true);
        if (context is null)
        {
            Say("The script is still being analysed; try again in a moment.");
            return;
        }
        DefinitionTarget? target = Navigation.Definition(context, caret);

        (string name, DefinitionKind kind, string scriptName) = UsageQuery(context.Model, word, target);
        var own = new ScriptText(ScriptIdentity.Kind, ScriptIdentity.Name, Text);
        var scripts = new List<ScriptText> { own };
        try
        {
            if (ScriptsForUsages?.Invoke() is { } others) scripts.AddRange(others.Where(script => script is not null));
        }
        catch (Exception exception)
        {
            UiSafe.Log.Warn("The scripts to search for usages could not be listed.", exception);
        }

        _usagesCancel?.Cancel();
        var cancel = new CancellationTokenSource();
        _usagesCancel = cancel;
        long version = _version;
        UiSafe.Fire(async () =>
        {
            try
            {
                // A constant or an enum is known only on its side of the script (a constant also only from its declaration on).
                string ownKey = Navigation.KeyOf(own.Kind, own.Name);
                IReadOnlyList<UsageHit> hits = await Task.Run(() => Navigation.UsagesOfDeclaration(context.Model, target, ownKey, Navigation.Usages(name, kind, scriptName, scripts, cancel.Token)), cancel.Token).ConfigureAwait(true);
                if (_shutDown || cancel.IsCancellationRequested || version != _version || !UseUsages) return;
                Say(string.Empty);
                ShowUsagesList(name, hits, scripts);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
            }
            finally
            {
                if (ReferenceEquals(_usagesCancel, cancel)) _usagesCancel = null;
                cancel.Dispose();
            }
        }, "usages");
    }

    // What to search for the name at the caret, as the definition says what it is: a symbol of this script (its function is also
    // searched in the other scripts when this script is a class, weapon or NPC), a class by its name (join strings too), or a
    // function of another script; a name with no definition (the API, the server's tables) is searched everywhere.
    private (string Name, DefinitionKind Kind, string ScriptName) UsageQuery(ScriptModel model, string word, DefinitionTarget? target)
    {
        (DefinitionKind ownKind, string ownName) = ScriptIdentity;
        if (target is null) return (word, DefinitionKind.Class, string.Empty);
        if (target.Kind == DefinitionKind.ScriptSymbol)
        {
            bool function = model.Functions.Any(item => item.NameStart == target.Offset);
            return function && ownKind != DefinitionKind.ScriptSymbol && ownName.Length > 0 ? (word, ownKind, ownName) : (word, DefinitionKind.ScriptSymbol, ownName);
        }
        if (target.Kind == DefinitionKind.Class && target.Length == 0) return (target.ScriptName, DefinitionKind.Class, target.ScriptName);
        return (word, target.Kind, target.ScriptName);
    }

    private void ShowUsagesList(string name, IReadOnlyList<UsageHit> hits, IReadOnlyList<ScriptText> scripts)
    {
        var byKey = new Dictionary<string, ScriptText>(StringComparer.Ordinal);
        foreach (ScriptText script in scripts) byKey.TryAdd(Navigation.KeyOf(script.Kind, script.Name), script);
        var rows = new List<UsageRow>(hits.Count);
        foreach (UsageHit hit in hits)
        {
            if (!byKey.TryGetValue(hit.ScriptKey, out ScriptText? script)) continue;
            string shown = script.Name.Length == 0 ? "script" : script.Name;
            rows.Add(new UsageRow(shown + ":" + hit.Line + "  " + hit.LineText.Trim(), script, hit));
        }
        string title = rows.Count == 0 ? "No uses of " + name + " found" : (rows.Count == 1 ? "1 use of " : rows.Count + " uses of ") + name;
        _usages.Show(title, rows, UsagesFooterText);
        Place(_usages.Popup, _editor.CaretOffset, above: false);
    }

    // A row of the usages list was chosen: a place in this script selects the name, one in another script opens it there.
    private void OpenUsage(UsageRow row)
    {
        _usages.Hide();
        if (_shutDown) return;
        (DefinitionKind ownKind, string ownName) = ScriptIdentity;
        if (string.Equals(Navigation.KeyOf(row.Script.Kind, row.Script.Name), Navigation.KeyOf(ownKind, ownName), StringComparison.Ordinal))
        {
            Select(row.Hit.Offset, row.Hit.Length);
            _editor.TextArea.Focus();
            return;
        }
        DefinitionRequested?.Invoke(this, new DefinitionTarget(row.Script.Kind, row.Script.Name, row.Hit.Offset, row.Hit.Length, "Use in " + row.Script.Name));
    }

    // A go to definition waiting for the script of a weapon or an NPC to be read: where it was asked, where the caret was and the
    // version of the text. It runs once when the class source settles, and only if none of the three changed.
    private sealed record PendingGoTo(int Offset, int Caret, long Version);

    private PendingGoTo? _goToWhenRead;

    private void ResumeGoTo()
    {
        if (_goToWhenRead is not { } pending) return;
        _goToWhenRead = null;
        if (pending.Version != _version || pending.Caret != _editor.CaretOffset || pending.Offset > Text.Length) return;
        GoToDefinition(pending.Offset);
    }

    // The weapon or NPC a finder returned for the member at the offset, when its script was asked of the server and has not come yet
    // ("weapon Tools/Bow"); null for anything else, a client side call included (the finders exist on the server only).
    private string? ScriptBeingRead(IntelligenceContext context, int offset)
    {
        try
        {
            string text = context.Model.Text;
            int probe = offset < text.Length && Gs2Tokenizer.IsIdentifierPart(text[offset]) ? offset : Math.Max(0, offset - 1);
            if (probe >= text.Length || !Gs2Tokenizer.IsIdentifierPart(text[probe])) return null;
            int start = probe;
            while (start > 0 && Gs2Tokenizer.IsIdentifierPart(text[start - 1])) start--;
            if (start == 0 || text[start - 1] != '.' || context.Model.SideAt(start - 1) != ScriptSide.Server) return null;

            if (ReceiverResolver.Resolve(context, start - 1) is not { Kind: ReceiverKind.Npc or ReceiverKind.Weapon, Name.Length: > 0 } receiver
                || !ClassNames.IsSafeScriptName(receiver.Name))
            {
                return null;
            }

            bool npc = receiver.Kind == ReceiverKind.Npc;
            ClassLookup lookup = npc ? context.Classes.FindNpc(receiver.Name) : context.Classes.FindWeapon(receiver.Name);
            if (lookup.State != ClassState.Loading) return null;
            return (npc ? "NPC " : "weapon ") + (string.IsNullOrEmpty(lookup.ExactName) ? receiver.Name : lookup.ExactName);
        }
        catch (Exception exception)
        {
            UiSafe.Log.Warn("Whether a script is still being read could not be told.", exception);
            return null;
        }
    }

    // Why nothing was found: the hover's words for a class that is missing or cannot be read, a class still being read, or that
    // nothing is known of the name.
    private string WhyNoDefinition(IntelligenceContext context, int offset)
    {
        string text = context.Model.Text;
        int probe = offset < text.Length && Gs2Tokenizer.IsIdentifierPart(text[offset]) ? offset : Math.Max(0, offset - 1);
        try
        {
            if (ScriptIntelligence.Hover(context, probe) is { Blocks: [{ Bold: false } only] } && (only.Text.StartsWith("Class ", StringComparison.Ordinal) || only.Text.StartsWith("No class named ", StringComparison.Ordinal) || only.Text.StartsWith("The script of class ", StringComparison.Ordinal)))
            {
                return only.Text;
            }

            foreach (JoinInfo join in context.Model.Joins)
            {
                if (probe >= join.Start && probe <= join.Start + join.Length && ClassNames.IsSafe(join.ClassName) && context.Classes.FindClass(join.ClassName).State == ClassState.Loading)
                {
                    return "The class " + join.ClassName + " is still being read from the server; try again in a moment.";
                }
            }
        }
        catch (Exception exception)
        {
            UiSafe.Log.Warn("Why no definition was found could not be told.", exception);
        }
        string word = WordAt(offset);
        return word.Length == 0 ? "Nothing to go to here." : "No definition found for " + word + ".";
    }

    private void Say(string message)
    {
        NavigationStatus = message;
        NavigationStatusChanged?.Invoke(this, message);
    }
}

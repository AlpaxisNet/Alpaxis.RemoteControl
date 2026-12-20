using System.Collections.Immutable;
using RemoteControl.Scripting;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;
using RemoteControl.Ui.Common;
using ProtocolKind = RemoteControl.Protocol.Session.ScriptKind;

namespace RemoteControl.Ui.Scripts.Intelligence;

/// <summary>
/// The live text of the scripts open in the session's editor windows (unsaved edits included), so that the class index reads an
/// open class from its window instead of asking the server, and other windows learn at once that it changed. Keyed by kind and
/// name (names compare without case), an NPC by its id. Memory only, bounded in count and in text size.
/// </summary>
/// <remarks>
/// Changed on the UI thread only (<see cref="Publish"/> and <see cref="Remove"/>); <see cref="Changed"/> is raised there, once per
/// real change. What it holds is an immutable map that is replaced on each change, so <see cref="View"/> may be read from any thread.
/// </remarks>
internal sealed class OpenScriptRegistry
{
    /// <summary>The most scripts held; a script beyond them is not held (it is then asked of the server like any other).</summary>
    public const int MaxEntries = 128;

    /// <summary>
    /// The editor's limit for analysis, in UTF-8 bytes (<see cref="EditorLimits.IsLargeContent"/>): a text that large is held as open
    /// without its text (and replaces any earlier text of that window), so the script is unreadable and never asked of the server.
    /// </summary>
    public const int MaxTextLength = EditorLimits.LargeContentBytes;

    private ImmutableDictionary<string, OpenScript> _entries = ImmutableDictionary.Create<string, OpenScript>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised on the UI thread when a script was published with another text, or removed.</summary>
    public event EventHandler<(ProtocolKind Kind, string Name)>? Changed;

    /// <summary>What is held now; immutable, safe to read from any thread.</summary>
    public ImmutableDictionary<string, OpenScript> View => _entries;

    /// <summary>Sets the live text of an open script. Never throws; an empty name or a null text is ignored.</summary>
    /// <param name="kind">Weapon, class or NPC.</param>
    /// <param name="name">Its name.</param>
    /// <param name="npcId">The NPC's id (ignored for weapons and classes).</param>
    /// <param name="liveText">The text the window has now.</param>
    public void Publish(ProtocolKind kind, string name, int npcId, string liveText)
    {
        try
        {
            if (string.IsNullOrEmpty(name) || liveText is null) return;
            string key = KeyOf(kind, name, npcId);
            string? text = EditorLimits.IsLargeContent(liveText) ? null : liveText;
            if (_entries.TryGetValue(key, out OpenScript? existing))
            {
                // The same text (a text over the limit is compared by length only) under the same name is no change.
                if (existing.Length == liveText.Length && string.Equals(existing.Text, text, StringComparison.Ordinal)
                    && string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase)) return;
            }
            else if (_entries.Count >= MaxEntries)
            {
                return;
            }

            _entries = _entries.SetItem(key, new OpenScript(kind, name, npcId, text, liveText.Length));
            Raise(kind, name);
        }
        catch (Exception exception)
        {
            UiSafe.Log.Warn("The open script " + name + " could not be published.", exception);
        }
    }

    /// <summary>
    /// Says that a script is open in a window without giving its text (the live-text option is off): the index treats it as open
    /// (it is never requested, so the window is never disturbed by an answer it did not ask for, and nothing is claimed about it),
    /// and no other editor reads its text. The same entry as a text over the limit. Never throws; an empty name is ignored.
    /// </summary>
    /// <param name="kind">Weapon, class or NPC.</param>
    /// <param name="name">Its name.</param>
    /// <param name="npcId">The NPC's id (ignored for weapons and classes).</param>
    public void PublishPresence(ProtocolKind kind, string name, int npcId)
    {
        try
        {
            if (string.IsNullOrEmpty(name)) return;
            string key = KeyOf(kind, name, npcId);
            if (_entries.TryGetValue(key, out OpenScript? existing))
            {
                if (existing.Text is null && existing.Length == 0 && string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase)) return;
            }
            else if (_entries.Count >= MaxEntries)
            {
                return;
            }

            _entries = _entries.SetItem(key, new OpenScript(kind, name, npcId, null, 0));
            Raise(kind, name);
        }
        catch (Exception exception)
        {
            UiSafe.Log.Warn("The open script " + name + " could not be published.", exception);
        }
    }

    /// <summary>Forgets an open script (its window closed). Never throws.</summary>
    /// <param name="kind">Weapon, class or NPC.</param>
    /// <param name="name">Its name.</param>
    /// <param name="npcId">The NPC's id (ignored for weapons and classes).</param>
    public void Remove(ProtocolKind kind, string name, int npcId)
    {
        try
        {
            if (kind != ProtocolKind.Npc && string.IsNullOrEmpty(name)) return;
            string key = KeyOf(kind, name ?? string.Empty, npcId);
            if (!_entries.TryGetValue(key, out OpenScript? existing)) return;
            _entries = _entries.Remove(key);
            Raise(kind, existing.Name);
        }
        catch (Exception exception)
        {
            UiSafe.Log.Warn("The open script " + name + " could not be removed.", exception);
        }
    }

    /// <summary>The live text of an open script, found by name (an NPC too). False when it is not open or its text is too long.</summary>
    /// <param name="kind">Weapon, class or NPC.</param>
    /// <param name="name">Its name, compared without case.</param>
    /// <param name="text">The text, or an empty text.</param>
    /// <returns>Whether a text is held.</returns>
    public bool TryGet(ProtocolKind kind, string name, out string text)
    {
        text = string.Empty;
        if (Find(_entries, kind, name)?.Text is not { } held) return false;
        text = held;
        return true;
    }

    /// <summary>Whether a script is open, with or without a text held.</summary>
    /// <param name="kind">Weapon, class or NPC.</param>
    /// <param name="name">Its name, compared without case.</param>
    /// <returns>True when a window has it.</returns>
    public bool IsOpen(ProtocolKind kind, string name) => Find(_entries, kind, name) is not null;

    /// <summary>Every open script whose text is held, for <see cref="Navigation.Usages"/>.</summary>
    /// <returns>The scripts.</returns>
    public IReadOnlyList<ScriptText> All()
    {
        try
        {
            return _entries.Values.Where(entry => entry.Text is not null).Select(entry => new ScriptText(DefinitionKindOf(entry.Kind), entry.Name, entry.Text!)).ToArray();
        }
        catch (Exception exception)
        {
            UiSafe.Log.Warn("The open scripts could not be listed.", exception);
            return [];
        }
    }

    /// <summary>Finds an open script in a view by kind and name (an NPC by its name).</summary>
    internal static OpenScript? Find(ImmutableDictionary<string, OpenScript> view, ProtocolKind kind, string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (kind != ProtocolKind.Npc) return view.TryGetValue(KeyOf(kind, name, 0), out OpenScript? found) ? found : null;
        OpenScript? folded = null;
        foreach (OpenScript entry in view.Values)
        {
            if (entry.Kind != ProtocolKind.Npc) continue;
            if (string.Equals(entry.Name, name, StringComparison.Ordinal)) return entry;
            if (folded is null && string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)) folded = entry;
        }

        return folded;
    }

    /// <summary>The kind of a <see cref="ScriptText"/> for a kind of script.</summary>
    internal static DefinitionKind DefinitionKindOf(ProtocolKind kind) => kind switch
    {
        ProtocolKind.Class => DefinitionKind.Class,
        ProtocolKind.Weapon => DefinitionKind.Weapon,
        _ => DefinitionKind.Npc,
    };

    private static string KeyOf(ProtocolKind kind, string name, int npcId) => ClassIndexSnapshot.KeyOf(kind, name, npcId);

    private void Raise(ProtocolKind kind, string name) => UiSafe.Run(() => Changed?.Invoke(this, (kind, name)), "open script changed");
}

/// <summary>One open script: its live text (null when over the limit) and, built once when first asked, its summary.</summary>
internal sealed class OpenScript
{
    public OpenScript(ProtocolKind kind, string name, int npcId, string? text, int length)
    {
        Kind = kind;
        Name = name;
        NpcId = npcId;
        Text = text;
        Length = length;
        Summary = SummaryBuilder.Lazily(name, text);
    }

    public ProtocolKind Kind { get; }

    public string Name { get; }

    public int NpcId { get; }

    /// <summary>The live text, or null when it was longer than <see cref="OpenScriptRegistry.MaxTextLength"/>.</summary>
    public string? Text { get; }

    /// <summary>The length of the text published, held or not.</summary>
    public int Length { get; }

    /// <summary>What the text declares, built once on the thread that first asks (safe from any thread); null without a text.</summary>
    public Lazy<ClassSummary?>? Summary { get; }
}

/// <summary>Builds the summary of a text; never throws (a failure gives null).</summary>
internal static class SummaryBuilder
{
    /// <summary>The summary of a text, built once when first asked, on any thread; null without a text.</summary>
    public static Lazy<ClassSummary?>? Lazily(string name, string? text) =>
        text is null ? null : new Lazy<ClassSummary?>(() => Build(name, text), LazyThreadSafetyMode.ExecutionAndPublication);

    private static ClassSummary? Build(string name, string text)
    {
        // The model of a text too large to analyse is empty: its summary would claim the script declares nothing.
        if (EditorLimits.IsLargeContent(text)) return null;
        try
        {
            // A model that could not read everything (a failure, or the cap of functions) would let a summary claim that a
            // function is not there: such a script gives no summary, as one too large does.
            ScriptModel model = ScriptModel.Build(text);
            return model.IsComplete ? ClassSummary.From(name, model) : null;
        }
        catch (Exception exception)
        {
            UiSafe.Log.Warn("The script " + name + " could not be read for the editor.", exception);
            return null;
        }
    }
}

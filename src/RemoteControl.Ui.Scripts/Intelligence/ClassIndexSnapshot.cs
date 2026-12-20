using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using RemoteControl.Scripting.Semantics;
using ProtocolKind = RemoteControl.Protocol.Session.ScriptKind;

namespace RemoteControl.Ui.Scripts.Intelligence;

/// <summary>What the class index holds of one script, frozen: the state, the server's spelling, and the summary of its text.</summary>
/// <param name="State">The state of the entry.</param>
/// <param name="ExactName">The name the entry was asked or answered with.</param>
/// <param name="Until">For <see cref="HeldState.Unavailable"/>: when it may be asked again.</param>
/// <param name="Summary">For <see cref="HeldState.Readable"/>: the summary, built once when first asked (null on failure).</param>
internal readonly record struct HeldScript(HeldState State, string ExactName, DateTime Until, Lazy<ClassSummary?>? Summary);

/// <summary>The state of an entry of the class index.</summary>
internal enum HeldState
{
    /// <summary>Waiting for a free place among the requests in flight.</summary>
    Queued,

    /// <summary>Asked of the server; no answer yet.</summary>
    Requested,

    /// <summary>The text arrived and is kept.</summary>
    Readable,

    /// <summary>No answer in time, a failed send or a text too large: not asked again until <see cref="HeldScript.Until"/>.</summary>
    Unavailable,
}

/// <summary>A script the index does not hold and may read: from the session's list (its text there) or by a request.</summary>
/// <param name="Kind">Weapon, class or NPC.</param>
/// <param name="ExactName">The name as the server spells it (as asked when the list does not have it).</param>
/// <param name="NpcId">The NPC's id; 0 for weapons and classes.</param>
/// <param name="Answered">What the snapshot answered for it (Loading with the NC up, else Unreadable).</param>
internal sealed record PendingScript(ProtocolKind Kind, string ExactName, int NpcId, ClassState Answered = ClassState.Loading)
{
    /// <summary>The key of the entry it would have.</summary>
    public string Key => ClassIndexSnapshot.KeyOf(Kind, ExactName, NpcId);
}

/// <summary>A name map built from a list of the session: exact spelling first, then without case (the first of a spelling wins).</summary>
internal sealed class NameMap
{
    private readonly Dictionary<string, (string Exact, int Id)> _ordinal = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Exact, int Id)> _folded = new(StringComparer.OrdinalIgnoreCase);

    public static NameMap Empty { get; } = new([]);

    public NameMap(IEnumerable<(string Name, int Id)> items)
    {
        foreach ((string name, int id) in items)
        {
            if (string.IsNullOrEmpty(name)) continue;
            _ordinal.TryAdd(name, (name, id));
            _folded.TryAdd(name, (name, id));
        }
    }

    public bool TryFind(string name, out string exact, out int id)
    {
        if (_ordinal.TryGetValue(name, out var found) || _folded.TryGetValue(name, out found))
        {
            (exact, id) = found;
            return true;
        }

        exact = name;
        id = 0;
        return false;
    }
}

/// <summary>What the index knew of the session when the snapshot was taken.</summary>
/// <param name="NcUp">Whether the NC was logged in (a request could be sent).</param>
/// <param name="ClassesLoaded">Whether the class list reached the editor.</param>
/// <param name="WeaponsLoaded">Whether the weapon list reached the editor.</param>
/// <param name="NpcsLoaded">Whether the NPC list reached the editor.</param>
/// <param name="Classes">The class list.</param>
/// <param name="Weapons">The weapon list.</param>
/// <param name="Npcs">The NPC list, with their ids.</param>
/// <param name="NcDenied">
/// Whether the server said the account has no NPC-Control right (its own rights are known and <c>NPC-Control</c> is 0): no script can
/// be read through the NC, so nothing is asked. False when the rights are unknown or the right is not named.
/// </param>
internal sealed record IndexFacts(bool NcUp, bool ClassesLoaded, bool WeaponsLoaded, bool NpcsLoaded, NameMap Classes, NameMap Weapons, NameMap Npcs, bool NcDenied = false)
{
    public static IndexFacts None { get; } = new(false, false, false, false, NameMap.Empty, NameMap.Empty, NameMap.Empty);
}

/// <summary>
/// A frozen view of the class index, safe to read from any thread: the analysis of an editor takes one on the UI thread
/// (<see cref="ServerClassIndex.Snapshot"/>) and reads it on its own thread. It never asks the server: a script it would have to
/// read answers <see cref="ClassState.Loading"/> (or <see cref="ClassState.Unreadable"/> with the NC down) and is noted, and the
/// editor passes the snapshot back to <see cref="ServerClassIndex.RequestMissing"/> on the UI thread when the analysis is done.
/// </summary>
internal sealed class ClassIndexSnapshot : IClassSource
{
    private const int MaxMisses = 256;

    private readonly IndexFacts _facts;
    private readonly IReadOnlyDictionary<string, HeldScript> _held;
    private readonly ImmutableDictionary<string, OpenScript> _open;
    private readonly Func<DateTime> _clock;
    private readonly ConcurrentDictionary<string, PendingScript> _misses = new(StringComparer.OrdinalIgnoreCase);

    public ClassIndexSnapshot(IndexFacts facts, IReadOnlyDictionary<string, HeldScript> held, ImmutableDictionary<string, OpenScript> open, Func<DateTime> clock)
    {
        _facts = facts;
        _held = held;
        _open = open;
        _clock = clock;
    }

    /// <summary>A snapshot that knows nothing (no session, or a disposed index).</summary>
    public static ClassIndexSnapshot Empty { get; } = new(IndexFacts.None, new Dictionary<string, HeldScript>(), ImmutableDictionary<string, OpenScript>.Empty, () => DateTime.MinValue);

    /// <inheritdoc />
    public bool IsListLoaded => _facts.ClassesLoaded;

    /// <summary>Never raised: a snapshot does not change. Listen to <see cref="ServerClassIndex.Changed"/>.</summary>
    public event EventHandler? Changed
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public ClassLookup FindClass(string name) => Answer(ProtocolKind.Class, name);

    /// <inheritdoc />
    public ClassLookup FindWeapon(string name) => Answer(ProtocolKind.Weapon, name);

    /// <inheritdoc />
    public ClassLookup FindNpc(string name) => Answer(ProtocolKind.Npc, name);

    /// <summary>The scripts it answered as still to be read, once each; the list is emptied.</summary>
    public IReadOnlyList<PendingScript> TakeMisses()
    {
        var taken = new List<PendingScript>();
        foreach (string key in _misses.Keys)
        {
            if (_misses.TryRemove(key, out PendingScript? miss)) taken.Add(miss);
        }

        return taken;
    }

    /// <summary>The key of an entry: the kind and the name (without case), an NPC by its id.</summary>
    public static string KeyOf(ProtocolKind kind, string name, int npcId) => kind switch
    {
        ProtocolKind.Class => "c:" + name,
        ProtocolKind.Weapon => "w:" + name,
        _ => "n:" + npcId.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>An unreadable answer with a name (null becomes empty) that claims nothing, not even that the name exists.</summary>
    public static ClassLookup Unreadable(string? name) => new(ClassState.Unreadable, name ?? string.Empty, null) { ExistenceUnknown = true };

    /// <summary>An unreadable answer for a name the loaded list holds (it exists), else one that claims nothing.</summary>
    public static ClassLookup Unreadable(string? name, bool listed) => Unreadable(name) with { ExistenceUnknown = !listed };

    /// <summary>
    /// The decision for one name, in the order of the design: an unsafe name is unreadable; an open script is read from its
    /// window; without the NPC-Control right only what was read before is readable and the rest unreadable (never missing, never
    /// pending); a name not in a loaded list is missing; then what is held; else the script is pending (to be read).
    /// </summary>
    /// <param name="kind">Weapon, class or NPC.</param>
    /// <param name="asked">The name as written (not null).</param>
    /// <param name="build">
    /// Whether a summary not built yet is built now. When false, a readable script whose summary is not built answers
    /// <see cref="ClassState.Readable"/> with a null summary: only for the index's own use, never handed out.
    /// </param>
    /// <param name="pending">The script to read, or null.</param>
    /// <param name="heldKey">The key of the held entry the answer came from, or null.</param>
    /// <returns>The answer; for a pending script <see cref="ClassState.Loading"/> when the NC is up, else unreadable.</returns>
    public ClassLookup Decide(ProtocolKind kind, string asked, bool build, out PendingScript? pending, out string? heldKey)
    {
        pending = null;
        heldKey = null;
        bool safe = kind == ProtocolKind.Class ? ClassNames.IsSafe(asked) : ClassNames.IsSafeScriptName(asked);
        if (!safe) return Unreadable(asked);

        (NameMap map, bool loaded) = kind switch
        {
            ProtocolKind.Class => (_facts.Classes, _facts.ClassesLoaded),
            ProtocolKind.Weapon => (_facts.Weapons, _facts.WeaponsLoaded),
            _ => (_facts.Npcs, _facts.NpcsLoaded),
        };
        bool listed = map.TryFind(asked, out string exact, out int npcId);

        if (OpenScriptRegistry.Find(_open, kind, asked) is { } open) return ReadableOf(listed ? exact : open.Name, open.Summary, build);

        string key = KeyOf(kind, exact, npcId);
        if (_facts.NcDenied)
        {
            // The account cannot read scripts through the NC: nothing is asked. What was read before stays readable while the list
            // does not contradict it (listed, or no list loaded to say otherwise; an NPC only when listed); anything else is
            // unreadable with the list's spelling (else as asked), never missing: the right says nothing of what exists.
            // Intended: a text the session's own list may still hold is not taken here either; Unreadable claims nothing.
            if ((listed || (!loaded && kind != ProtocolKind.Npc)) && _held.TryGetValue(key, out HeldScript kept) && kept.State == HeldState.Readable)
            {
                heldKey = key;
                return ReadableOf(exact, kept.Summary, build);
            }

            return Unreadable(listed ? exact : asked, listed && loaded);
        }

        if (!listed)
        {
            // Existence comes from the list alone, and only once it is loaded. An NPC is asked by its id: without the list it
            // cannot be asked at all.
            if (loaded) return new ClassLookup(ClassState.Missing, asked, null);
            if (kind == ProtocolKind.Npc) return Unreadable(asked);
        }

        if (_held.TryGetValue(key, out HeldScript held))
        {
            switch (held.State)
            {
                case HeldState.Readable:
                    heldKey = key;
                    return ReadableOf(exact, held.Summary, build);
                case HeldState.Queued or HeldState.Requested:
                    heldKey = key;
                    return new ClassLookup(ClassState.Loading, exact, null);
                case HeldState.Unavailable when _clock() < held.Until:
                    heldKey = key;
                    return Unreadable(exact, listed && loaded);
            }
        }

        pending = new PendingScript(kind, exact, npcId);
        return _facts.NcUp ? new ClassLookup(ClassState.Loading, exact, null) { ExistenceUnknown = !(listed && loaded) } : Unreadable(exact, listed && loaded);
    }

    /// <summary>
    /// A readable answer with the summary of a text; unreadable when there is no text or it could not be summarised. Without
    /// <paramref name="build"/>, a summary not built yet gives a readable answer with a null summary (the index's own use only).
    /// </summary>
    public static ClassLookup ReadableOf(string name, Lazy<ClassSummary?>? summary, bool build)
    {
        // The script was read (or is open in a window): it exists, even when what it declares cannot be told.
        if (summary is null) return Unreadable(name, listed: true);
        if (!build && !summary.IsValueCreated) return new ClassLookup(ClassState.Readable, name, null);
        return summary.Value is { } built ? new ClassLookup(ClassState.Readable, name, built) : Unreadable(name, listed: true);
    }

    private ClassLookup Answer(ProtocolKind kind, string name)
    {
        string asked = name ?? string.Empty;
        try
        {
            ClassLookup lookup = Decide(kind, asked, build: true, out PendingScript? pending, out _);
            if (pending is not null && _misses.Count < MaxMisses) _misses.TryAdd(pending.Key, pending with { Answered = lookup.State });
            return lookup;
        }
        catch (Exception)
        {
            return Unreadable(asked);
        }
    }
}

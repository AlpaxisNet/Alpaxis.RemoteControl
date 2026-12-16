using System.Text;
using RemoteControl.Protocol.Session;
using RemoteControl.Scripting;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;
using RemoteControl.Ui.Common;
using ProtocolKind = RemoteControl.Protocol.Session.ScriptKind;

namespace RemoteControl.Ui.Scripts.Intelligence;

/// <summary>The limits of a <see cref="ServerClassIndex"/>.</summary>
/// <param name="RequestTimeout">How long a request waits for its answer before the script is unavailable (the server answers nothing for "no rights" or "no such script").</param>
/// <param name="UnavailableFor">How long an unavailable script is not asked again.</param>
/// <param name="MaxConcurrent">The most requests in flight; the rest wait in order.</param>
/// <param name="MaxClasses">The most scripts held; the least recently used are dropped.</param>
/// <param name="MaxTextBytes">The longest text kept (in characters, one byte each as the server sends them); a longer one is unavailable.</param>
internal sealed record ServerClassIndexOptions(TimeSpan RequestTimeout, TimeSpan UnavailableFor, int MaxConcurrent, int MaxClasses, int MaxTextBytes)
{
    /// <summary>5 s, 5 min, 3 requests, 200 scripts, 512 KiB.</summary>
    public static ServerClassIndexOptions Default { get; } = new(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5), 3, 200, 512 * 1024);
}

/// <summary>
/// The classes, weapons and NPCs of the server as the script editor knows them (<see cref="IClassSource"/>): read from the live text
/// of an editor window that has them open (<see cref="OpenScriptRegistry"/>), else asked of the server on demand and kept in memory
/// only (never on disk), for the session object it was read from.
/// </summary>
/// <remarks>
/// <para><b>Rights.</b> The server's lists reach every account whatever its rights, so existence and the exact spelling come from
/// the lists; whether a script can be read is learned only from its text arriving. Silence is never "missing": a request without an
/// answer makes the script <see cref="ClassState.Unreadable"/>. <see cref="ClassState.Missing"/> only when the list is loaded.
/// One more source: when the session knows the account's own rights (<see cref="IRcSession.MyRights"/>) and they say NPC-Control
/// is 0, nothing is asked at all and every script not read before is unreadable at once (never missing). Unknown rights (an older
/// server) or NPC-Control 1 change nothing.</para>
/// <para><b>Thread.</b> Every member is used on the UI thread (the session's context), never blocks and never throws. For an
/// analysis on another thread take a <see cref="Snapshot"/> on the UI thread, read it there, and hand it back to
/// <see cref="RequestMissing"/> on the UI thread. <see cref="Changed"/> is raised on the UI thread.</para>
/// <para><b>Time.</b> Time-outs are seen by <see cref="Sweep"/>, which the owner calls on a timer; list changes (classes,
/// weapons and NPCs added or deleted) are told by <see cref="Changed"/> at the next sweep, once per burst.</para>
/// </remarks>
internal sealed partial class ServerClassIndex : IClassSource, IDisposable
{
    private const int MaxPrefetch = 64;
    private const int PrefetchDepth = 4;
    private const int MaxLogged = 256;

    private readonly Func<IRcSession> _session;
    private readonly OpenScriptRegistry _open;
    private readonly Func<DateTime> _clock;
    private readonly ServerClassIndexOptions _options;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<Entry> _queue = new();
    private readonly HashSet<string> _logged = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Action> _unsubscribe = [];
    private IRcSession? _bound;
    private string? _boundAccount;
    private (string? Host, int Port) _boundServer;
    private bool _ncListSeen;
    private bool _ncDenied;
    private bool _listChanged;
    private bool _unannounced;
    private const int MaxListedWeapons = 20_000;
    private HashSet<string> _listedWeapons = new(StringComparer.OrdinalIgnoreCase);
    private bool _weaponsBroken;
    private bool _relistAsked;
    private bool _mapsDirty = true;
    private (int Classes, int Weapons, int Npcs) _mapCounts = (-1, -1, -1);
    private IndexFacts _facts = IndexFacts.None;
    private ClassIndexSnapshot? _snapshot;
    private long _version;
    private long _snapshotVersion = -1;
    private long _tick;
    private long _attempts;
    private bool _disposed;

    /// <summary>Creates the index; it binds to the session on first use.</summary>
    /// <param name="session">The session now (a reconnect gives another object: everything is dropped).</param>
    /// <param name="open">The scripts open in editor windows.</param>
    /// <param name="clock">The time, for time-outs (tests move it).</param>
    /// <param name="options">The limits.</param>
    public ServerClassIndex(Func<IRcSession> session, OpenScriptRegistry open, Func<DateTime> clock, ServerClassIndexOptions options)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _options = options ?? ServerClassIndexOptions.Default;
        _open.Changed += OnOpenChanged;
    }

    /// <summary>Raised on the UI thread when what the index knows changed; ask again (a new <see cref="ClassWalk"/> is needed).</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Whether the class list reached the editor: the NC answered a weapon list after the NC login on this session (the server
    /// sends every class of the login before that answer). Classes that have arrived are not enough: they come one by one, and a
    /// list that is only partly there would make a class not yet arrived look missing. UI thread only.
    /// </summary>
    public bool IsListLoaded
    {
        get
        {
            try
            {
                return !_disposed && Current().IsListLoaded;
            }
            catch (Exception exception)
            {
                LogOnce("list", exception);
                return false;
            }
        }
    }

    /// <summary>What is known of a class; may start a request. UI thread only; never blocks or throws.</summary>
    /// <param name="name">The class as written; compared without case and mapped to the list's spelling.</param>
    /// <returns>The answer, always with a name.</returns>
    public ClassLookup FindClass(string name) => Find(ProtocolKind.Class, name, build: true);

    /// <summary>What is known of a weapon's script (by its name, folders allowed); may start a request. UI thread only.</summary>
    /// <param name="name">The weapon as written.</param>
    /// <returns>The answer, always with a name.</returns>
    public ClassLookup FindWeapon(string name) => Find(ProtocolKind.Weapon, name, build: true);

    /// <summary>What is known of a database NPC's script (found by name in the NPC list, asked by id). UI thread only.</summary>
    /// <param name="name">The NPC as written.</param>
    /// <returns>The answer, always with a name.</returns>
    public ClassLookup FindNpc(string name) => Find(ProtocolKind.Npc, name, build: true);

    /// <summary>The classes read from the server so far (not those open in a window: <see cref="OpenScriptRegistry.All"/> has them), for <see cref="Navigation.Usages"/>.</summary>
    /// <returns>The texts.</returns>
    public IReadOnlyList<ScriptText> ReadClasses()
    {
        try
        {
            if (_disposed) return [];
            Bind();
            return _entries.Values
                .Where(entry => entry.Kind == ProtocolKind.Class && entry.State == HeldState.Readable && entry.Text is not null && !_open.IsOpen(ProtocolKind.Class, entry.ExactName))
                .Select(entry => new ScriptText(DefinitionKind.Class, entry.ExactName, entry.Text!))
                .ToArray();
        }
        catch (Exception exception)
        {
            LogOnce("read", exception);
            return [];
        }
    }

    /// <summary>
    /// Asks early for the classes an open script imports or joins, and for those that the classes already read bring (down to 4
    /// levels, at most 64 names), so that their text is there before the user types. Builds no summary on the UI thread: a class
    /// whose summary is not built yet brings nothing now (the analysis asks for it through <see cref="RequestMissing"/>).
    /// </summary>
    /// <param name="classNames">The names, as written.</param>
    public void Prefetch(IEnumerable<string> classNames)
    {
        try
        {
            if (_disposed || classNames is null) return;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var next = new Queue<(string Name, int Depth)>();
            foreach (string name in classNames.Take(MaxPrefetch)) next.Enqueue((name, 0));
            while (next.Count > 0 && seen.Count < MaxPrefetch)
            {
                (string name, int depth) = next.Dequeue();
                if (string.IsNullOrEmpty(name) || !seen.Add(name)) continue;
                ClassLookup lookup = Find(ProtocolKind.Class, name, build: false);
                if (lookup is not { State: ClassState.Readable, Summary: { } summary } || depth >= PrefetchDepth) continue;
                foreach (string dependency in summary.Imports.Concat(summary.Joins)) next.Enqueue((dependency, depth + 1));
            }
        }
        catch (Exception exception)
        {
            LogOnce("prefetch", exception);
        }
    }

    /// <summary>A frozen view to read from another thread (<see cref="ClassIndexSnapshot"/>); the same object until something changes. UI thread only.</summary>
    /// <returns>The view.</returns>
    public ClassIndexSnapshot Snapshot()
    {
        try
        {
            return _disposed ? ClassIndexSnapshot.Empty : Current();
        }
        catch (Exception exception)
        {
            LogOnce("snapshot", exception);
            return ClassIndexSnapshot.Empty;
        }
    }

    /// <summary>Starts reading what an analysis found it lacked in a snapshot (each script once). UI thread only.</summary>
    /// <param name="snapshot">The snapshot the analysis read.</param>
    public void RequestMissing(ClassIndexSnapshot snapshot)
    {
        try
        {
            if (_disposed || snapshot is null) return;
            // The analysis that read the snapshot runs again only when told: once, when any answer is now other than it was.
            bool changed = false;
            foreach (PendingScript miss in snapshot.TakeMisses()) changed |= Find(miss.Kind, miss.ExactName, build: false).State != miss.Answered;
            if (changed || _unannounced)
            {
                _unannounced = false;
                RaiseChanged();
            }
        }
        catch (Exception exception)
        {
            LogOnce("missing", exception);
        }
    }

    /// <summary>
    /// Sees what time changed: requests without an answer in time become unavailable, waiting requests are sent, and list changes
    /// are told. Raises <see cref="Changed"/> once when anything changed. Called by the owner on a timer (UI thread).
    /// </summary>
    public void Sweep()
    {
        try
        {
            if (_disposed) return;
            Bind();
            bool changed = false;
            DateTime now = _clock();
            foreach (Entry entry in _entries.Values.Where(entry => entry.State == HeldState.Requested && now - entry.SentAt >= _options.RequestTimeout).ToArray())
            {
                MakeUnavailable(entry);
                changed = true;
            }

            changed |= Pump();
            if (_listChanged || _unannounced)
            {
                _listChanged = false;
                _unannounced = false;
                changed = true;
            }

            if (changed) RaiseChanged();
        }
        catch (Exception exception)
        {
            LogOnce("sweep", exception);
        }
    }

    /// <summary>Binds to the session now, dropping everything when it is another one (the owner calls it on a reconnect). UI thread only.</summary>
    public void Refresh()
    {
        try
        {
            if (!_disposed) Bind();
        }
        catch (Exception exception)
        {
            LogOnce("refresh", exception);
        }
    }

    /// <summary>Unsubscribes from the session and the registry and drops everything; later events change nothing.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _open.Changed -= OnOpenChanged;
            Unbind();
        }
        catch (Exception exception)
        {
            LogOnce("dispose", exception);
        }

        Changed = null;
    }

    private ClassLookup Find(ProtocolKind kind, string name, bool build)
    {
        string asked = name ?? string.Empty;
        try
        {
            if (_disposed) return ClassIndexSnapshot.Unreadable(asked);
            ClassLookup lookup = Current().Decide(kind, asked, build, out PendingScript? pending, out string? heldKey);
            if (heldKey is not null && _entries.TryGetValue(heldKey, out Entry? held)) held.LastUsed = ++_tick;
            // What the decision knew of the name's existence holds for what the read answers.
            return pending is null ? lookup : Start(pending, build) with { ExistenceUnknown = lookup.ExistenceUnknown };
        }
        catch (Exception exception)
        {
            LogOnce(kind + ":" + asked, exception);
            return ClassIndexSnapshot.Unreadable(asked);
        }
    }

    // Reads a script the index does not hold: the text the session's list already has, else a request (queued when the most are
    // in flight). The NC down sends nothing and holds nothing.
    private ClassLookup Start(PendingScript pending, bool build)
    {
        IRcSession session = _bound!;
        _entries.TryGetValue(pending.Key, out Entry? entry);
        if (ListText(session, pending) is { Length: > 0 } text)
        {
            entry ??= Add(pending);
            SetText(entry, text);
            return LookupOf(entry, pending.ExactName, build);
        }

        if (!session.IsNcAuthenticated) return ClassIndexSnapshot.Unreadable(pending.ExactName);
        entry ??= Add(pending);
        entry.State = HeldState.Queued;
        entry.LastUsed = ++_tick;
        _queue.Enqueue(entry);
        _version++;
        // A send that fails at once inside a find is not told from there (no re-entrancy); the next sweep or RequestMissing tells it.
        _unannounced |= Pump();
        return LookupOf(entry, pending.ExactName, build);
    }

    private static string? ListText(IRcSession session, PendingScript pending) => pending.Kind switch
    {
        ProtocolKind.Class => (session.Classes.FirstOrDefault(item => item.Name == pending.ExactName)
            ?? session.Classes.FirstOrDefault(item => string.Equals(item.Name, pending.ExactName, StringComparison.OrdinalIgnoreCase)))?.Script,
        ProtocolKind.Weapon => (session.Weapons.FirstOrDefault(item => item.Name == pending.ExactName)
            ?? session.Weapons.FirstOrDefault(item => string.Equals(item.Name, pending.ExactName, StringComparison.OrdinalIgnoreCase)))?.Script,
        _ => session.Npcs.FirstOrDefault(item => item.Id == pending.NpcId)?.Script,
    };

    private static ClassLookup LookupOf(Entry entry, string exactName, bool build) => entry.State switch
    {
        HeldState.Readable => ClassIndexSnapshot.ReadableOf(exactName, entry.Summary, build),
        HeldState.Queued or HeldState.Requested => new ClassLookup(ClassState.Loading, exactName, null),
        _ => ClassIndexSnapshot.Unreadable(exactName),
    };

    private Entry Add(PendingScript pending)
    {
        var entry = new Entry(pending.Kind, pending.ExactName, pending.NpcId) { LastUsed = ++_tick };
        _entries[pending.Key] = entry;
        _version++;
        Evict();
        return entry;
    }

    // Drops the least recently used scripts over the limit; a request in flight is kept (its place is needed to count it).
    private void Evict()
    {
        while (_entries.Count > _options.MaxClasses)
        {
            KeyValuePair<string, Entry>? oldest = null;
            foreach (KeyValuePair<string, Entry> pair in _entries)
            {
                if (pair.Value.State != HeldState.Requested && (oldest is null || pair.Value.LastUsed < oldest.Value.Value.LastUsed)) oldest = pair;
            }

            if (oldest is null) return;
            _entries.Remove(oldest.Value.Key);
            _version++;
        }
    }

    // Keeps a text (Readable), or drops it when it is too long (Unavailable). True when what is held changed.
    private bool SetText(Entry entry, string text)
    {
        bool wasRequested = entry.State == HeldState.Requested;
        if (IsTooLarge(text))
        {
            if (entry.State == HeldState.Unavailable && entry.Text is null && !wasRequested) return false;
            entry.State = HeldState.Unavailable;
            entry.Until = _clock() + _options.UnavailableFor;
            entry.Text = null;
            entry.Summary = null;
            entry.TooLarge = true;
        }
        else
        {
            if (entry.State == HeldState.Readable && string.Equals(entry.Text, text, StringComparison.Ordinal)) return false;
            entry.State = HeldState.Readable;
            entry.TooLarge = false;
            entry.Text = text;
            entry.Summary = SummaryBuilder.Lazily(entry.ExactName, text);
        }

        _version++;
        return true;
    }

    // Too large to keep: over MaxTextBytes in UTF-8 bytes, or too large for the editor to analyse (a model of such a text is empty,
    // and an empty summary would claim the class has no functions).
    private bool IsTooLarge(string text) =>
        text.Length > _options.MaxTextBytes || EditorLimits.IsLargeContent(text) || Encoding.UTF8.GetByteCount(text) > _options.MaxTextBytes;

    // Records the weapons of a list answer (bounded); the list is whole again and may be asked for again if it breaks.
    private void RecordListedWeapons(IRcSession session)
    {
        _listedWeapons = new HashSet<string>(session.Weapons.Select(weapon => weapon.Name).Where(name => name.Length > 0).Take(MaxListedWeapons), StringComparer.OrdinalIgnoreCase);
        _weaponsBroken = false;
        _relistAsked = false;
    }

    // A weapon of the last list answer that is gone makes the weapons unloaded until the next answer, which is asked for once.
    private void CheckListedWeapons(IRcSession session)
    {
        if (_weaponsBroken || _listedWeapons.Count == 0) return;
        var present = new HashSet<string>(session.Weapons.Select(weapon => weapon.Name), StringComparer.OrdinalIgnoreCase);
        if (_listedWeapons.All(present.Contains)) return;
        _weaponsBroken = true;
        if (_relistAsked || !session.IsNcAuthenticated) return;
        _relistAsked = true;
        AskForTheList(session);
    }

    private void MakeUnavailable(Entry entry)
    {
        entry.State = HeldState.Unavailable;
        entry.TooLarge = false;
        entry.Until = _clock() + _options.UnavailableFor;
        _version++;
    }

    // Sends waiting requests while there is room; nothing while the account has no NPC-Control right. True when a send failed at
    // once (the script became unavailable).
    private bool Pump()
    {
        bool failed = false;
        if (_ncDenied) return false;
        while (_queue.Count > 0 && _entries.Values.Count(entry => entry.State == HeldState.Requested) < _options.MaxConcurrent)
        {
            Entry entry = _queue.Dequeue();
            if (entry.State != HeldState.Queued || !IsHeld(entry)) continue;
            failed |= Send(entry);
        }

        return failed;
    }

    private bool IsHeld(Entry entry) => _entries.TryGetValue(entry.Key, out Entry? held) && ReferenceEquals(held, entry);

    // Sends one request. True when it failed at once.
    private bool Send(Entry entry)
    {
        IRcSession session = _bound!;
        entry.State = HeldState.Requested;
        entry.SentAt = _clock();
        entry.Attempt = ++_attempts;
        _version++;
        Task<bool> sent;
        try
        {
            sent = entry.Kind switch
            {
                ProtocolKind.Class => session.RequestClassScriptAsync(entry.ExactName),
                ProtocolKind.Weapon => session.RequestWeaponScriptAsync(entry.ExactName),
                _ => session.RequestNpcScriptAsync(entry.NpcId),
            };
        }
        catch (Exception exception)
        {
            LogOnce(entry.Key, exception);
            MakeUnavailable(entry);
            return true;
        }

        if (sent.IsCompleted)
        {
            if (sent.IsCompletedSuccessfully && sent.Result) return false;
            MakeUnavailable(entry);
            return true;
        }

        _ = ObserveSendAsync(sent, entry, entry.Attempt, session);
        return false;
    }

    // A send that completes later: a failure makes the script unavailable, if the request is still the one in flight.
    private async Task ObserveSendAsync(Task<bool> sent, Entry entry, long attempt, IRcSession session)
    {
        bool ok;
        try
        {
            ok = await sent.ConfigureAwait(true);
        }
        catch (Exception)
        {
            ok = false;
        }

        try
        {
            if (ok || _disposed || !ReferenceEquals(session, _bound) || entry.Attempt != attempt || entry.State != HeldState.Requested || !IsHeld(entry)) return;
            MakeUnavailable(entry);
            Pump();
            RaiseChanged();
        }
        catch (Exception exception)
        {
            LogOnce(entry.Key, exception);
        }
    }

    // The frozen view of now: rebuilt when anything changed (the lists are mapped again when they changed).
    private ClassIndexSnapshot Current()
    {
        Bind();
        IRcSession session = _bound!;
        (int Classes, int Weapons, int Npcs) counts = (session.Classes.Count, session.Weapons.Count, session.Npcs.Count);
        bool ncUp = session.IsNcAuthenticated;
        if (_mapsDirty || counts != _mapCounts)
        {
            _facts = _facts with
            {
                Classes = new NameMap(session.Classes.Select(item => (item.Name, 0))),
                Weapons = new NameMap(session.Weapons.Select(item => (item.Name, 0))),
                Npcs = new NameMap(session.Npcs.Select(item => (item.Name, item.Id))),
            };
            _mapCounts = counts;
            _mapsDirty = false;
            _version++;
            CheckListedWeapons(session);
        }

        IndexFacts facts = _facts with
        {
            NcUp = ncUp,
            ClassesLoaded = _ncListSeen,
            // Loaded only while every weapon of the last list answer is still there (the RC's "clear weapons" empties the list
            // without an event, and a weapon read afterwards comes back alone); an answer with no weapons is never loaded.
            WeaponsLoaded = _ncListSeen && _listedWeapons.Count > 0 && !_weaponsBroken,
            NpcsLoaded = _ncListSeen,
            NcDenied = _ncDenied,
        };
        if (_snapshot is not null && _snapshotVersion == _version && facts == _facts) return _snapshot;
        _facts = facts;
        var held = new Dictionary<string, HeldScript>(_entries.Count, StringComparer.OrdinalIgnoreCase);
        foreach ((string key, Entry entry) in _entries) held[key] = new HeldScript(entry.State, entry.ExactName, entry.Until, entry.Summary);
        _snapshot = new ClassIndexSnapshot(facts, held, _open.View, _clock);
        _snapshotVersion = _version;
        return _snapshot;
    }

    private void RaiseChanged()
    {
        if (!_disposed) UiSafe.Run(() => Changed?.Invoke(this, EventArgs.Empty), "class index changed");
    }

    // Logs a failure once per script (or place), and at most a bounded number of times in all.
    private void LogOnce(string key, Exception exception)
    {
        if (_logged.Count >= MaxLogged || !_logged.Add(key)) return;
        UiSafe.Log.Warn("The class index could not handle " + key + ".", exception);
    }

    /// <summary>One script the index holds or reads. Touched on the UI thread only.</summary>
    private sealed class Entry(ProtocolKind kind, string exactName, int npcId)
    {
        public ProtocolKind Kind { get; } = kind;

        public string ExactName { get; set; } = exactName;

        public int NpcId { get; } = npcId;

        public string Key { get; } = ClassIndexSnapshot.KeyOf(kind, exactName, npcId);

        public HeldState State { get; set; } = HeldState.Queued;

        public string? Text { get; set; }

        public Lazy<ClassSummary?>? Summary { get; set; }

        public DateTime SentAt { get; set; }

        public DateTime Until { get; set; }

        public long LastUsed { get; set; }

        public long Attempt { get; set; }

        /// <summary>Unavailable because its text is too large (not because it was not answered): the NPC-Control right given back does not retry it.</summary>
        public bool TooLarge { get; set; }
    }
}

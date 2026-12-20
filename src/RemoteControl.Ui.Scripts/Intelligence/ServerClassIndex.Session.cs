using RemoteControl.Protocol.Session;
using ProtocolKind = RemoteControl.Protocol.Session.ScriptKind;

namespace RemoteControl.Ui.Scripts.Intelligence;

/// <summary>The index's part that follows the session: binding to it, its events, and the registry of open scripts.</summary>
internal sealed partial class ServerClassIndex
{
    // Binds to the session of now; another object, account or server drops everything and ignores the old one from then on.
    private void Bind()
    {
        IRcSession session = _session();
        if (ReferenceEquals(session, _bound) && session.Account == _boundAccount && ServerOf(session) == _boundServer) return;
        bool rebound = _bound is not null;
        Unbind();
        _bound = session;
        _boundAccount = session.Account;
        _boundServer = ServerOf(session);
        Subscribe(session);
        // Rights that arrived before the bind count from the start (the server answers getmyrights right after the login).
        _ncDenied = DeniedBy(session);
        // A late bind (the NC logged in before this session object was bound) does not guess from what the session holds, which
        // may be a list still arriving: it asks for the weapon list, whose answer comes after every class of the login.
        if (session.IsNcAuthenticated) AskForTheList(session);
        if (rebound) RaiseChanged();
    }

    private void AskForTheList(IRcSession session)
    {
        try
        {
            _ = session.RequestWeaponListAsync();
        }
        catch (Exception exception)
        {
            LogOnce("weapon list", exception);
        }
    }

    // The server a session is on, by address (its list entry also carries a player count that may change).
    private static (string? Host, int Port) ServerOf(IRcSession session) => (session.Server?.Host, session.Server?.Port ?? 0);

    private void Unbind()
    {
        foreach (Action unsubscribe in _unsubscribe) unsubscribe();
        _unsubscribe.Clear();
        _bound = null;
        _entries.Clear();
        _queue.Clear();
        _ncListSeen = false;
        _ncDenied = false;
        _listedWeapons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _weaponsBroken = false;
        _relistAsked = false;
        _listChanged = false;
        _mapsDirty = true;
        _facts = IndexFacts.None;
        _snapshot = null;
        _version++;
    }

    private void Subscribe(IRcSession session)
    {
        Listen<ScriptReceivedEventArgs>(session, h => session.ScriptReceived += h, h => session.ScriptReceived -= h, OnScriptReceived);
        Listen<ValueEventArgs<string>>(session, h => session.ClassAdded += h, h => session.ClassAdded -= h, (_, _) => OnListChanged());
        Listen<ValueEventArgs<string>>(session, h => session.ClassDeleted += h, h => session.ClassDeleted -= h, (_, e) => OnDeleted(ClassIndexSnapshot.KeyOf(ProtocolKind.Class, e.Value, 0)));
        Listen<NpcEventArgs>(session, h => session.NpcAdded += h, h => session.NpcAdded -= h, (_, _) => OnListChanged());
        Listen<NpcEventArgs>(session, h => session.NpcDeleted += h, h => session.NpcDeleted -= h, (_, e) => OnDeleted(ClassIndexSnapshot.KeyOf(ProtocolKind.Npc, string.Empty, e.Id)));
        Listen<ValueEventArgs<int>>(session, h => session.WeaponListReceived += h, h => session.WeaponListReceived -= h, (s, _) =>
        {
            if (s.IsNcAuthenticated)
            {
                _ncListSeen = true;
                RecordListedWeapons(s);
            }

            OnListChanged();
        });
        EventHandler connected = (_, _) => Guarded(session, "nc connected", _ =>
        {
            _version++;
            RaiseChanged();
        });
        session.NcConnected += connected;
        _unsubscribe.Add(() => session.NcConnected -= connected);
        Listen<DisconnectedEventArgs>(session, h => session.NcDisconnected += h, h => session.NcDisconnected -= h, (_, _) => OnNcDisconnected());
        Listen<MyRightsEventArgs>(session, h => session.MyRightsReceived += h, h => session.MyRightsReceived -= h, (s, _) => OnMyRights(s));
    }

    // Whether the account's own rights are known and say NPC-Control is 0. Unknown rights, or a right the answer did not name, are
    // never read as denied.
    private static bool DeniedBy(IRcSession session) => session.MyRights?.NpcControl == false;

    // The server sent the account's rights (its answer, or a push after a change). Only a change of the NPC-Control right matters.
    private void OnMyRights(IRcSession session)
    {
        bool denied = DeniedBy(session);
        if (denied == _ncDenied) return;
        _ncDenied = denied;
        if (denied)
        {
            // What waits is never sent. A request already in flight keeps its entry, so a late text is still taken.
            foreach (KeyValuePair<string, Entry> pair in _entries.Where(pair => pair.Value.State == HeldState.Queued).ToArray()) _entries.Remove(pair.Key);
            _queue.Clear();
        }
        else
        {
            // What found no answer may have found none for want of the right: it is asked again now, not after its pause. A text
            // too large stays too large.
            foreach (KeyValuePair<string, Entry> pair in _entries.Where(pair => pair.Value.State == HeldState.Unavailable && !pair.Value.TooLarge).ToArray())
                _entries.Remove(pair.Key);
        }

        _version++;
        RaiseChanged();
    }

    // Subscribes a handler that runs only for the bound session, on its context, and ends in a catch.
    private void Listen<T>(IRcSession session, Action<EventHandler<T>> add, Action<EventHandler<T>> remove, Action<IRcSession, T> handle)
    {
        EventHandler<T> handler = (_, e) => Guarded(session, typeof(T).Name, s => handle(s, e));
        add(handler);
        _unsubscribe.Add(() => remove(handler));
    }

    private void Guarded(IRcSession session, string context, Action<IRcSession> action)
    {
        try
        {
            if (_disposed || !ReferenceEquals(session, _bound) || !ReferenceEquals(_session(), session)) return;
            action(session);
        }
        catch (Exception exception)
        {
            LogOnce("event " + context, exception);
        }
    }

    // Any text of a held script refreshes it, whoever asked (a window, a save, the sync engine); others are not kept.
    private void OnScriptReceived(IRcSession session, ScriptReceivedEventArgs e)
    {
        // A weapon read (by anyone) is added to the session's list without a list event: look at the list again.
        if (e.Kind == ProtocolKind.Weapon) _mapsDirty = true;
        string key = ClassIndexSnapshot.KeyOf(e.Kind, e.Name ?? string.Empty, e.Id);
        if (!_entries.TryGetValue(key, out Entry? entry)) return;
        if (e.Kind != ProtocolKind.Npc && !string.IsNullOrEmpty(e.Name)) entry.ExactName = e.Name;
        entry.LastUsed = ++_tick;
        if (!SetText(entry, e.Script ?? string.Empty)) return;
        Pump();
        RaiseChanged();
    }

    private void OnListChanged()
    {
        _mapsDirty = true;
        _listChanged = true;
        _version++;
    }

    private void OnDeleted(string key)
    {
        _entries.Remove(key);
        OnListChanged();
    }

    // What was in flight or waiting will not be answered: it is forgotten, to be asked again when the NC is back.
    private void OnNcDisconnected()
    {
        foreach (KeyValuePair<string, Entry> pair in _entries.Where(pair => pair.Value.State is HeldState.Queued or HeldState.Requested).ToArray()) _entries.Remove(pair.Key);
        _queue.Clear();
        // The lists of the next NC login come one by one again: nothing is missing until its weapon-list answer.
        _ncListSeen = false;
        _listedWeapons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _weaponsBroken = false;
        _relistAsked = false;
        _mapsDirty = true;
        _version++;
        RaiseChanged();
    }

    private void OnOpenChanged(object? sender, (ProtocolKind Kind, string Name) change)
    {
        try
        {
            if (_disposed) return;
            _version++;
            RaiseChanged();
        }
        catch (Exception exception)
        {
            LogOnce("open " + change.Name, exception);
        }
    }
}

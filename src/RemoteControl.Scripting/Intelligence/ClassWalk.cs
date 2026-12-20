using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Intelligence;

/// <summary>A function that a walk over classes found.</summary>
/// <param name="Function">The function, as its class declares it.</param>
/// <param name="ClassName">The class that declares it, as the server spells it.</param>
/// <param name="RootName">The name, among those the walk was given and as it was given, that led to the class.</param>
public sealed record WalkedFunction(FunctionInfo Function, string ClassName, string RootName);

/// <summary>
/// The functions and enums that classes bring to a script, read from a <see cref="IClassSource"/>, with the rules of the
/// language: an <c>import</c> brings the public functions of a class, a <c>join</c> brings all of them, and what a class itself
/// imports (public) and joins (whole) comes along. A class reached by import and again by join comes whole.
/// </summary>
/// <remarks>
/// <para>
/// The classes come from a server and are untrusted: they may join each other in cycles or form chains without end. The walk
/// works from a list of pending hops instead of recursing, and has limits: 4 levels below the names it is given, 64 classes
/// asked of the source, 20 000 functions in one answer. When a limit stops it, <see cref="IsTruncated"/> becomes true.
/// </para>
/// <para>
/// Each class is asked of the source once in the life of a walk, whatever the calls; names compare without case. A class whose
/// state is not <see cref="ClassState.Readable"/>, or whose source throws, contributes nothing and stops nothing. The methods
/// never throw except <see cref="OperationCanceledException"/>. A walk is meant for one request on one thread.
/// </para>
/// </remarks>
public sealed class ClassWalk
{
    private const int LevelLimit = 4;
    private const int AskLimit = 64;
    private const int FunctionLimit = 20_000;
    private const int EnumLimit = 20_000;
    private const int HopLimit = 100_000;
    private const int EdgeLimit = AskLimit * 16;

    private readonly IClassSource _source;
    private readonly CancellationToken _cancellationToken;

    // Every name asked, with the class it gave (null: nothing usable); and the classes by the server's spelling, each made once.
    private readonly Dictionary<string, LoadedClass?> _answers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LoadedClass> _classes = new(StringComparer.OrdinalIgnoreCase);

    private bool _limitHit;
    private bool _sawUnknown;

    /// <summary>Starts a walk.</summary>
    /// <param name="source">Where the classes are found.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public ClassWalk(IClassSource source, CancellationToken cancellationToken)
    {
        _source = source ?? NoClassSource.Instance;
        _cancellationToken = cancellationToken;
    }

    // What an arrival at a class shows of it: the public functions (import), all of them (join), or the ones a join adds to
    // what an earlier import of the same class showed.
    private enum Exposure
    {
        PublicOnly,
        Everything,
        Remainder,
    }

    /// <summary>Whether a limit stopped this walk from seeing everything, in any call so far.</summary>
    public bool IsTruncated => _limitHit;

    /// <summary>
    /// Whether everything this walk has met so far, in all its calls, was seen: true only when it was never truncated and every
    /// name it met came back <see cref="ClassState.Readable"/> with a summary (no missing, loading or unreadable class, no
    /// summary that was null, no source that threw, no name too long or blank to ask, no failure of the walk itself). The calls
    /// do their work at once, so after a call this reflects that call too; once false it stays false. A negative conclusion (a
    /// function that a class does not have) needs this to be true.
    /// </summary>
    public bool IsComplete => !_limitHit && !_sawUnknown;

    /// <summary>
    /// The functions of a side that classes bring: depth first, a class before what it imports, then what it joins, in the
    /// order written. A function comes at most once from one class; the same name may come from several classes, and the first
    /// one is the one that counts.
    /// </summary>
    /// <param name="roots">The classes, each with true when it is joined and false when it is imported.</param>
    /// <param name="side">The side of the functions.</param>
    /// <returns>The functions, at most 20 000.</returns>
    public IReadOnlyList<WalkedFunction> Functions(IEnumerable<(string Name, bool Joined)> roots, ScriptSide side)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var collected = new List<WalkedFunction>();
        Guarded(() => Traverse(roots, (root, loaded, exposure) =>
        {
            foreach (FunctionInfo function in loaded.Shown(side, exposure))
            {
                if (collected.Count >= FunctionLimit)
                {
                    _limitHit = true;
                    return false;
                }

                collected.Add(new WalkedFunction(function, loaded.Name, root));
            }

            return true;
        }));

        return collected.AsReadOnly();
    }

    /// <summary>
    /// The first function of a name that classes bring on a side, in the order of <see cref="Functions"/>. Null proves that
    /// the function is not there only when <see cref="IsComplete"/> is true after the call.
    /// </summary>
    /// <param name="roots">The classes, each with true when it is joined and false when it is imported.</param>
    /// <param name="side">The side of the function.</param>
    /// <param name="functionName">The name of the function, compared without case.</param>
    /// <returns>The function with the class that declares it, or null.</returns>
    public WalkedFunction? Find(IEnumerable<(string Name, bool Joined)> roots, ScriptSide side, string functionName)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(functionName))
        {
            return null;
        }

        WalkedFunction? hit = null;
        bool finished = Guarded(() => Traverse(roots, (root, loaded, exposure) =>
        {
            if (loaded.Named(side, functionName, exposure == Exposure.PublicOnly) is not { } function)
            {
                return true;
            }

            hit = new WalkedFunction(function, loaded.Name, root);
            return false;
        }));

        return finished ? hit : null;
    }

    /// <summary>The enums of classes and of what they import and join, each class once.</summary>
    /// <param name="roots">The classes.</param>
    /// <returns>The enums, at most 20 000.</returns>
    public IReadOnlyList<EnumInfo> Enums(IEnumerable<string> roots)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var collected = new List<EnumInfo>();
        if (roots is null)
        {
            return collected.AsReadOnly();
        }

        Guarded(() => Traverse(roots.Select(name => (name, true)), (_, loaded, exposure) =>
        {
            // A class shown again only for its remaining functions has no enums left to give.
            if (exposure == Exposure.Remainder)
            {
                return true;
            }

            foreach (EnumInfo enumeration in loaded.Enums)
            {
                if (collected.Count >= EnumLimit)
                {
                    _limitHit = true;
                    return false;
                }

                collected.Add(enumeration);
            }

            return true;
        }));

        return collected.AsReadOnly();
    }

    // Runs a traversal; a failure that is not this walk's cancellation ends it, keeps what was gathered and makes the walk
    // incomplete. False when it failed.
    private bool Guarded(Action traversal)
    {
        try
        {
            traversal();
            return true;
        }
        catch (Exception exception) when (!(exception is OperationCanceledException && _cancellationToken.IsCancellationRequested))
        {
            _sawUnknown = true;
            return false;
        }
    }

    // Goes through the classes the roots lead to, depth first, from a list of pending hops (the last one added is taken next).
    // A class is shown once; it is gone through again only when a join reaches what an import reached (the handler then sees
    // the remaining functions) or when it is reached at a smaller level (what it leads to may then go deeper). Each root is
    // finished before the next one starts. The handler returns false to end the whole traversal.
    private void Traverse(IEnumerable<(string Name, bool Joined)> roots, Func<string, LoadedClass, Exposure, bool> handler)
    {
        if (roots is null)
        {
            return;
        }

        var reached = new Dictionary<int, Reach>();
        var pending = new List<Hop>();
        int hopsLeft = HopLimit;
        foreach ((string root, bool rootJoined) in roots)
        {
            if (!ClassNames.IsSafe(root))
            {
                _sawUnknown = true;
                continue;
            }

            pending.Add(new Hop(root, rootJoined, 0));
            while (pending.Count > 0)
            {
                Hop hop = pending[^1];
                pending.RemoveAt(pending.Count - 1);
                _cancellationToken.ThrowIfCancellationRequested();
                hopsLeft--;
                if (hopsLeft < 0)
                {
                    _limitHit = true;
                    return;
                }

                if (Answer(hop.Name) is not { } loaded)
                {
                    continue;
                }

                Exposure exposure;
                if (!reached.TryGetValue(loaded.Id, out Reach? reach))
                {
                    reach = new Reach(hop.Joined, hop.Level);
                    reached.Add(loaded.Id, reach);
                    exposure = hop.Joined ? Exposure.Everything : Exposure.PublicOnly;
                }
                else
                {
                    bool widens = hop.Joined && !reach.Joined;
                    if (!widens && hop.Level >= reach.Level)
                    {
                        continue;
                    }

                    reach.Joined |= hop.Joined;
                    reach.Level = Math.Min(reach.Level, hop.Level);
                    if (!widens)
                    {
                        Schedule(loaded, reach.Level, reached, pending);
                        continue;
                    }

                    exposure = Exposure.Remainder;
                }

                if (!handler(root, loaded, exposure))
                {
                    return;
                }

                Schedule(loaded, reach.Level, reached, pending);
            }
        }
    }

    // Adds the hops a class leads to, so that its imports come out before its joins, each in the order written. At the level
    // limit nothing is added; the walk is cut short only if one of them would have brought something not already reached.
    private void Schedule(LoadedClass loaded, int level, Dictionary<int, Reach> reached, List<Hop> pending)
    {
        if (level >= LevelLimit)
        {
            foreach (Edge edge in loaded.Edges)
            {
                if (!_answers.TryGetValue(edge.Target, out LoadedClass? known) || (known is not null && WouldAdd(known, edge, reached)))
                {
                    _limitHit = true;
                    return;
                }
            }

            return;
        }

        for (int index = loaded.Edges.Count - 1; index >= 0; index--)
        {
            pending.Add(new Hop(loaded.Edges[index].Target, loaded.Edges[index].Joined, level + 1));
        }
    }

    private static bool WouldAdd(LoadedClass known, Edge edge, Dictionary<int, Reach> reached) =>
        !reached.TryGetValue(known.Id, out Reach? reach) || (edge.Joined && !reach.Joined);

    // The class a name stands for, asking the source the first time only; null when there is nothing to read. Past the limit
    // of names nothing more is asked and the walk is cut short.
    private LoadedClass? Answer(string name)
    {
        if (_answers.TryGetValue(name, out LoadedClass? known))
        {
            return known;
        }

        if (_answers.Count >= AskLimit)
        {
            _limitHit = true;
            return null;
        }

        LoadedClass? loaded = null;
        try
        {
            ClassLookup lookup = _source.FindClass(name);
            if (lookup is { State: ClassState.Readable, Summary: { } summary })
            {
                string spelled = string.IsNullOrEmpty(lookup.ExactName) ? name : lookup.ExactName;
                if (!_classes.TryGetValue(spelled, out loaded))
                {
                    loaded = new LoadedClass(_classes.Count, spelled, summary);
                    _classes.Add(spelled, loaded);
                }

                // A class whose list of names or functions could not be taken in full is not wholly seen.
                _sawUnknown |= loaded.Partial;
            }
        }
        catch (Exception exception) when (!(exception is OperationCanceledException && _cancellationToken.IsCancellationRequested))
        {
            loaded = null;
        }

        _cancellationToken.ThrowIfCancellationRequested();
        _sawUnknown |= loaded is null;
        _answers[name] = loaded;
        return loaded;
    }

    // A pending step of the traversal: a name to go to, whether it is joined, and its level below the roots.
    private readonly record struct Hop(string Name, bool Joined, int Level);

    // A name a class leads to, and whether the class joins it (true) or imports it.
    private readonly record struct Edge(string Target, bool Joined);

    // How a class was reached in one traversal: joined at least once, and the smallest level.
    private sealed class Reach(bool joined, int level)
    {
        public bool Joined { get; set; } = joined;

        public int Level { get; set; } = level;
    }

    // A class as the walk uses it: what it leads to and, per side, its functions (the first of each name).
    private sealed class LoadedClass
    {
        private readonly IReadOnlyList<FunctionInfo> _declared;
        private FunctionTable? _server;
        private FunctionTable? _client;

        public LoadedClass(int id, string name, ClassSummary summary)
        {
            Id = id;
            Name = name;
            _declared = summary.Functions ?? [];
            Enums = summary.Enums ?? [];

            var edges = new List<Edge>();
            bool partial = Gather(summary.Imports, joined: false, edges);
            partial |= Gather(summary.Joins, joined: true, edges);
            Edges = edges;

            // A model keeps at most this many functions, so a class that has that many may have had more.
            Partial = partial || _declared.Count >= FunctionLimit;
        }

        public int Id { get; }

        public string Name { get; }

        public bool Partial { get; }

        public IReadOnlyList<EnumInfo> Enums { get; }

        public IReadOnlyList<Edge> Edges { get; }

        public IEnumerable<FunctionInfo> Shown(ScriptSide side, Exposure exposure)
        {
            FunctionTable table = TableOf(side);
            return exposure switch
            {
                Exposure.PublicOnly => table.PublicOnes,
                Exposure.Everything => table.AllOnes,
                _ => table.AllOnes.Where(function => !table.PublicByName.ContainsKey(function.Name)),
            };
        }

        public FunctionInfo? Named(ScriptSide side, string name, bool publicOnly)
        {
            FunctionTable table = TableOf(side);
            return (publicOnly ? table.PublicByName : table.AllByName).GetValueOrDefault(name);
        }

        // Takes the names of one list (each once, without case; at most EdgeLimit of them are looked at). True when the list
        // cannot be taken in full: it is longer, or it holds a name that may never be asked, which is left out.
        private static bool Gather(IReadOnlyList<string>? names, bool joined, List<Edge> into)
        {
            if (names is null)
            {
                return false;
            }

            bool incomplete = names.Count > EdgeLimit;
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int looked = Math.Min(names.Count, EdgeLimit);
            for (int index = 0; index < looked; index++)
            {
                string name = names[index];
                if (!ClassNames.IsSafe(name))
                {
                    incomplete = true;
                    continue;
                }

                if (taken.Add(name))
                {
                    into.Add(new Edge(name, joined));
                }
            }

            return incomplete;
        }

        private FunctionTable TableOf(ScriptSide side) =>
            side == ScriptSide.Client ? _client ??= new FunctionTable(_declared, side) : _server ??= new FunctionTable(_declared, side);
    }

    // The functions of one side of a class: in the order written, the first of each name, and the first public one of each name.
    private sealed class FunctionTable
    {
        public FunctionTable(IReadOnlyList<FunctionInfo> declared, ScriptSide side)
        {
            int looked = Math.Min(declared.Count, FunctionLimit);
            for (int index = 0; index < looked; index++)
            {
                FunctionInfo? function = declared[index];
                if (function is null || function.Side != side || string.IsNullOrEmpty(function.Name))
                {
                    continue;
                }

                if (AllByName.TryAdd(function.Name, function))
                {
                    AllOnes.Add(function);
                }

                if (function.Visibility == FunctionVisibility.Public && PublicByName.TryAdd(function.Name, function))
                {
                    PublicOnes.Add(function);
                }
            }
        }

        public List<FunctionInfo> AllOnes { get; } = [];

        public List<FunctionInfo> PublicOnes { get; } = [];

        public Dictionary<string, FunctionInfo> AllByName { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, FunctionInfo> PublicByName { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}

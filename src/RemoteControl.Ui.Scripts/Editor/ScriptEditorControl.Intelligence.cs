using Avalonia.Threading;
using AvaloniaEdit.Document;
using RemoteControl.Core;
using RemoteControl.Scripting;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;
using RemoteControl.Ui.Common;
using RemoteControl.Ui.Scripts.Intelligence;

namespace RemoteControl.Ui.Scripts;

// The script intelligence in the editor: the model of the text (built in the background, keyed by the version of the text), the
// context the completion, hover, signature help, navigation and analysis read, the classes of the server, the inline parameter
// names and the options that turn each part off.
//
// Threads. Everything here runs on the UI thread except the body of one analysis (Analyse), which gets only immutable things:
// the text, the model of that text when one is known, a ClassIndexSnapshot (never the live ServerClassIndex), a frozen copy of
// the names of the game, and the API set. What a snapshot could not answer is requested afterwards on the UI thread
// (RequestMissing). Completion, hover, signature help and navigation are single requests on the UI thread, so they read the live
// index, which answers at once from what it holds (an open window, a text the session's list already has) and starts reading
// what it lacks. The table of use counts (CompletionUsage, not thread-safe) is read only by the completion, on the UI thread, and
// counted there when a proposal is accepted.
public sealed partial class ScriptEditorControl
{
    /// <summary>
    /// The longest text whose model a request that comes from typing, a timer or the pointer (the list while typing, the members
    /// after a dot, the signature help, the hover, a change of the classes) builds at once on the UI thread when the background
    /// analysis has not built the model of this version yet: about 1 ms. A longer text uses the older engines for that request
    /// until the background model arrives (an open list is then asked again).
    /// </summary>
    internal const int TypingModelCharacters = 16 * 1024;

    /// <summary>
    /// The longest text whose model a request the user made on purpose (Ctrl+Space, F12, Shift+F12, Ctrl+click, a definition shown
    /// in another window) builds at once on the UI thread: about 5 ms, once. A longer text gets the older completion, or a status
    /// that the script is still being analysed, until the background model arrives.
    /// </summary>
    internal const int ExplicitModelCharacters = 128 * 1024;

    // How long the editor waits after the class source told a change before it asks again (a burst is one change).
    private const int ClassesSettleMilliseconds = 120;

    // The most class names the editor asks the index to read early after an analysis.
    private const int MaxPrefetch = 64;

    private readonly DispatcherTimer _classesTimer;
    private readonly ParameterHintGenerator _hintGenerator = new();
    private readonly UsagesPopup _usages;
    private IClassSource? _classSource;
    private IClassSource? _subscribedClasses;
    private ScriptModel? _model;
    private long _modelVersion = -1;
    private CancellationTokenSource? _analysisCancel;
    private CompletionTrigger _completionTrigger = CompletionTrigger.UserRequested;
    private bool _completionWithoutModel;
    private bool _dotPending;

    // The caret right after a dot (or "::") typed while the model of the text was not known; the members are proposed there when
    // the background model arrives and the caret has not moved. -1 for none.
    private int _dotAwaitingModel = -1;
    private bool _shutDown;

    /// <summary>
    /// Where the classes, weapons and NPCs of the server are read (the session's <see cref="ServerClassIndex"/>); null reads none.
    /// Named so because <c>Classes</c> is taken by Avalonia's style classes. Its <see cref="IClassSource.Changed"/> makes the editor
    /// ask again (open popups, analysis) while the editor is shown; an index is read through its snapshots only.
    /// </summary>
    internal IClassSource? ClassSource
    {
        get => _classSource;
        set
        {
            if (ReferenceEquals(_classSource, value)) return;
            UnsubscribeClasses();
            _classSource = value;
            SubscribeClasses();
        }
    }

    /// <summary>The players, weapons, NPCs and levels the editor offers; null offers the players of <see cref="PlayerSource"/>.</summary>
    internal IGameNames? Names { get; set; }

    /// <summary>The shared table of how often each proposal was chosen (read and counted on the UI thread); null counts nothing.</summary>
    internal CompletionUsage? Usage { get; set; }

    /// <summary>Raised when Ctrl+click, F12 or a place in the usages list leads to another script; the window opens it.</summary>
    internal event EventHandler<DefinitionTarget>? DefinitionRequested;

    /// <summary>Raised with a short text when navigation found nothing and says why, and with an empty text when it found something.</summary>
    internal event EventHandler<string>? NavigationStatusChanged;

    /// <summary>The scripts searched for usages besides this one (the open ones and the classes read so far); null searches this one only.</summary>
    internal Func<IReadOnlyList<ScriptText>>? ScriptsForUsages { get; set; }

    /// <summary>What this script is for navigation and usages: its kind and name (a script that is none of them has an empty name).</summary>
    internal (DefinitionKind Kind, string Name) ScriptIdentity { get; set; } = (DefinitionKind.ScriptSymbol, string.Empty);

    /// <summary>The model of the text as it is now, or null when none was built for this version (tests).</summary>
    internal ScriptModel? CurrentModel => _model is not null && _modelVersion == _version ? _model : null;

    /// <summary>How many models a request built on the UI thread (tests).</summary>
    internal int UiThreadModelBuilds { get; private set; }

    /// <summary>How many analyses started (tests).</summary>
    internal int AnalysisRuns { get; private set; }

    /// <summary>The inline parameter names (tests).</summary>
    internal ParameterHintGenerator HintGenerator => _hintGenerator;

    /// <summary>Whether the inline parameter names are drawn (the option is on and the text is analysed).</summary>
    internal bool AreParameterHintsShown => _editor.TextArea.TextView.ElementGenerators.Contains(_hintGenerator);

    /// <summary>Whether the open completion list shows types and the preview strip.</summary>
    internal bool IsCompletionDetailsShown => _completionPopup.IsOpen && _completionView.Strip.IsVisible;

    /// <summary>The last text navigation gave (empty after it found something).</summary>
    internal string NavigationStatus { get; private set; } = string.Empty;

    /// <summary>
    /// Ends the editor for good (its window closed): stops its timers and the analysis, unsubscribes from the class source and
    /// the options, and ignores whatever arrives later.
    /// </summary>
    internal void Shutdown()
    {
        if (_shutDown) return;
        _shutDown = true;
        Detach();
        UnwatchLinkWindow();
        HideLink();
        UnsubscribeClasses();
        _analysisTimer.Stop();
        _classesTimer.Stop();
        _completionTimer.Stop();
        _hoverTimer.Stop();
        _signatureTimer.Stop();
        _foldTimer.Stop();
        _folding.Detach();
        CancelAnalysis();
        _usagesCancel?.Cancel();
        _usagesCancel = null;
        HidePopups();
        _editor.TextArea.TextView.ElementGenerators.Remove(_hintGenerator);
        _hintGenerator.Hints = [];
    }

    // ---- options ------------------------------------------------------------------------------------------------------------

    private RcOptions CurrentOptions => _services?.Options.Current ?? RcOptions.Defaults;

    // Each part of the intelligence: on only with the language service on (CompletionEnabled: lsp, a script, not too large) and
    // its own option on.
    private bool PartOn(Func<RcOptions, bool> option) => !_shutDown && CompletionEnabled && option(CurrentOptions);

    private bool UseContext => PartOn(static o => o.LspContext);

    private bool UseFinders => PartOn(static o => o.LspFinders);

    private bool UseHover => PartOn(static o => o.LspHover);

    private bool UseSignature => PartOn(static o => o.LspSignature);

    private bool UseClasses => PartOn(static o => o.LspClasses);

    private bool UseReferences => PartOn(static o => o.LspReferences);

    private bool UseDefinition => PartOn(static o => o.LspDefinition);

    private bool UseUsages => PartOn(static o => o.LspUsages);

    private bool UseUsageRanking => PartOn(static o => o.LspUsageRanking);

    private bool UseDetails => PartOn(static o => o.LspDetails);

    private bool UseHints => PartOn(static o => o.LspParameterHints);

    private void ApplyParameterHintsOption()
    {
        var generators = _editor.TextArea.TextView.ElementGenerators;
        if (UseHints)
        {
            if (!generators.Contains(_hintGenerator)) generators.Add(_hintGenerator);
            return;
        }
        generators.Remove(_hintGenerator);
        _hintGenerator.Hints = [];
    }

    // ---- the class source ---------------------------------------------------------------------------------------------------

    // Listens to the class source only while the classes option is on (ApplyOptions follows the option both ways).
    private void SubscribeClasses()
    {
        if (!_attached || _shutDown || _classSource is null || _subscribedClasses is not null || !UseClasses) return;
        _classSource.Changed += OnClassesChanged;
        _subscribedClasses = _classSource;
    }

    private void UnsubscribeClasses()
    {
        if (_subscribedClasses is null) return;
        _subscribedClasses.Changed -= OnClassesChanged;
        _subscribedClasses = null;
    }

    // A change of what the class source knows: once the burst is over, open popups are asked again and the text is analysed
    // again (reference warnings appear or go, hints follow). Another thread's change is brought to the UI thread first.
    private void OnClassesChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnClassesChanged(sender, e));
            return;
        }
        UiSafe.Run(() =>
        {
            if (_shutDown || !_attached || !ReferenceEquals(sender, _subscribedClasses)) return;
            _classesTimer.Stop();
            _classesTimer.Start();
        }, "classes changed");
    }

    private void OnClassesSettled()
    {
        if (_shutDown || !_attached || !CompletionEnabled) return;
        if (_completionPopup.IsOpen) Propose(_completionTrigger);
        if (_signaturePopup.IsOpen) UpdateSignature();
        ResumeGoTo();
        ScheduleAnalysis(EditorLimits.AnalysisDelayMilliseconds);
    }

    // The class source as a request on the UI thread reads it: none with the option off, else the source itself.
    private IClassSource ClassesNow() => !UseClasses || _classSource is null ? NoClassSource.Instance : _classSource;

    // The class source as the analysis reads it on its thread: an index through its frozen snapshot.
    private IClassSource ClassesForAnalysis()
    {
        IClassSource classes = ClassesNow();
        return classes is ServerClassIndex index ? index.Snapshot() : classes;
    }

    // Hands what a snapshot could not answer back to the index, which starts reading it (each script once).
    private void HandBack(IClassSource? classes)
    {
        if (classes is ClassIndexSnapshot snapshot && _classSource is ServerClassIndex index && !_shutDown) index.RequestMissing(snapshot);
    }

    // The names of the game for a request: the session's, else the players of PlayerSource; without the finders option only the
    // players (what the editor always offered inside strings).
    private IGameNames NamesNow()
    {
        IGameNames names = Names ?? (PlayerSource is { } players ? new PlayerNames(players) : NoGameNames.Instance);
        return UseFinders ? names : new PlayersOnly(names);
    }

    // ---- the model --------------------------------------------------------------------------------------------------------------

    // The model of the text now: the analysis's when it is of this version, else built at once for a text short enough for the kind
    // of request (TypingModelCharacters, or ExplicitModelCharacters for a request the user made); null for a longer text (the
    // request then uses the old engines, and the analysis, already scheduled by the edit, builds it in the background).
    private ScriptModel? ModelNow(bool explicitRequest)
    {
        if (CurrentModel is { } current) return current;
        string text = Text;
        int limit = explicitRequest ? ExplicitModelCharacters : TypingModelCharacters;
        if (text.Length > limit || EditorLimits.IsLargeContent(text)) return null;
        _model = ScriptModel.Build(text);
        _modelVersion = _version;
        UiThreadModelBuilds++;
        return _model;
    }

    // What a request on the UI thread reads; null when the intelligence is off or there is no model of this text yet.
    private IntelligenceContext? ContextNow(bool explicitRequest = false)
    {
        if (_shutDown || !CompletionEnabled || ModelNow(explicitRequest) is not { } model) return null;
        return new IntelligenceContext(model, ApiDefinitionCatalog.Current, ClassesNow(), NamesNow(), UseUsageRanking ? Usage : null);
    }

    private void ForgetAnalysis()
    {
        CancelAnalysis();
        _model = null;
        _modelVersion = -1;
        if (_hintGenerator.Hints.Count > 0)
        {
            _hintGenerator.Hints = [];
            _editor.TextArea.TextView.Redraw();
        }
    }

    private void CancelAnalysis()
    {
        _analysisCancel?.Cancel();
        _analysisCancel = null;
    }

    // ---- completion ---------------------------------------------------------------------------------------------------------------

    // After a typed dot: the members the completion by context knows; nothing (not the old list of every name) when it has none.
    private void ProposeAfterDot()
    {
        _dotAwaitingModel = -1;
        if (!UseContext) return;
        IntelligenceContext? context = ContextNow();
        if (context is null)
        {
            // A text too long to build its model while typing: the members come when the analysis has built it.
            if (CompletionEnabled && !_shutDown) _dotAwaitingModel = _editor.CaretOffset;
            return;
        }
        CompletionResult? result = null;
        try
        {
            result = ScriptIntelligence.Complete(context, _editor.CaretOffset, CompletionTrigger.UserRequested);
        }
        catch (Exception exception)
        {
            UiSafe.Log.Warn("The members after a dot could not be proposed.", exception);
        }
        if (result is null || result.Items.Count == 0) return;
        _completionWithoutModel = false;
        ShowCompletion(result, CompletionTrigger.UserRequested);
    }

    private bool IsRightAfterMemberTrigger(int caret)
    {
        TextDocument document = _editor.Document;
        if (caret < 1 || caret > document.TextLength) return false;
        char last = document.GetCharAt(caret - 1);
        return last == '.' || (last == ':' && caret >= 2 && document.GetCharAt(caret - 2) == ':');
    }

    private void RecordUse(CompletionItem item)
    {
        if (UseUsageRanking && Usage is { } usage && item.UsageKey is { Length: > 0 } key) usage.Record(key);
    }

    // ---- the analysis -------------------------------------------------------------------------------------------------------------

    /// <summary>What one analysis found, for one version of the text.</summary>
    private sealed record AnalysisResult(LocalSymbols? Symbols, ScriptModel? Model, IReadOnlyList<Diagnostic>? Diagnostics, IReadOnlyList<ParameterHint>? Hints);

    // One pass, after the pause the edits leave (and after a change of the classes): the script's symbols, its model, the
    // diagnostics with the reference warnings, and the inline parameter names, all in the background on the text of one version.
    // A result for an older version, a cancelled pass or an editor shut down meanwhile is dropped.
    private async Task RunAnalysisAsync()
    {
        _pendingBulkBytes = 0;
        _pendingBulkLines = 0;
        bool diagnostics = DiagnosticsEnabled;
        bool intelligence = CompletionEnabled;
        if (!diagnostics) ClearDiagnostics();
        if (_shutDown || (!diagnostics && !intelligence)) return;
        AnalysisRuns++;
        CancelAnalysis();
        using var cancel = new CancellationTokenSource();
        _analysisCancel = cancel;
        CancellationToken token = cancel.Token;

        string text = Text;
        long version = _version;
        ScriptModel? known = CurrentModel;
        bool lsp = CurrentOptions.Lsp;
        DiagnosticsOptions options = DiagnosticsOptions.ForDefinitions(ApiDefinitionCatalog.IsLoaded ? ApiDefinitionCatalog.Current : null, lsp);
        bool references = diagnostics && UseReferences;
        bool hints = UseHints;
        IClassSource classes = intelligence && (references || hints) ? ClassesForAnalysis() : NoClassSource.Instance;
        IGameNames names = intelligence && hints ? FrozenNames.Of(NamesNow()) : NoGameNames.Instance;
        ApiDefinitionSet api = ApiDefinitionCatalog.Current;
        Func<string, DiagnosticsOptions, IReadOnlyList<Diagnostic>> analyze = Analyzer;

        AnalysisResult? result = null;
        try
        {
            result = await Task.Run(() => Analyse(text, known, intelligence, diagnostics ? analyze : null, options, references, hints, api, classes, names, token), token)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            result = null;
        }
        finally
        {
            if (ReferenceEquals(_analysisCancel, cancel)) _analysisCancel = null;
            // What the snapshot lacked is read now, even when the result is dropped: the next analysis will need it too.
            HandBack(classes);
        }

        if (result is null || token.IsCancellationRequested || version != _version || _shutDown) return;
        Apply(result, version, diagnostics);
    }

    // The body of an analysis, on a background thread: only immutable things and snapshots are read here.
    private static AnalysisResult Analyse(string text, ScriptModel? known, bool intelligence, Func<string, DiagnosticsOptions, IReadOnlyList<Diagnostic>>? analyze,
        DiagnosticsOptions options, bool references, bool hints, ApiDefinitionSet api, IClassSource classes, IGameNames names, CancellationToken token)
    {
        LocalSymbols? symbols = intelligence ? LocalSymbols.Extract(text) : null;
        token.ThrowIfCancellationRequested();
        ScriptModel? model = intelligence && !EditorLimits.IsLargeContent(text) ? known ?? ScriptModel.Build(text, token) : null;
        IntelligenceContext? context = model is null ? null : new IntelligenceContext(model, api, classes, names);
        IReadOnlyList<Diagnostic>? found = analyze?.Invoke(text, references && context is not null ? options with { References = context } : options);
        token.ThrowIfCancellationRequested();
        IReadOnlyList<ParameterHint>? computed = hints && context is not null ? ParameterHints.Compute(context, token) : null;
        return new AnalysisResult(symbols, model, found, computed);
    }

    private void Apply(AnalysisResult result, long version, bool diagnostics)
    {
        if (result.Symbols is { } symbols) _symbols = symbols;
        if (result.Model is { } model)
        {
            _model = model;
            _modelVersion = version;
            Prefetch(model);
        }

        if (diagnostics && DiagnosticsEnabled && result.Diagnostics is { } found)
        {
            _diagnostics = found;
            _diagnosticsRenderer.Diagnostics = found;
            _minimap.Diagnostics = found;
            _editor.TextArea.TextView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Selection);
            DiagnosticsChanged?.Invoke(this, EventArgs.Empty);
        }

        IReadOnlyList<ParameterHint> hints = UseHints ? result.Hints ?? [] : [];
        if (!hints.SequenceEqual(_hintGenerator.Hints))
        {
            _hintGenerator.Hints = hints;
            _editor.TextArea.TextView.Redraw();
        }

        // A list shown with the old proposals while the model was missing is asked again now that there is one.
        if (_completionWithoutModel && _completionPopup.IsOpen && result.Model is not null) Propose(_completionTrigger);

        // A dot typed while the model was missing: its members, if the caret is still right after it.
        int afterDot = _dotAwaitingModel;
        _dotAwaitingModel = -1;
        if (afterDot >= 0 && result.Model is not null && _editor.CaretOffset == afterDot && IsRightAfterMemberTrigger(afterDot)) ProposeAfterDot();
    }

    // Asks the index early for the classes the script imports and joins (names that may be asked only); a "Class::" name reaches
    // it through the reference checks' snapshot. The name after "new" is not prefetched and the reference checks do not look at it
    // (the server's "new" makes no class); only a hover or F12 on it asks the index.
    private void Prefetch(ScriptModel model)
    {
        if (!UseClasses || _classSource is not ServerClassIndex index) return;
        string[] names = model.Joins
            .Select(join => join.ClassName)
            .Where(ClassNames.IsSafe)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxPrefetch)
            .ToArray();
        if (names.Length > 0) index.Prefetch(names);
    }

    // ---- names of the game ------------------------------------------------------------------------------------------------------

    /// <summary>The players of <see cref="PlayerSource"/> as names of the game (read when asked, never throwing).</summary>
    private sealed class PlayerNames(Func<IReadOnlyList<OnlinePlayer>> source) : IGameNames
    {
        public IReadOnlyList<OnlinePlayer> Players
        {
            get
            {
                try
                {
                    return source() ?? [];
                }
                catch (Exception exception)
                {
                    UiSafe.Log.Warn("The players for autocomplete could not be read.", exception);
                    return [];
                }
            }
        }

        public IReadOnlyList<string> Weapons => [];

        public IReadOnlyList<string> Npcs => [];

        public IReadOnlyList<string> Levels => [];
    }

    /// <summary>Only the players of other names: the finder names are off.</summary>
    private sealed class PlayersOnly(IGameNames names) : IGameNames
    {
        public IReadOnlyList<OnlinePlayer> Players => names.Players;

        public IReadOnlyList<string> Weapons => [];

        public IReadOnlyList<string> Npcs => [];

        public IReadOnlyList<string> Levels => [];
    }

    /// <summary>A frozen copy of names of the game, taken on the UI thread, safe to read from the analysis's thread.</summary>
    private sealed record FrozenNames(IReadOnlyList<OnlinePlayer> Players, IReadOnlyList<string> Weapons, IReadOnlyList<string> Npcs, IReadOnlyList<string> Levels)
        : IGameNames
    {
        public static FrozenNames Of(IGameNames names) => new([.. names.Players], [.. names.Weapons], [.. names.Npcs], [.. names.Levels]);
    }
}

namespace RemoteControl.Scripting.Semantics;

/// <summary>The part of a script a place belongs to: the server part, or the client part after <c>//#CLIENTSIDE</c>.</summary>
public enum ScriptSide
{
    /// <summary>Run by the server: everything before the <c>//#CLIENTSIDE</c> line.</summary>
    Server,

    /// <summary>Run by the client: everything from the <c>//#CLIENTSIDE</c> line on.</summary>
    Client,
}

/// <summary>How a function was declared, read from the word right before <c>function</c>.</summary>
public enum FunctionVisibility
{
    /// <summary>Neither <c>public</c> nor <c>private</c> right before <c>function</c>.</summary>
    Implicit,

    /// <summary><c>public function</c>: other scripts may call it.</summary>
    Public,

    /// <summary><c>private function</c>.</summary>
    Private,
}

/// <summary>The kind of a block that changes what names mean inside it.</summary>
public enum ScopeKind
{
    /// <summary>The whole script.</summary>
    Script,

    /// <summary>The body of a named function.</summary>
    Function,

    /// <summary>The body of a <c>with (expression)</c> statement.</summary>
    With,

    /// <summary>The body of a <c>new GuiSomething(...) { }</c> expression.</summary>
    Gui,
}

/// <summary>A named function of a script.</summary>
/// <param name="Name">The name as written.</param>
/// <param name="Parameters">The parameter names, in order.</param>
/// <param name="Start">Offset of the <c>function</c> keyword.</param>
/// <param name="NameStart">Offset of the name.</param>
/// <param name="End">Offset after the closing brace of the body, or after the header when there is no body.</param>
/// <param name="BodyStart">Offset of the opening brace of the body, or -1 when there is no body yet.</param>
/// <param name="BodyEnd">Offset after the closing brace (the end of the text while the body is not closed), or -1 without a body.</param>
/// <param name="Visibility">The word right before <c>function</c>.</param>
/// <param name="Side">The part of the script the name is in.</param>
/// <param name="Doc">The <c>/** */</c> comment right before the declaration, or <see cref="JsDoc.Empty"/>.</param>
public sealed record FunctionInfo(
    string Name,
    IReadOnlyList<string> Parameters,
    int Start,
    int NameStart,
    int End,
    int BodyStart,
    int BodyEnd,
    FunctionVisibility Visibility,
    ScriptSide Side,
    JsDoc Doc);

/// <summary>A member of an enum.</summary>
/// <param name="Name">The name as written.</param>
/// <param name="Value">The text after <c>=</c>, trimmed, or null when the member has no value.</param>
public sealed record EnumMember(string Name, string? Value);

/// <summary>An <c>enum</c> with at least one member.</summary>
/// <param name="Name">The name, or an empty text for <c>enum { ... }</c>.</param>
/// <param name="NameStart">Offset of the name, or of the <c>enum</c> keyword when there is no name.</param>
/// <param name="Members">The members, in order.</param>
/// <param name="Side">
/// The part of the script the enum is declared in. The server compiles each part on its own, so the enum is known only there.
/// </param>
public sealed record EnumInfo(string Name, int NameStart, IReadOnlyList<EnumMember> Members, ScriptSide Side = ScriptSide.Server);

/// <summary>
/// A constant of a script, <c>const NAME = value;</c>. The server puts the value where the name is written, from the declaration on
/// (a use before it is an ordinary variable), in the part of the script it is declared in only, and with the case it is declared with.
/// </summary>
/// <param name="Name">The name as written.</param>
/// <param name="NameStart">Offset of the name.</param>
/// <param name="End">Offset after the declaration: after its <c>;</c>, or after the value when the <c>;</c> is missing.</param>
/// <param name="Value">The text of the value, trimmed (at most 512 characters).</param>
/// <param name="Literal">The value as written when it is one literal (a number, maybe negative, a string, <c>true</c>, <c>false</c> or <c>null</c>); otherwise null.</param>
/// <param name="Type">The type of a literal value: <c>number</c>, <c>string</c>, <c>bool</c> or <c>null</c>; an empty text for any other value.</param>
/// <param name="Side">The part of the script the constant is declared in.</param>
/// <param name="Doc">
/// The documentation: the text of the <c>/** */</c> comment right before the declaration, or of the <c>//</c> comment lines right
/// above it; an empty text without one.
/// </param>
public sealed record ConstantInfo(string Name, int NameStart, int End, string Value, string? Literal, string Type, ScriptSide Side, string Doc);

/// <summary>
/// A block of a script. A block that is closed holds the offsets after its opening brace up to its closing brace; a block that
/// is not closed yet reaches the end of the text, which it then holds too.
/// </summary>
/// <param name="Kind">What the block is.</param>
/// <param name="Start">Offset of the opening brace (0 for the script).</param>
/// <param name="End">Offset after the closing brace, or the length of the text when it is not closed.</param>
/// <param name="Key">
/// What names the block: <c>script</c>, <c>fn:</c> and the index in <see cref="ScriptModel.Functions"/>, <c>with:</c> or
/// <c>gui:</c> and <paramref name="Start"/>.
/// </param>
/// <param name="Receiver">For a <c>with</c> block, the text of its expression; otherwise an empty text.</param>
/// <param name="TypeName">For a Gui block, the Gui class as written; otherwise an empty text.</param>
public sealed record ScopeBlock(ScopeKind Kind, int Start, int End, string Key, string Receiver, string TypeName);

/// <summary>An <c>import</c> of a class, or a <c>join("...")</c> call.</summary>
/// <param name="ClassName">The class, as written.</param>
/// <param name="IsImport">True for <c>import</c>, false for <c>join</c>.</param>
/// <param name="OwnerKey">
/// The <see cref="ScopeBlock.Key"/> of what the class joins. For an import, a bare <c>join</c> and <c>this.join</c>: the innermost
/// <c>with</c> or Gui block around it, else <c>script</c> (a function body is not an object of its own). <c>script</c> for
/// <c>thiso.join</c>. For <c>variable.join</c>: the function around it (or <c>script</c>).
/// </param>
/// <param name="Receiver">The text before <c>.join</c>, such as <c>temp.o</c>; an empty text without one and for <c>this</c> and <c>thiso</c>.</param>
/// <param name="Start">Offset of the class name (inside the quotes of a string).</param>
/// <param name="Length">Length of the class name in the text.</param>
public sealed record JoinInfo(string ClassName, bool IsImport, string OwnerKey, string Receiver, int Start, int Length);

/// <summary>
/// What one script declares, read from its text alone: functions, enums, the blocks that change what names mean, imports and
/// joins, where the client part starts, and the members of its variables with their types. It is built from one reading of the
/// tokens, in time linear in the text, by
/// <see cref="Build"/>, and does not change afterwards, so it can be built on one thread and read on another.
/// </summary>
/// <remarks>Offsets count UTF-16 code units. Words of the language (<c>public</c>, <c>join</c>, <c>import</c>, <c>Gui</c>) compare without case.</remarks>
public sealed partial class ScriptModel
{
    /// <summary>The most blocks kept, the script included.</summary>
    internal const int MaxScopes = 4096;

    /// <summary>The most functions kept.</summary>
    internal const int MaxFunctions = 20_000;

    private const string ScriptKey = "script";

    private readonly ScopeBlock _script;
    private IReadOnlyList<FunctionInfo> _functions = [];
    private IReadOnlyList<EnumInfo> _enums = [];
    private IReadOnlyList<ConstantInfo> _constants = [];
    private IReadOnlyList<ScopeBlock> _scopes;
    private IReadOnlyList<JoinInfo> _joins = [];

    // For each block, the index of the block around it (-1 for the script) and whether it is closed.
    private int[] _scopeParents = [-1];
    private bool[] _scopeClosed = [true];

    // The functions that have a body, by the start of the body; for each, the index (in this list) of the one around it.
    private int[] _bodies = [];
    private int[] _bodyParents = [];
    private bool[] _bodyClosed = [];

    private ScriptModel(string text)
    {
        Text = text;
        ClientOffset = ClientMarkerLine(text);
        _script = new ScopeBlock(ScopeKind.Script, 0, text.Length, ScriptKey, string.Empty, string.Empty);
        _scopes = new[] { _script }.AsReadOnly();
    }

    /// <summary>The text the model was built from.</summary>
    public string Text { get; }

    /// <summary>The named functions, in the order written; at most 20 000.</summary>
    public IReadOnlyList<FunctionInfo> Functions => _functions;

    /// <summary>The enums that have members, in the order written.</summary>
    public IReadOnlyList<EnumInfo> Enums => _enums;

    /// <summary>The constants, in the order written (a name declared again is listed again); at most 20 000.</summary>
    public IReadOnlyList<ConstantInfo> Constants => _constants;

    /// <summary>The blocks by their start: the script first, then function, <c>with</c> and Gui blocks; at most 4096.</summary>
    public IReadOnlyList<ScopeBlock> Scopes => _scopes;

    /// <summary>The imports and joins, in the order written.</summary>
    public IReadOnlyList<JoinInfo> Joins => _joins;

    /// <summary>
    /// Whether the model holds everything the text declares: false when the text was too large to analyse, when reading it failed
    /// (the model is then empty), or when the cap of functions was reached (what came after is not known). A conclusion that a
    /// function is not there needs this to be true.
    /// </summary>
    public bool IsComplete { get; private set; } = true;

    /// <summary>Offset of the first line that starts with <c>//#CLIENTSIDE</c> (without case, after spaces), or -1.</summary>
    public int ClientOffset { get; }

    /// <summary>
    /// Builds the model of a script. Text of <see cref="EditorLimits.LargeContentBytes"/> or more is not analysed: its model has
    /// only the script block. Code that is still being typed is read as far as it is recognisable.
    /// </summary>
    /// <param name="text">The script.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>The model. It never throws except <see cref="OperationCanceledException"/>.</returns>
    public static ScriptModel Build(string text, CancellationToken cancellationToken = default)
    {
        text ??= string.Empty;
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var model = new ScriptModel(text);
            if (EditorLimits.IsLargeContent(text))
            {
                model.IsComplete = false;
                return model;
            }

            List<Gs2Token> tokens = Gs2Tokenizer.Tokenize(text, new DiagnosticSink(text));
            cancellationToken.ThrowIfCancellationRequested();

            // Each part reads the same tokens; a later part may use what an earlier one found.
            model.ReadStructure(tokens, cancellationToken);
            model.ReadImportedTypes();
            model.ReadMembers(tokens, cancellationToken);

            // At the cap the reader stopped taking functions: whether more followed is not known.
            model.IsComplete = model._functions.Count < MaxFunctions;
            return model;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return new ScriptModel(text) { IsComplete = false };
        }
    }

    /// <summary>The part of the script an offset is in.</summary>
    /// <param name="offset">An offset in the text.</param>
    /// <returns><see cref="ScriptSide.Client"/> from <see cref="ClientOffset"/> on, else <see cref="ScriptSide.Server"/>.</returns>
    public ScriptSide SideAt(int offset) => ClientOffset < 0 || offset < ClientOffset ? ScriptSide.Server : ScriptSide.Client;

    /// <summary>The innermost function whose body holds an offset.</summary>
    /// <param name="offset">An offset in the text.</param>
    /// <returns>The function, or null outside every function body.</returns>
    public FunctionInfo? FunctionAt(int offset)
    {
        int index = FunctionIndexAt(offset);
        return index < 0 ? null : _functions[index];
    }

    /// <summary>The innermost block that holds an offset.</summary>
    /// <param name="offset">An offset in the text.</param>
    /// <returns>The block, or the script block when no other holds it.</returns>
    public ScopeBlock ScopeAt(int offset) => _scopes[ScopeIndexAt(offset)];

    /// <summary>The index in <see cref="Scopes"/> of the innermost block that holds an offset (0, the script, when none does).</summary>
    internal int ScopeIndexAt(int offset)
    {
        int index = LastStartBefore(_scopes.Count, i => _scopes[i].Start, offset, 1);
        while (index > 0 && !Holds(_scopes[index].Start, _scopes[index].End, _scopeClosed[index], offset))
        {
            index = _scopeParents[index];
        }

        return Math.Max(index, 0);
    }

    /// <summary>The index in <see cref="Scopes"/> of the block around a block, or -1 for the script.</summary>
    internal int ScopeParent(int index) => _scopeParents[index];

    /// <summary>The index in <see cref="Functions"/> of the innermost function whose body holds an offset, or -1.</summary>
    internal int FunctionIndexAt(int offset)
    {
        int index = LastStartBefore(_bodies.Length, i => _functions[_bodies[i]].BodyStart, offset, 0);
        while (index >= 0)
        {
            FunctionInfo function = _functions[_bodies[index]];
            if (Holds(function.BodyStart, function.BodyEnd, _bodyClosed[index], offset))
            {
                return _bodies[index];
            }

            index = _bodyParents[index];
        }

        return -1;
    }

    private static bool Holds(int start, int end, bool closed, int offset) =>
        offset > start && (offset < end || (!closed && offset == end));

    // The last index from "first" whose start is before the offset, or first - 1.
    private static int LastStartBefore(int count, Func<int, int> startOf, int offset, int first)
    {
        int low = first;
        int high = count - 1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            if (startOf(middle) < offset)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return high;
    }

    // The start of the first line whose first visible characters are //#CLIENTSIDE (any case). Lines end at \n, \r or \r\n;
    // spaces, tabs, form feeds and a byte order mark may come first. The raw text is searched, comments and strings included,
    // which is what the editor has always done.
    private static int ClientMarkerLine(string text)
    {
        ReadOnlySpan<char> rest = text;
        int consumed = 0;
        while (true)
        {
            ReadOnlySpan<char> content = rest.TrimStart(" \t\v\f\uFEFF");
            if (content.StartsWith("//#CLIENTSIDE", StringComparison.OrdinalIgnoreCase))
            {
                return consumed;
            }

            int breakAt = content.IndexOfAny('\n', '\r');
            if (breakAt < 0)
            {
                return -1;
            }

            int skipped = rest.Length - content.Length + breakAt;
            int width = content[breakAt] == '\r' && breakAt + 1 < content.Length && content[breakAt + 1] == '\n' ? 2 : 1;
            consumed += skipped + width;
            rest = rest[(skipped + width)..];
        }
    }
}

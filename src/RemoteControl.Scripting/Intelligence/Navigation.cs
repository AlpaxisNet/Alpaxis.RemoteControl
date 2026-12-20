using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Intelligence;

/// <summary>Where a definition is: in the same script, or in a class, a weapon or an NPC of the server.</summary>
public enum DefinitionKind
{
    /// <summary>A function, enum, enum member, parameter or variable of the script itself.</summary>
    ScriptSymbol,

    /// <summary>A class of the server, or a function one declares.</summary>
    Class,

    /// <summary>A function of the script of a weapon.</summary>
    Weapon,

    /// <summary>A function of the script of a database NPC.</summary>
    Npc,
}

/// <summary>Where the thing under the caret is declared.</summary>
/// <param name="Kind">The script it is declared in.</param>
/// <param name="ScriptName">
/// An empty text for <see cref="DefinitionKind.ScriptSymbol"/> (the same script); otherwise the class, weapon or NPC as the server
/// spells it.
/// </param>
/// <param name="Offset">Offset of the name in the text of that script; 0 when only the script is known (the name of a class).</param>
/// <param name="Length">Length of the name in that text; 0 when only the script is known.</param>
/// <param name="Description">A short text of what it is, such as <c>Function hello of class Utils</c>; at most 240 characters.</param>
public sealed record DefinitionTarget(DefinitionKind Kind, string ScriptName, int Offset, int Length, string Description);

/// <summary>A script whose text the editor has: an open script, or a class the class index already read.</summary>
/// <param name="Kind">
/// What the script is: <see cref="DefinitionKind.Class"/>, <see cref="DefinitionKind.Weapon"/> or <see cref="DefinitionKind.Npc"/>
/// (<see cref="DefinitionKind.ScriptSymbol"/> for a script that is none of them).
/// </param>
/// <param name="Name">The name of the script.</param>
/// <param name="Text">Its text.</param>
public sealed record ScriptText(DefinitionKind Kind, string Name, string Text);

/// <summary>One place a name is used.</summary>
/// <param name="ScriptKey">The script, as <see cref="Navigation.KeyOf"/> gives it for its <see cref="ScriptText"/>.</param>
/// <param name="Line">The line, counted from 1; a line ends at CR LF, LF or a lone CR.</param>
/// <param name="Column">The column, counted from 1 in UTF-16 code units (a tab is one column).</param>
/// <param name="LineText">
/// The text of the line without its line break; a line longer than <see cref="Navigation.MaximumLineText"/> characters is cut to
/// a part of that length around the name (never inside a surrogate pair).
/// </param>
/// <param name="Offset">Offset of the name in the text of the script.</param>
/// <param name="Length">Length of the name.</param>
public sealed record UsageHit(string ScriptKey, int Line, int Column, string LineText, int Offset, int Length);

/// <summary>
/// Go to definition and where a name is used. Definitions are resolved the way the hover resolves the word under the pointer,
/// and are given only for what a script that was read declares: a class that is missing, unreadable, still loading, named
/// unsafely, or answered without a name gives nothing, and no claim is made about what a class does not have.
/// </summary>
public static class Navigation
{
    /// <summary>The most places <see cref="Usages"/> gives.</summary>
    public const int MaximumUsages = 500;

    /// <summary>The longest <see cref="UsageHit.LineText"/>.</summary>
    public const int MaximumLineText = 240;

    // The longest name searched, and the longest description of a definition.
    private const int MaxName = 128;
    private const int MaxDescription = 240;

    // How far before the name a cut line starts, and how often the work looks at its token.
    private const int LineLead = 80;
    private const int CancellationStride = 4096;

    /// <summary>
    /// Where the thing at an offset is declared (F12, Ctrl+click). The word at the offset, or the one that ends there when the
    /// caret is right after it, is resolved as the hover resolves it:
    /// <list type="bullet">
    /// <item>a function, enum, enum member, parameter or variable (<c>temp.x</c>, <c>this.x</c>, ...) of this script: its
    /// declaration (a variable: the first place its name is written in the script);</item>
    /// <item>a function of a class the script joins or imports, or after <c>Class::</c>: <see cref="DefinitionKind.Class"/>, the class
    /// and the name of the function in its text;</item>
    /// <item>a class named by <c>import</c>, <c>join</c>, <c>Class::</c> or <c>new</c>: the class, at offset 0;</item>
    /// <item>a function of the weapon or NPC a finder returned: <see cref="DefinitionKind.Weapon"/> or <see cref="DefinitionKind.Npc"/>.</item>
    /// </list>
    /// </summary>
    /// <param name="context">The model of the script (its text is the text of the offset) and what goes with it.</param>
    /// <param name="offset">The caret, in the model's text.</param>
    /// <param name="token">Stops the work.</param>
    /// <returns>
    /// The definition, or null: nothing at the offset, a comment or a string, a name of the server's tables or of the API, a
    /// class that is missing, unreadable, loading, answered without a name or with an unsafe name, a function a walk of the
    /// classes did not find (whether or not the walk saw every class), a text too large to analyse, or a failure.
    /// </returns>
    /// <exception cref="OperationCanceledException">The token was cancelled. Nothing else is thrown.</exception>
    public static DefinitionTarget? Definition(IntelligenceContext context, int offset, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (context?.Model is not { } model || EditorLimits.IsLargeContent(model.Text) || offset < 0 || offset > model.Text.Length)
            {
                return null;
            }

            int probe = IsNamed(model, offset) ? offset : offset > 0 && IsNamed(model, offset - 1) ? offset - 1 : -1;
            if (probe < 0 || ScriptIntelligence.Declaration(context, probe, token) is not { } found)
            {
                return null;
            }

            token.ThrowIfCancellationRequested();
            return Target(model, found, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The places a name is used in the scripts given: identifiers equal to the name without case (ASCII letters), outside strings
    /// and comments; each part of <c>Class::function</c> counts on its own. For the name of a class itself (<paramref name="kind"/>
    /// <see cref="DefinitionKind.Class"/> and <paramref name="scriptName"/> the name), a string that is the whole class argument of
    /// <c>join("...")</c> or <c>import "..."</c> counts too. This is a search of tokens, not of meaning: a local variable of the
    /// same name is found as well. Only the scripts given are searched (the open ones and the classes the editor already read),
    /// never the server; the result says nothing about scripts that were not given.
    /// </summary>
    /// <param name="name">The name searched: an identifier of at most 128 characters.</param>
    /// <param name="kind">
    /// Where the name is declared: <see cref="DefinitionKind.ScriptSymbol"/> searches only the scripts named
    /// <paramref name="scriptName"/> (a symbol of one script); the other kinds search every script given.
    /// </param>
    /// <param name="scriptName">The script that declares the name.</param>
    /// <param name="scripts">The scripts to search, in the order the places are listed; a text of
    /// <see cref="EditorLimits.LargeContentBytes"/> or more is skipped, and a script given twice is searched once.</param>
    /// <param name="token">Stops the work.</param>
    /// <returns>The places, by script then offset, at most <see cref="MaximumUsages"/>; empty for a name that is not an identifier.</returns>
    /// <exception cref="OperationCanceledException">The token was cancelled. Nothing else is thrown.</exception>
    public static IReadOnlyList<UsageHit> Usages(string name, DefinitionKind kind, string scriptName, IReadOnlyList<ScriptText> scripts, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var hits = new List<UsageHit>();
        try
        {
            if (!IsIdentifier(name) || scripts is null)
            {
                return hits;
            }

            bool className = kind == DefinitionKind.Class && name.Equals(scriptName, StringComparison.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ScriptText? script in scripts)
            {
                token.ThrowIfCancellationRequested();
                if (script?.Text is not { } text || script.Name is null || EditorLimits.IsLargeContent(text)
                    || (kind == DefinitionKind.ScriptSymbol && !script.Name.Equals(scriptName ?? string.Empty, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                string key = KeyOf(script.Kind, script.Name);
                if (seen.Add(key) && !Search(text, key, name, className, hits, token))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // What was found before the failure stands.
        }

        return hits.AsReadOnly();
    }

    /// <summary>
    /// The places of <see cref="Usages"/> that name what a definition of the script points at, where that thing is known: for a
    /// constant, the places of the script (<paramref name="ownKey"/>) on its side, with its exact spelling, at its declaration or
    /// after it; for an enum or one of its members, the places of the script on its side. The places of any other definition, and
    /// those of other scripts, pass as they are.
    /// </summary>
    /// <param name="model">The model of the script the definition was found in.</param>
    /// <param name="target">The definition, as <see cref="Definition"/> gave it; null keeps every place.</param>
    /// <param name="ownKey">The key of that script, as <see cref="KeyOf"/> gives it.</param>
    /// <param name="hits">The places found.</param>
    /// <returns>The places kept, in their order.</returns>
    public static IReadOnlyList<UsageHit> UsagesOfDeclaration(ScriptModel model, DefinitionTarget? target, string ownKey, IReadOnlyList<UsageHit> hits)
    {
        if (model is null || hits is null || target is not { Kind: DefinitionKind.ScriptSymbol, Length: > 0 } || target.Offset + target.Length > model.Text.Length)
        {
            return hits ?? [];
        }

        string text = model.Text;
        string name = text.Substring(target.Offset, target.Length);
        Func<UsageHit, bool>? keep = null;
        if (model.Constants.FirstOrDefault(constant => constant.NameStart == target.Offset) is { } declared)
        {
            // A use is the constant only on its side, with its spelling, from its declaration on.
            keep = hit => hit.Length == name.Length && string.CompareOrdinal(text, hit.Offset, name, 0, name.Length) == 0
                && model.FindConstant(name, hit.Offset) is { } found && found.Side == declared.Side;
        }
        else if (EnumAt(model, target.Offset, name) is { } enumeration)
        {
            keep = hit => model.SideAt(hit.Offset) == enumeration.Side;
        }

        if (keep is null)
        {
            return hits;
        }

        return hits.Where(hit => hit is not null && (!string.Equals(hit.ScriptKey, ownKey, StringComparison.Ordinal)
            || (hit.Offset >= 0 && hit.Offset + hit.Length <= text.Length && keep(hit)))).ToList().AsReadOnly();
    }

    // The enum a definition offset names: a named enum by its name, or the enum whose body lists the member at the offset.
    private static EnumInfo? EnumAt(ScriptModel model, int offset, string name)
    {
        EnumInfo? owner = null;
        foreach (EnumInfo enumeration in model.Enums)
        {
            if (enumeration.NameStart == offset && enumeration.Name.Length > 0)
            {
                return enumeration;
            }

            if (owner is null && enumeration.NameStart <= offset && enumeration.Members.FirstOrDefault(member => member.Name.Equals(name, StringComparison.Ordinal)) is { } item
                && EnumMemberSpan(model.Text, enumeration, item, CancellationToken.None) is { } span && span.Item1 == offset)
            {
                owner = enumeration;
            }
        }

        return owner;
    }

    /// <summary>The key of a script in <see cref="UsageHit.ScriptKey"/>: its kind and its name, as <c>Class:Utils</c>.</summary>
    /// <param name="kind">What the script is.</param>
    /// <param name="name">Its name.</param>
    /// <returns>The key.</returns>
    public static string KeyOf(DefinitionKind kind, string name) => kind + ":" + (name ?? string.Empty);

    // Whether the character at an index belongs to a name: a word character (either half of a surrogate pair) or the name of a
    // class in an import or a join.
    private static bool IsNamed(ScriptModel model, int index)
    {
        string text = model.Text;
        if (index < 0 || index >= text.Length)
        {
            return false;
        }

        if (TextHelpers.IsWordCharacterAt(text, index, out _)
            || (char.IsLowSurrogate(text[index]) && index > 0 && TextHelpers.IsWordCharacterAt(text, index - 1, out int width) && width == 2))
        {
            return true;
        }

        foreach (JoinInfo join in model.Joins)
        {
            if (join.Length > 0 && index >= join.Start && index < join.Start + join.Length)
            {
                return true;
            }
        }

        return false;
    }

    private static DefinitionTarget? Target(ScriptModel model, Resolved found, CancellationToken token)
    {
        switch (found.Kind)
        {
            case DefinitionKind.Class when ClassNames.IsSafe(found.Owner):
            case DefinitionKind.Weapon or DefinitionKind.Npc when ClassNames.IsSafeScriptName(found.Owner):
                string what = found.Kind switch
                {
                    DefinitionKind.Class => "class ",
                    DefinitionKind.Weapon => "weapon ",
                    _ => "NPC ",
                };
                return found.Function is { } function
                    ? Make(found.Kind, found.Owner, function.NameStart, function.Name.Length, "Function " + function.Name + " of " + what + found.Owner)
                    : found.Kind == DefinitionKind.Class ? Make(found.Kind, found.Owner, 0, 0, "Class " + found.Owner) : null;
            case DefinitionKind.ScriptSymbol:
                return InScript(model, found, token);
            default:
                return null;
        }
    }

    private static DefinitionTarget? InScript(ScriptModel model, Resolved found, CancellationToken token)
    {
        string text = model.Text;
        (int Start, int Length)? span = null;
        string description;
        if (found.Constant is { } constant)
        {
            span = (constant.NameStart, constant.Name.Length);
            description = "Constant " + constant.Name;
        }
        else if (found.Parameter is { } parameter && found.Function is { } owner)
        {
            span = ParameterSpan(text, owner, parameter, token);
            description = "Parameter " + parameter + " of " + owner.Name;
        }
        else if (found.Function is { } function)
        {
            span = (function.NameStart, function.Name.Length);
            description = "Function " + function.Name;
        }
        else if (found.Member is { } member)
        {
            span = MemberSpan(model, member, token);
            description = "Variable " + member.Scope + "." + member.Name;
        }
        else if (found.Enumeration is { } enumeration)
        {
            if (found.EnumMember is { } item)
            {
                span = EnumMemberSpan(text, enumeration, item, token);
                description = "Member " + item.Name + " of " + (enumeration.Name.Length == 0 ? "an enum without a name" : "enum " + enumeration.Name);
            }
            else
            {
                span = (enumeration.NameStart, enumeration.Name.Length);
                description = "Enum " + enumeration.Name;
            }
        }
        else
        {
            return null;
        }

        // The span must name something inside the text.
        return span is { } at && at.Length > 0 && at.Start >= 0 && at.Start + at.Length <= text.Length
            ? Make(DefinitionKind.ScriptSymbol, string.Empty, at.Start, at.Length, description)
            : null;
    }

    private static DefinitionTarget Make(DefinitionKind kind, string script, int offset, int length, string description) =>
        new(kind, script, Math.Max(offset, 0), Math.Max(length, 0), Clip(description, MaxDescription));

    // The parameter in the header of its function: the identifiers between the first "(" after the name and its ")".
    private static (int, int)? ParameterSpan(string text, FunctionInfo function, string parameter, CancellationToken token)
    {
        int headerEnd = function.BodyStart >= 0 ? function.BodyStart : function.End;
        if (function.NameStart < 0 || headerEnd <= function.NameStart || headerEnd > text.Length)
        {
            return null;
        }

        string header = text[function.NameStart..headerEnd];
        List<Gs2Token> tokens = Gs2Tokenizer.Tokenize(header, new DiagnosticSink(header));
        bool open = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (i % CancellationStride == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            Gs2Token current = tokens[i];
            if (current.Kind == Gs2TokenKind.Operator && current.Text == "(")
            {
                open = true;
            }
            else if (current.Kind == Gs2TokenKind.Operator && current.Text == ")" && open)
            {
                return null;
            }
            else if (open && current.Kind == Gs2TokenKind.Identifier && SameName(current.Text, parameter))
            {
                return (function.NameStart + current.Start, current.End - current.Start);
            }
        }

        return null;
    }

    // The first place the script writes "scope.name" for this very member (as the model sees it from there).
    private static (int, int)? MemberSpan(ScriptModel model, MemberInfo member, CancellationToken token)
    {
        string text = model.Text;
        List<Gs2Token> tokens = Gs2Tokenizer.Tokenize(text, new DiagnosticSink(text));
        for (int i = 0; i + 2 < tokens.Count; i++)
        {
            if (i % CancellationStride == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            Gs2Token scope = tokens[i];
            Gs2Token name = tokens[i + 2];
            if (scope.Kind == Gs2TokenKind.Identifier && name.Kind == Gs2TokenKind.Identifier && IsOperator(tokens[i + 1], ".")
                && (i == 0 || !IsOperator(tokens[i - 1], ".")) && SameName(name.Text, member.Name) && ScriptModel.IsVariableScope(scope.Text)
                && ReferenceEquals(model.FindMember(scope.Text, name.Text, scope.Start), member))
            {
                return (name.Start, name.End - name.Start);
            }
        }

        return null;
    }

    // The member where the enum lists it: an identifier right after the "{" or a "," of the enum's body.
    private static (int, int)? EnumMemberSpan(string text, EnumInfo enumeration, EnumMember item, CancellationToken token)
    {
        if (enumeration.NameStart < 0 || enumeration.NameStart >= text.Length)
        {
            return null;
        }

        int close = text.IndexOf('}', enumeration.NameStart);
        string body = text[enumeration.NameStart..(close < 0 ? text.Length : close + 1)];
        List<Gs2Token> tokens = Gs2Tokenizer.Tokenize(body, new DiagnosticSink(body));
        bool open = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (i % CancellationStride == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            Gs2Token current = tokens[i];
            if (IsOperator(current, "{"))
            {
                open = true;
            }
            else if (open && current.Kind == Gs2TokenKind.Identifier && current.Text.Equals(item.Name, StringComparison.Ordinal)
                && (IsOperator(tokens[i - 1], "{") || IsOperator(tokens[i - 1], ",")))
            {
                return (enumeration.NameStart + current.Start, current.End - current.Start);
            }
        }

        return null;
    }

    // The places of one script, added to the hits; false once the hits are full.
    private static bool Search(string text, string key, string name, bool className, List<UsageHit> hits, CancellationToken token)
    {
        List<Gs2Token> tokens = Gs2Tokenizer.Tokenize(text, new DiagnosticSink(text));
        var lines = new LineCursor(text);
        for (int i = 0; i < tokens.Count; i++)
        {
            if (i % CancellationStride == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            Gs2Token current = tokens[i];
            if (current.Kind == Gs2TokenKind.Identifier)
            {
                // "Class::function" is one token: each part counts.
                int part = current.Start;
                while (part < current.End)
                {
                    int partEnd = text.IndexOf("::", part, current.End - part, StringComparison.Ordinal);
                    partEnd = partEnd < 0 ? current.End : partEnd;
                    if (partEnd - part == name.Length && SameName(text, part, name) && !Add(hits, lines, key, part, name.Length))
                    {
                        return false;
                    }

                    part = partEnd + 2;
                }
            }
            else if (className && current.Kind == Gs2TokenKind.String && current.End - current.Start == name.Length + 2
                && text[current.End - 1] == text[current.Start] && SameName(text, current.Start + 1, name) && IsClassArgument(tokens, i)
                && !Add(hits, lines, key, current.Start + 1, name.Length))
            {
                return false;
            }
        }

        return true;
    }

    // A string that is the whole class argument of join("...") or of import "...": what the model reads as a class name.
    private static bool IsClassArgument(List<Gs2Token> tokens, int index)
    {
        bool join = index >= 2 && IsOperator(tokens[index - 1], "(") && tokens[index - 2].Kind == Gs2TokenKind.Identifier
            && SameName(tokens[index - 2].Text, "join");
        bool import = index >= 1 && tokens[index - 1].Kind == Gs2TokenKind.Identifier && SameName(tokens[index - 1].Text, "import");
        if (!join && !import)
        {
            return false;
        }

        Gs2Token next = tokens[index + 1 < tokens.Count ? index + 1 : index];
        return next.Kind != Gs2TokenKind.Operator || next.Text is ")" or ";" or "}";
    }

    private static bool Add(List<UsageHit> hits, LineCursor lines, string key, int offset, int length)
    {
        (int line, int lineStart) = lines.MoveTo(offset);
        hits.Add(new UsageHit(key, line, offset - lineStart + 1, lines.TextAround(lineStart, offset), offset, length));
        return hits.Count < MaximumUsages;
    }

    private static bool IsOperator(Gs2Token token, string text) => token.Kind == Gs2TokenKind.Operator && token.Text == text;

    private static bool IsIdentifier(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxName || !Gs2Tokenizer.IsIdentifierStart(name[0]))
        {
            return false;
        }

        foreach (char character in name)
        {
            if (!Gs2Tokenizer.IsIdentifierPart(character))
            {
                return false;
            }
        }

        return true;
    }

    // Names compare as the language compares them: ASCII letters without case, every other character as it is.
    private static bool SameName(string a, string b) => a.Length == b.Length && SameName(a, 0, b);

    private static bool SameName(string text, int start, string name)
    {
        if (start < 0 || start + name.Length > text.Length)
        {
            return false;
        }

        for (int i = 0; i < name.Length; i++)
        {
            if (Fold(text[start + i]) != Fold(name[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static char Fold(char character) => character is >= 'A' and <= 'Z' ? (char)(character + 32) : character;

    private static string Clip(string text, int limit)
    {
        if (text.Length <= limit)
        {
            return text;
        }

        int cut = limit - 1;
        if (char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }

        return text[..cut] + "…";
    }

    // Lines of a text read forward once: the line of an offset, for offsets that only grow. CR LF, LF and a lone CR each end a line.
    private sealed class LineCursor(string text)
    {
        private int _position;
        private int _line = 1;
        private int _lineStart;

        public (int Line, int LineStart) MoveTo(int offset)
        {
            while (_position < offset && _position < text.Length)
            {
                char character = text[_position++];
                if (character == '\r' && _position < text.Length && text[_position] == '\n')
                {
                    _position++;
                }

                if (character is '\r' or '\n')
                {
                    _line++;
                    _lineStart = _position;
                }
            }

            return (_line, _lineStart);
        }

        // The line of an offset without its break, cut to MaximumLineText characters around the offset.
        public string TextAround(int lineStart, int offset)
        {
            int lineEnd = TextHelpers.LineEnd(text, offset);
            if (lineEnd - lineStart <= MaximumLineText)
            {
                return text[lineStart..lineEnd];
            }

            int start = Math.Max(lineStart, Math.Min(offset - LineLead, lineEnd - MaximumLineText));
            int end = start + MaximumLineText;
            if (start > lineStart && char.IsLowSurrogate(text[start]))
            {
                start++;
            }

            if (char.IsHighSurrogate(text[end - 1]) && end < text.Length && char.IsLowSurrogate(text[end]))
            {
                end--;
            }

            return text[start..end];
        }
    }
}

/// <summary>
/// What the hover's resolution found and where it is declared, for go to definition: a function, a variable, a parameter, an
/// enum or one of its members of the script itself (<see cref="DefinitionKind.ScriptSymbol"/>), a class (no function), or a
/// function of a class, weapon or NPC (<see cref="Owner"/> is its name).
/// </summary>
internal sealed record Resolved(
    DefinitionKind Kind,
    string Owner,
    FunctionInfo? Function,
    MemberInfo? Member,
    EnumInfo? Enumeration,
    EnumMember? EnumMember,
    string? Parameter,
    ConstantInfo? Constant = null)
{
    public static Resolved OfConstant(ConstantInfo constant) => new(DefinitionKind.ScriptSymbol, string.Empty, null, null, null, null, null, constant);

    public static Resolved InScript(FunctionInfo function) => new(DefinitionKind.ScriptSymbol, string.Empty, function, null, null, null, null);

    public static Resolved InScriptOf(DefinitionKind kind, string owner, FunctionInfo function) => new(kind, owner ?? string.Empty, function, null, null, null, null);

    public static Resolved OfClass(string name) => new(DefinitionKind.Class, name ?? string.Empty, null, null, null, null, null);

    public static Resolved Variable(MemberInfo member) => new(DefinitionKind.ScriptSymbol, string.Empty, null, member, null, null, null);

    public static Resolved OfParameter(FunctionInfo function, string parameter) => new(DefinitionKind.ScriptSymbol, string.Empty, function, null, null, null, parameter);

    public static Resolved Enum(EnumInfo enumeration, EnumMember? member) => new(DefinitionKind.ScriptSymbol, string.Empty, null, null, enumeration, member, null);
}

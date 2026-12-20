using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Intelligence;

/// <summary>
/// The reference checks of a script (its "linker"): warnings for a class that an <c>import</c>, a <c>join("...")</c> or a
/// <c>Class::function(</c> call names and that the server does not have, a class written in another case than the server's, and
/// a function that a readable class does not offer to <c>Class::function(</c>.
/// </summary>
/// <remarks>
/// <para>
/// The server's class list reaches every account, so the existence of a class and its exact spelling come from the list; whether
/// the account may read a class is known only once its text arrives. So: nothing at all is said while the list is not loaded; a
/// class that is loading or unreadable gets no warning of any kind; a missing function is said only of a readable class whose
/// functions, with everything it imports and joins, were all read (a walk that met an unknown class or stopped at a limit proves
/// nothing). <c>Class::function(</c> finds any function of the class, public or not, and of what it joins, as the server does. A
/// name that looks like a path is never looked up and gets no warning.
/// </para>
/// <para>
/// <c>new Name(</c> is not checked: the server's <c>new</c> makes an object of a type it registered, a profile or a global
/// template, so it says nothing about the class list. The one exception, a type that an <c>import</c> of the script brings, names
/// the imported class, which is checked where the import names it.
/// </para>
/// <para>
/// Every finding is a <see cref="DiagnosticSeverity.Warning"/>: the server decides, and a warning never stops a save.
/// </para>
/// </remarks>
public static class ReferenceChecks
{
    /// <summary>The most warnings one check gives.</summary>
    public const int MaximumWarnings = 200;

    // The most distinct class names looked up, and the most distinct functions looked for, in one check.
    private const int MaxClassLookups = 256;
    private const int MaxFunctionChecks = 256;

    // The longest function name a warning is given for.
    private const int MaxFunctionName = 128;

    // Words that stand before "::" without being a class.
    private static readonly HashSet<string> NotClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "this", "thiso", "super", "global", "server", "serverr", "client", "clientr", "player", "level", "temp", "params", "npc",
    };

    private enum Kind
    {
        Join,
        Static,
    }

    // A place where a script names a class: the class name, and for "Class::function(" the function.
    private readonly record struct Reference(Kind Kind, string ClassName, int ClassStart, int ClassLength, string Function, int FunctionStart, int FunctionLength);

    /// <summary>Checks what the script of a context names against the server's classes.</summary>
    /// <param name="context">The model of the script and where the classes are found; null gives nothing.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>
    /// The warnings sorted by start, at most <see cref="MaximumWarnings"/>; ranges are the class name or the function name as
    /// written. Empty for large content and when anything fails. Throws only <see cref="OperationCanceledException"/> for its token.
    /// </returns>
    public static IReadOnlyList<Diagnostic> Check(IntelligenceContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return CheckCore(context, cancellationToken);
        }
        catch (Exception exception) when (!(exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            return [];
        }
    }

    private static IReadOnlyList<Diagnostic> CheckCore(IntelligenceContext? context, CancellationToken cancellationToken)
    {
        if (context?.Model is not { } model || context.Classes is not { } classes || EditorLimits.IsLargeContent(model.Text)
            || !classes.IsListLoaded)
        {
            return [];
        }

        var checker = new Checker(classes, model, cancellationToken);
        foreach (Reference reference in References(model, cancellationToken))
        {
            if (checker.Full)
            {
                break;
            }

            checker.Check(reference);
        }

        return checker.Sorted();
    }

    // The imports and joins of the model, then "Class::function(" read from the tokens, in the order written.
    private static List<Reference> References(ScriptModel model, CancellationToken cancellationToken)
    {
        var references = new List<Reference>();
        foreach (JoinInfo join in model.Joins)
        {
            references.Add(new Reference(Kind.Join, join.ClassName ?? string.Empty, join.Start, join.Length, string.Empty, 0, 0));
        }

        string text = model.Text;
        List<Gs2Token> tokens = Gs2Tokenizer.Tokenize(text, new DiagnosticSink(text));
        cancellationToken.ThrowIfCancellationRequested();
        for (int index = 0; index < tokens.Count; index++)
        {
            if ((index & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (StaticAt(tokens, index) is { } call)
            {
                references.Add(call);
            }
        }

        references.Sort((left, right) => left.ClassStart.CompareTo(right.ClassStart));
        return references;
    }

    // "Class::function(" (one token for the tokenizer) or "Class :: function(" with the colons together; not after a dot and not
    // in a declaration.
    private static Reference? StaticAt(List<Gs2Token> tokens, int index)
    {
        Gs2Token first = tokens[index];
        if (first.Kind != Gs2TokenKind.Identifier
            || (index > 0 && (IsOperator(tokens[index - 1], ".") || tokens[index - 1] is { Kind: Gs2TokenKind.Keyword, Text: "function" })))
        {
            return null;
        }

        int separator = first.Text.IndexOf("::", StringComparison.Ordinal);
        if (separator >= 0)
        {
            string function = first.Text[(separator + 2)..];
            if (separator == 0 || function.Contains("::", StringComparison.Ordinal) || index + 1 >= tokens.Count
                || !IsOperator(tokens[index + 1], "("))
            {
                return null;
            }

            int functionStart = first.Start + separator + 2;
            return new Reference(Kind.Static, first.Text[..separator], first.Start, separator, function, functionStart, first.End - functionStart);
        }

        if (index + 4 >= tokens.Count || !IsOperator(tokens[index + 1], ":") || !IsOperator(tokens[index + 2], ":")
            || tokens[index + 1].End != tokens[index + 2].Start || tokens[index + 3] is not { Kind: Gs2TokenKind.Identifier } name
            || name.Text.Contains("::", StringComparison.Ordinal) || !IsOperator(tokens[index + 4], "("))
        {
            return null;
        }

        return new Reference(Kind.Static, first.Text, first.Start, first.End - first.Start, name.Text, name.Start, name.End - name.Start);
    }

    private static bool IsOperator(Gs2Token token, string text) => token.Kind == Gs2TokenKind.Operator && token.Text == text;

    private sealed class Checker(IClassSource classes, ScriptModel model, CancellationToken cancellationToken)
    {
        private readonly List<Diagnostic> _warnings = [];

        // Each name once per check; null when the source failed or the budget was spent.
        private readonly Dictionary<string, ClassLookup?> _lookups = new(StringComparer.OrdinalIgnoreCase);

        // Whether a class (as the server spells it) lacks a function on a side, each question once per check; null when unknown.
        private readonly Dictionary<(string Class, string Function, ScriptSide Side), bool?> _absent = new(AbsentComparer.Instance);

        public bool Full => _warnings.Count >= MaximumWarnings;

        public IReadOnlyList<Diagnostic> Sorted() => _warnings.OrderBy(warning => warning.Start).ToArray();

        public void Check(Reference reference)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = reference.ClassName;
            if (!ClassNames.IsSafe(name)
                || (reference.Kind == Kind.Static && NotClasses.Contains(name))
                || Lookup(name) is not { } lookup)
            {
                return;
            }

            if (lookup.State == ClassState.Missing)
            {
                Add(reference.ClassStart, reference.ClassLength, "No class named \"" + name + "\".");
                return;
            }

            // Loading, unreadable, or readable without a summary: nothing is known, nothing is said.
            if (lookup.State != ClassState.Readable || lookup.Summary is null)
            {
                return;
            }

            string exact = name;
            if (lookup.ExactName is { Length: > 0 } spelled && ClassNames.IsSafe(spelled) && spelled.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                exact = spelled;
                if (!spelled.Equals(name, StringComparison.Ordinal))
                {
                    Add(reference.ClassStart, reference.ClassLength, "The class is named \"" + exact + "\" on the server.");
                }
            }

            ScriptSide side = model.SideAt(reference.ClassStart);
            if (reference.Kind == Kind.Static && reference.Function.Length is > 0 and <= MaxFunctionName
                && Absent(exact, reference.Function, side) == true)
            {
                Add(reference.FunctionStart, reference.FunctionLength, "Class \"" + exact + "\" has no function \"" + reference.Function + "\".");
            }
        }

        private void Add(int start, int length, string message)
        {
            if (!Full && length > 0)
            {
                _warnings.Add(new Diagnostic(DiagnosticSeverity.Warning, start, length, message));
            }
        }

        private ClassLookup? Lookup(string name)
        {
            if (_lookups.TryGetValue(name, out ClassLookup? known))
            {
                return known;
            }

            ClassLookup? lookup = null;
            if (_lookups.Count < MaxClassLookups)
            {
                try
                {
                    // A lookup that is not an answer (a defaulted one) is unknown, never proof that the class is missing.
                    ClassLookup answer = classes.FindClass(name);
                    lookup = answer.IsAnswer ? answer : null;
                }
                catch (Exception exception) when (!(exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
                {
                    lookup = null;
                }

                cancellationToken.ThrowIfCancellationRequested();
                _lookups[name] = lookup;
            }

            return lookup;
        }

        // True only when a fresh walk of the class, reached as "Class::" reaches it (all its functions, as the server looks them up
        // without asking for public ones, what it imports as public and what it joins whole), found no such function and saw every
        // class it met, without a limit stopping it.
        private bool? Absent(string className, string function, ScriptSide side)
        {
            var key = (className, function, side);
            if (_absent.TryGetValue(key, out bool? known))
            {
                return known;
            }

            if (_absent.Count >= MaxFunctionChecks)
            {
                return null;
            }

            var walk = new ClassWalk(classes, cancellationToken);
            WalkedFunction? found = walk.Find([(className, true)], side, function);
            bool? absent = found is null && walk.IsComplete && !walk.IsTruncated ? true : found is not null ? false : null;
            _absent[key] = absent;
            return absent;
        }
    }

    private sealed class AbsentComparer : IEqualityComparer<(string Class, string Function, ScriptSide Side)>
    {
        public static AbsentComparer Instance { get; } = new();

        public bool Equals((string Class, string Function, ScriptSide Side) left, (string Class, string Function, ScriptSide Side) right) =>
            left.Side == right.Side && StringComparer.OrdinalIgnoreCase.Equals(left.Class, right.Class)
            && StringComparer.OrdinalIgnoreCase.Equals(left.Function, right.Function);

        public int GetHashCode((string Class, string Function, ScriptSide Side) value) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(value.Class), StringComparer.OrdinalIgnoreCase.GetHashCode(value.Function), value.Side);
    }
}

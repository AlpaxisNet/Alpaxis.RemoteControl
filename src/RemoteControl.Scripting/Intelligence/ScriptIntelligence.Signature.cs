using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Intelligence;

// Signature help by context: the call being written, what it calls, and the parameter the caret is in.
public static partial class ScriptIntelligence
{
    /// <summary>
    /// The most characters between the opening parenthesis of a call and the caret for the call to be found; a call that began
    /// further back gets no signature by context.
    /// </summary>
    public const int MaximumSignatureWalk = 2000;

    // The most brackets that are open at once while a text is read; when more come, the oldest are forgotten (they are far back).
    private const int MaxOpenBrackets = 256;

    // The longest text kept of a parameter, of the description or of the example of a signature, and of the note of a parameter.
    private const int MaxSignatureParameter = 256;
    private const int MaxSignatureText = 2000;

    /// <summary>
    /// The signature of the call the caret is in. The call is found by reading the text up to the caret with its strings and
    /// comments left out: the innermost parenthesis that is still open and has a name before it is the call, and the
    /// brackets <c>()</c>, <c>[]</c> and <c>{}</c> of earlier arguments, on any number of lines, do not hide it. The name is
    /// resolved as the hover resolves it (a function of the script, of a class it joins or imports, <c>Class::f</c>, <c>obj.f</c>
    /// through the receiver of the object, a Gui control or an API class after <c>new</c>, a function of the server's tables or of the API). The active
    /// parameter counts the commas of that call only and stays on the last parameter when there are more arguments than parameters
    /// (as the old hint does, and as a variadic <c>name...</c> needs).
    /// The popover has the signature, the side, the parameters (the active one underlined), what the JSDoc says of the active
    /// parameter, what the function returns and its description.
    /// </summary>
    /// <param name="context">The model of the script (its text is the text the caret is in) and what goes with it.</param>
    /// <param name="caret">The caret offset in the model's text; it is kept inside the text.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>
    /// The hint, with the text of at most about <see cref="MaximumSignatureWalk"/> characters between the parenthesis and the
    /// caret. Null when this layer has no opinion: the caret is inside a string or a comment, there is no call (or it began
    /// more than <see cref="MaximumSignatureWalk"/> characters back), the name is not a function that is known (a function of a
    /// class that cannot be read, or one the classes do not have, is not known), the function has nothing to show, the text is
    /// too large to analyse, or a failure; the old hint then applies.
    /// </returns>
    /// <exception cref="OperationCanceledException">The token was cancelled. Nothing else is thrown.</exception>
    public static SignatureHelpResult? Signature(IntelligenceContext context, int caret, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (context?.Model is null || EditorLimits.IsLargeContent(context.Model.Text))
            {
                return null;
            }

            return SignatureAt(context, Math.Clamp(caret, 0, context.Model.Text.Length), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static SignatureHelpResult? SignatureAt(IntelligenceContext context, int caret, CancellationToken cancellationToken)
    {
        string text = context.Model.Text;
        if (FindOpenCall(text, caret, cancellationToken) is not { } call)
        {
            return null;
        }

        (ApiDefinition? found, FunctionInfo? function) = CalleeOf(context, call.NameStart, call.NameEnd, cancellationToken);
        if (found is null || !found.HasSignatureDetails)
        {
            return null;
        }

        ApiDefinition definition = Bounded(found);
        int count = definition.Parameters.Count;
        int active = count == 0 ? -1 : Math.Min(call.Argument, count - 1);
        string note = active >= 0 ? ParameterNote(function, found.Parameters[active]) : string.Empty;
        return SignatureHelp.Describe(CallNameBefore(text, call.NameStart, call.NameEnd), call.Open, call.Argument, active, definition, note);
    }

    /// <summary>
    /// What the name of a call calls, resolved as the hover resolves it: the definition it would show and, for a function written
    /// in a script, that function (for its JSDoc). Both are null when the name is not a function that can be named (a function of a
    /// class that cannot be read is not). The signature help and the inline parameter names share it. The caller has checked the
    /// model and the size of its text; the name is inside it.
    /// </summary>
    private static (ApiDefinition? Definition, FunctionInfo? Function) CalleeOf(IntelligenceContext context, int nameStart, int nameEnd, CancellationToken cancellationToken)
    {
        string word = context.Model.Text.Substring(nameStart, nameEnd - nameStart);
        return new HoverRequest(context, nameStart, cancellationToken).Callee(word, nameStart, nameEnd);
    }

    // What the JSDoc of a function says of one of its parameters: "name (type): text"; empty without a type and a text.
    private static string ParameterNote(FunctionInfo? function, string parameter)
    {
        // A prefixed parameter ("temp.pl") may be documented by its name alone ("@param pl").
        string bare = parameter[(parameter.LastIndexOf('.') + 1)..];
        JsDocParam? documented = function?.Doc?.Params.FirstOrDefault(item =>
            item.Name.Equals(parameter, StringComparison.OrdinalIgnoreCase) || item.Name.Equals(bare, StringComparison.OrdinalIgnoreCase));
        if (documented is null || documented.Type.Length == 0 && documented.Text.Length == 0)
        {
            return string.Empty;
        }

        string head = documented.Type.Length == 0 ? documented.Name : documented.Name + " (" + documented.Type + ")";
        return Clip(documented.Text.Length == 0 ? head : head + ": " + documented.Text, MaxSignatureText);
    }

    // The definition with texts of a size a popover can show; the same definition when nothing is long.
    private static ApiDefinition Bounded(ApiDefinition definition)
    {
        if (definition.Description.Length <= MaxSignatureText && definition.Example.Length <= MaxSignatureText
            && definition.Parameters.All(parameter => parameter.Length <= MaxSignatureParameter))
        {
            return definition;
        }

        return new ApiDefinition(definition.Name, definition.Type, definition.Parameters.Select(parameter => Clip(parameter, MaxSignatureParameter)),
            definition.Returns, definition.Scope, Clip(definition.Description, MaxSignatureText), Clip(definition.Example, MaxSignatureText));
    }

    // The name written before the parenthesis with the dotted names that lead to it ("temp.player.chat"), as the old hint names it.
    private static string CallNameBefore(string text, int nameStart, int nameEnd)
    {
        int chain = nameStart;
        while (chain > 0 && nameEnd - chain <= MaxName)
        {
            if (text[chain - 1] == '.')
            {
                chain--;
            }
            else if (TextHelpers.IsWordCharacterBefore(text, chain, out int previous))
            {
                chain = previous;
            }
            else
            {
                break;
            }
        }

        while (chain < nameStart && text[chain] == '.')
        {
            chain++;
        }

        return nameEnd - chain <= MaxName ? text.Substring(chain, nameEnd - chain) : text.Substring(nameStart, nameEnd - nameStart);
    }

    /// <summary>The call the caret is in: its parenthesis, its name, and the number of commas of the call before the caret.</summary>
    private readonly record struct OpenCall(int Open, int NameStart, int NameEnd, int Argument);

    /// <summary>A bracket that is still open at the caret, with the commas and the semicolon met directly inside it.</summary>
    private struct OpenBracket
    {
        public char Kind;
        public int Offset;
        public int Commas;
        public bool Semicolon;
    }

    // Reads the text from its start to the caret once, keeping the brackets that are open, and then looks from the innermost
    // outwards for the first parenthesis that has a name before it. Strings and comments are left out, as the tokenizer reads
    // them. Null when the caret is inside a string or a comment, or no call is open (a semicolon directly inside a bracket ends
    // the search: its statement is over), or the call began more than MaximumSignatureWalk characters back.
    private static OpenCall? FindOpenCall(string text, int caret, CancellationToken cancellationToken)
    {
        var open = new OpenBracket[MaxOpenBrackets];
        int depth = 0;
        int unterminatedDouble = -1;
        int unterminatedSingle = -1;
        int index = 0;
        int steps = 0;
        while (index < caret)
        {
            if ((++steps & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            char character = text[index];
            char next = index + 1 < caret ? text[index + 1] : '\0';
            if (character == '/' && next == '/')
            {
                int lineEnd = text.IndexOf('\n', index);
                lineEnd = lineEnd < 0 ? text.Length : lineEnd;
                if (caret <= lineEnd)
                {
                    return null;
                }

                index = lineEnd;
            }
            else if (character == '/' && next == '*')
            {
                int close = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
                if (close < 0 || caret < close + 2)
                {
                    return null;
                }

                index = close + 2;
            }
            else if (character is '"' or '\'')
            {
                int after = StringEnd(text, index, ref unterminatedDouble, ref unterminatedSingle, out bool closed);
                if (closed ? caret < after : caret <= after)
                {
                    return null;
                }

                index = after;
            }
            else
            {
                switch (character)
                {
                    case '(' or '[' or '{':
                        if (depth == MaxOpenBrackets)
                        {
                            Array.Copy(open, MaxOpenBrackets / 2, open, 0, MaxOpenBrackets / 2);
                            depth = MaxOpenBrackets / 2;
                        }

                        open[depth++] = new OpenBracket { Kind = character, Offset = index };
                        break;
                    case ')' or ']' or '}':
                        char opener = character == ')' ? '(' : character == ']' ? '[' : '{';
                        int match = depth - 1;
                        while (match >= 0 && open[match].Kind != opener)
                        {
                            match--;
                        }

                        // A closing bracket with nothing of its kind open is left out (unfinished code); otherwise it closes
                        // that bracket and what was open inside it.
                        if (match >= 0)
                        {
                            depth = match;
                        }

                        break;
                    case ',' when depth > 0:
                        open[depth - 1].Commas++;
                        break;
                    case ';' when depth > 0:
                        open[depth - 1].Semicolon = true;
                        break;
                }

                index++;
            }
        }

        for (int level = depth - 1; level >= 0; level--)
        {
            OpenBracket bracket = open[level];
            if (bracket.Semicolon)
            {
                return null;
            }

            int before = SkipSpacesBack(text, bracket.Offset);
            if (bracket.Kind == '(')
            {
                if (caret - bracket.Offset > MaximumSignatureWalk)
                {
                    return null;
                }

                if (NameBefore(text, before) is { } start)
                {
                    return new OpenCall(bracket.Offset, start, before, bracket.Commas);
                }

                // "(a)(" and "a[0](" call something that has no name; a parenthesis that groups is part of an argument.
                if (before > 0 && text[before - 1] is ')' or ']')
                {
                    return null;
                }
            }
            else if (bracket.Kind == '{' && before > 0 && (text[before - 1] == ')' || WordEndsAt(text, before, "else") || WordEndsAt(text, before, "do")))
            {
                // The brace of a block of statements: what is open outside it is not an argument list the caret fills in.
                return null;
            }
        }

        return null;
    }

    // Where the string that begins at an offset ends (exclusive), as the tokenizer reads it: at its closing quote, even on a later
    // line, or when there is none, at the end of its line (the offset of the line break). A quote of a kind that is known to be
    // without a closing quote after some place is not searched for again after that place, so many quotes cost a linear time.
    private static int StringEnd(string text, int start, ref int unterminatedDouble, ref int unterminatedSingle, out bool closed)
    {
        char quote = text[start];
        int known = quote == '"' ? unterminatedDouble : unterminatedSingle;
        if (known < 0 || start <= known)
        {
            for (int scan = start + 1; scan < text.Length; scan++)
            {
                if (text[scan] == '\\')
                {
                    scan++;
                    continue;
                }

                if (text[scan] == quote)
                {
                    closed = true;
                    return scan + 1;
                }
            }
        }

        if (quote == '"')
        {
            unterminatedDouble = start;
        }
        else
        {
            unterminatedSingle = start;
        }

        closed = false;
        int lineBreak = text.IndexOf('\n', start);
        return lineBreak < 0 ? text.Length : lineBreak;
    }

    // The start of the identifier that ends at an offset (a name of a plain size that does not begin with a digit), or null.
    private static int? NameBefore(string text, int end)
    {
        int start = end;
        while (start > 0 && end - start <= MaxName && TextHelpers.IsWordCharacterBefore(text, start, out int previous))
        {
            start = previous;
        }

        return start == end || end - start > MaxName || !Gs2Tokenizer.IsIdentifierStart(text[start]) || TextHelpers.IsDigit(text[start]) ? null : start;
    }

    // Whether a given word (without case) ends at an offset and is a whole word.
    private static bool WordEndsAt(string text, int end, string word)
    {
        int start = end - word.Length;
        return start >= 0 && string.Compare(text, start, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0
            && (start == 0 || !(Gs2Tokenizer.IsIdentifierPart(text[start - 1]) || text[start - 1] == '.'));
    }
}

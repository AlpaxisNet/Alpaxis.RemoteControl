namespace RemoteControl.Scripting.Intelligence;

/// <summary>The name of a parameter shown before the argument a call gives it (an inline parameter hint).</summary>
/// <param name="Offset">The first character of the argument that is not a space or a comment, in the model's text.</param>
/// <param name="Text">What is shown: the name of the parameter and a colon (<c>name:</c>); a variadic parameter <c>values...</c> gives <c>values:</c>.</param>
public sealed record ParameterHint(int Offset, string Text);

/// <summary>The inline parameter names of every call of a script whose function is known.</summary>
public static class ParameterHints
{
    /// <summary>The most hints one script gets; the hints past it (further in the text) are left out.</summary>
    public const int MaximumHints = 2000;

    /// <summary>
    /// The parameter names of the arguments of every call of the script whose function is resolved exactly as the signature help
    /// resolves it (a function of the script, of a class it joins or imports, <c>Class::f</c>, <c>obj.f</c> through the receiver of
    /// the object, a Gui control or an API class after <c>new</c>, a member of the server's tables or of the Gui tables, a function of the API).
    /// The argument <i>n</i> gets the name of the parameter <i>n</i>; a variadic last parameter (<c>values...</c>) names every
    /// argument from its position as <c>values:</c>; arguments past the parameters get nothing; an argument that is only an identifier
    /// equal to the name of its parameter (without case) gets nothing. A function of the server's tables or of the API whose
    /// parameter is named by a type word (<c>str</c>, <c>string</c>, <c>float</c>, <c>int</c>, <c>obj</c>, <c>object</c>,
    /// <c>bool</c>, <c>array</c>, <c>var</c>, without case) gets nothing for it, since that is a type and not a name; a function
    /// written in a script shows such names. Calls inside strings and comments, declarations of functions
    /// and words of the language (<c>if (</c>) are not calls. A call that is not finished (being typed) gets hints for the arguments it
    /// has. A function of a class whose script cannot be read (missing, without rights, still loading) is not known: its calls get
    /// nothing.
    /// </summary>
    /// <param name="context">The model of the script and what goes with it.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>
    /// The hints in the order of their offsets, at most <see cref="MaximumHints"/>. Empty without a model, for a text of
    /// <see cref="EditorLimits.LargeContentBytes"/> or more, or on a failure.
    /// </returns>
    /// <exception cref="OperationCanceledException">The token was cancelled. Nothing else is thrown.</exception>
    public static IReadOnlyList<ParameterHint> Compute(IntelligenceContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (context?.Model?.Text is not { } text || EditorLimits.IsLargeContent(text))
            {
                return [];
            }

            return ScriptIntelligence.ParameterHintsOf(context, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return [];
        }
    }
}

using RemoteControl.Scripting;

namespace RemoteControl.Ui.Scripts;

/// <summary>One mark of the minimap's overview strip: one bucket of the map that holds one or more diagnostics.</summary>
/// <param name="Top">The mark's top on the map, in pixels (the whole document is mapped onto the map's height); the mark is centred on its line.</param>
/// <param name="Height">The mark's height in pixels: at least 4 for an error, 3 for a warning, 2 for an information; at most 8.</param>
/// <param name="Severity">The worst severity of the diagnostics in the mark.</param>
/// <param name="FirstLine">The first line (1-based) that holds a diagnostic of that worst severity: where a click on the mark goes.</param>
/// <param name="Count">How many diagnostics the mark stands for.</param>
internal readonly record struct MinimapMark(double Top, double Height, DiagnosticSeverity Severity, int FirstLine, int Count);

/// <summary>The marks of the minimap's overview strip: the diagnostics of the whole script mapped onto the height of the map.</summary>
internal static class MinimapMarks
{
    /// <summary>The least height of an error's mark in pixels.</summary>
    internal const double ErrorHeight = 4;

    /// <summary>The least height of a warning's mark in pixels.</summary>
    internal const double WarningHeight = 3;

    /// <summary>The least height of an information's mark in pixels.</summary>
    internal const double InfoHeight = 2;

    /// <summary>The greatest height of a mark in pixels (a short script has marks as tall as its lines, up to this).</summary>
    internal const double MaximumHeight = 8;

    /// <summary>The least height of a mark of a severity.</summary>
    /// <param name="severity">The severity.</param>
    /// <returns>The height in pixels.</returns>
    internal static double MinimumHeightOf(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => ErrorHeight,
        DiagnosticSeverity.Warning => WarningHeight,
        _ => InfoHeight,
    };

    /// <summary>
    /// Maps diagnostics onto the map: a diagnostic's line (1-based) is at <c>(line - 1) / lineCount * height</c>, a mark is centred on its line
    /// and is 4 (error), 3 (warning) or 2 (information) pixels high at least and 8 at most. The diagnostics of one bucket (a stretch of the
    /// map as tall as a mark) are one mark, and the worst severity wins (an error over a warning over an information).
    /// </summary>
    /// <param name="diagnostics">The diagnostics, in any order; a range outside the text is clamped to its ends.</param>
    /// <param name="lineOfOffset">The 1-based line of a text offset; its answer is clamped to the script's lines.</param>
    /// <param name="lineCount">The number of lines of the script.</param>
    /// <param name="height">The height of the map in pixels.</param>
    /// <returns>At most one mark per bucket, from the top; none when there is nothing to show (or the lookup failed).</returns>
    internal static IReadOnlyList<MinimapMark> Build(IReadOnlyList<Diagnostic> diagnostics, Func<int, int> lineOfOffset, int lineCount, double height)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(lineOfOffset);
        if (diagnostics.Count == 0 || lineCount <= 0 || !(height > 0)) return [];
        double lineHeight = height / lineCount;
        double bucket = Math.Clamp(lineHeight, ErrorHeight, MaximumHeight);
        var rows = new Dictionary<int, Row>();
        try
        {
            foreach (Diagnostic diagnostic in diagnostics)
            {
                int line = Math.Clamp(lineOfOffset(Math.Max(0, diagnostic.Start)), 1, lineCount);
                int key = (int)Math.Floor((line - 1) * lineHeight / bucket);
                if (!rows.TryGetValue(key, out Row row))
                {
                    rows[key] = new Row(diagnostic.Severity, line, 1);
                    continue;
                }
                if (diagnostic.Severity > row.Severity) row = row with { Severity = diagnostic.Severity, FirstLine = line };
                else if (diagnostic.Severity == row.Severity && line < row.FirstLine) row = row with { FirstLine = line };
                rows[key] = row with { Count = row.Count + 1 };
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A lookup that fails (a document replaced under us) shows no marks instead of throwing out of a render.
            return [];
        }
        var marks = new List<MinimapMark>(rows.Count);
        foreach (Row row in rows.Values)
        {
            double markHeight = Math.Min(Math.Clamp(lineHeight, MinimumHeightOf(row.Severity), MaximumHeight), height);
            double top = Math.Clamp((row.FirstLine - 0.5) * lineHeight - markHeight / 2, 0, height - markHeight);
            marks.Add(new MinimapMark(top, markHeight, row.Severity, row.FirstLine, row.Count));
        }
        marks.Sort((a, b) => a.Top.CompareTo(b.Top));
        return marks;
    }

    private readonly record struct Row(DiagnosticSeverity Severity, int FirstLine, int Count);
}

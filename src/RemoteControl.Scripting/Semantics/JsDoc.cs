using System.Text;

namespace RemoteControl.Scripting.Semantics;

/// <summary>One <c>@param</c> of a documentation comment.</summary>
/// <param name="Name">The parameter name, without the brackets of an optional parameter.</param>
/// <param name="Type">The type written in braces, or an empty text.</param>
/// <param name="Text">What the parameter is for; lines of a longer text are joined with a line feed.</param>
public sealed record JsDocParam(string Name, string Type, string Text);

/// <summary>A tag of a documentation comment that is not <c>@param</c>, <c>@return</c> or <c>@description</c>, such as <c>@see</c>.</summary>
/// <param name="Name">The tag name in lower case, without the <c>@</c>.</param>
/// <param name="Text">What follows the tag; lines of a longer text are joined with a line feed.</param>
public sealed record JsDocTag(string Name, string Text);

/// <summary>The documentation comment (<c>/** ... */</c>) of a script function, split into its parts.</summary>
/// <param name="Summary">The description; lines are joined with a line feed.</param>
/// <param name="Params">The documented parameters, in the order written.</param>
/// <param name="ReturnType">The type of <c>@return</c>, or an empty text.</param>
/// <param name="ReturnText">The text of <c>@return</c>, or an empty text.</param>
/// <param name="Tags">The other tags, in the order written.</param>
public sealed record JsDoc(
    string Summary,
    IReadOnlyList<JsDocParam> Params,
    string ReturnType,
    string ReturnText,
    IReadOnlyList<JsDocTag> Tags)
{
    /// <summary>The comment that says nothing, for a function without documentation.</summary>
    public static JsDoc Empty { get; } = new(string.Empty, [], string.Empty, string.Empty, []);

    /// <summary>True when the comment has no summary, no parameter, no return and no tag.</summary>
    public bool IsEmpty =>
        Summary.Length == 0 && Params.Count == 0 && ReturnType.Length == 0 && ReturnText.Length == 0 && Tags.Count == 0;

    /// <summary>
    /// The comment as plain text: the summary, then <c>Parameters:</c> with one line <c>  name (type): text</c> for each
    /// parameter, then <c>Returns (type): text</c>, then one line <c>Tag: text</c> for each other tag.
    /// </summary>
    public string ToText()
    {
        var lines = new List<string>();
        if (Summary.Length > 0)
        {
            lines.Add(Summary);
        }

        if (Params.Count > 0)
        {
            lines.Add("Parameters:");
            foreach (JsDocParam parameter in Params)
            {
                lines.Add("  " + Describe(parameter.Name, parameter.Type, parameter.Text));
            }
        }

        if (ReturnType.Length > 0 || ReturnText.Length > 0)
        {
            lines.Add(Describe("Returns", ReturnType, ReturnText));
        }

        foreach (JsDocTag tag in Tags)
        {
            string name = tag.Name.Length == 0 ? tag.Name : char.ToUpperInvariant(tag.Name[0]) + tag.Name[1..];
            lines.Add(tag.Text.Length == 0 ? name : name + ": " + tag.Text);
        }

        return string.Join('\n', lines);
    }

    private static string Describe(string name, string type, string text)
    {
        string head = type.Length == 0 ? name : name + " (" + type + ")";
        return text.Length == 0 ? head : head + ": " + text;
    }
}

/// <summary>
/// Reads a documentation comment. The work is linear in the length of the comment (no regular expression), it never
/// throws, and what it keeps is bounded, so a comment cannot make the editor slow or use much memory.
/// </summary>
public static class JsDocParser
{
    /// <summary>The most characters kept for a summary, a parameter text, a return text or a tag text.</summary>
    internal const int MaxTextLength = 8_000;

    /// <summary>The most parameters, and the most other tags, that are kept.</summary>
    internal const int MaxEntries = 256;

    private const int MaxNameLength = 256;

    /// <summary>Reads a comment given whole, including <c>/**</c> and <c>*/</c>. A text that is not a doc comment gives <see cref="JsDoc.Empty"/>.</summary>
    /// <param name="comment">The comment text. A comment still being typed, without its closing <c>*/</c>, is read as far as it goes.</param>
    /// <returns>The parts of the comment.</returns>
    public static JsDoc Parse(string comment)
    {
        try
        {
            return string.IsNullOrEmpty(comment) ? JsDoc.Empty : new Reader().Read(comment);
        }
        catch (Exception)
        {
            return JsDoc.Empty;
        }
    }

    // Text that stops growing at a limit; Append joins the lines with a line feed.
    private sealed class Text(int limit)
    {
        private readonly StringBuilder _builder = new();

        public void Append(ReadOnlySpan<char> line)
        {
            if (line.IsEmpty || _builder.Length >= limit)
            {
                return;
            }

            if (_builder.Length > 0)
            {
                _builder.Append('\n');
            }

            _builder.Append(line[..Math.Min(line.Length, limit - _builder.Length)]);
        }

        public void Clear() => _builder.Clear();

        public override string ToString() => _builder.Length > limit ? _builder.ToString(0, limit) : _builder.ToString();
    }

    private sealed class Reader
    {
        private static readonly Text Discard = new(0);

        private readonly Text _summary = new(MaxTextLength);
        private readonly Text _returns = new(MaxTextLength);
        private readonly List<(string Name, string Type, Text Text)> _params = [];
        private readonly List<(string Name, Text Text)> _tags = [];
        private string _returnType = string.Empty;
        private Text _current;

        public Reader() => _current = _summary;

        public JsDoc Read(string comment)
        {
            ReadOnlySpan<char> body = comment.AsSpan().Trim();
            if (!body.StartsWith("/**", StringComparison.Ordinal) || body.SequenceEqual("/**/"))
            {
                return JsDoc.Empty;
            }

            body = body[3..];
            if (body.EndsWith("*/", StringComparison.Ordinal))
            {
                body = body[..^2];
            }

            while (!body.IsEmpty)
            {
                int end = body.IndexOf('\n');
                ReadOnlySpan<char> line = end < 0 ? body : body[..end];
                body = end < 0 ? default : body[(end + 1)..];
                ReadLine(line);
            }

            return Build();
        }

        private JsDoc Build()
        {
            var parameters = new List<JsDocParam>(_params.Count);
            foreach (var (name, type, text) in _params)
            {
                parameters.Add(new JsDocParam(name, type, text.ToString()));
            }

            var tags = new List<JsDocTag>(_tags.Count);
            foreach (var (name, text) in _tags)
            {
                tags.Add(new JsDocTag(name, text.ToString()));
            }

            return new JsDoc(_summary.ToString(), parameters, _returnType, _returns.ToString(), tags);
        }

        // One line without its comment star. A tag in the middle of the line starts a part of its own.
        private void ReadLine(ReadOnlySpan<char> line)
        {
            line = line.Trim();
            if (line.StartsWith("*", StringComparison.Ordinal))
            {
                line = line[1..].Trim();
            }

            int start = 0;
            for (int i = 0; i < line.Length; i++)
            {
                if (i > start && IsTagStart(line, i) && char.IsWhiteSpace(line[i - 1]))
                {
                    ReadPart(line[start..i].Trim());
                    start = i;
                }
            }

            ReadPart(line[start..].Trim());
        }

        private static bool IsTagStart(ReadOnlySpan<char> line, int index) =>
            line[index] == '@' && index + 1 < line.Length && char.IsAsciiLetter(line[index + 1]);

        private void ReadPart(ReadOnlySpan<char> part)
        {
            if (part.IsEmpty)
            {
                return;
            }

            if (part[0] != '@')
            {
                _current.Append(part);
                return;
            }

            ReadOnlySpan<char> rest = SplitWord(part[1..], out ReadOnlySpan<char> word);
            if (word.IsEmpty)
            {
                // A lone "@" is not a tag.
                return;
            }

            string tag = Clip(word, MaxNameLength).ToLowerInvariant();
            switch (tag)
            {
                case "param" or "arg" or "argument":
                    StartParam(rest);
                    break;
                case "return" or "returns":
                    StartReturn(rest);
                    break;
                case "description" or "desc":
                    _current = _summary;
                    _current.Append(rest);
                    break;
                default:
                    StartTag(tag, rest);
                    break;
            }
        }

        private void StartParam(ReadOnlySpan<char> rest)
        {
            ReadOnlySpan<char> afterType = SplitType(rest, out ReadOnlySpan<char> type);
            string name;
            ReadOnlySpan<char> text;
            if (afterType.StartsWith("[", StringComparison.Ordinal))
            {
                // An optional parameter: [name] or [name=default].
                int close = afterType.IndexOf(']');
                ReadOnlySpan<char> inside = close < 0 ? afterType[1..] : afterType[1..close];
                int equals = inside.IndexOf('=');
                name = Clip((equals < 0 ? inside : inside[..equals]).Trim(), MaxNameLength);
                text = close < 0 ? default : afterType[(close + 1)..].Trim();
            }
            else
            {
                text = SplitWord(afterType, out ReadOnlySpan<char> word);
                name = Clip(word, MaxNameLength);
            }

            if (name.Length == 0)
            {
                _current = Discard;
                return;
            }

            if (text.StartsWith("- ", StringComparison.Ordinal))
            {
                text = text[2..].Trim();
            }

            var body = new Text(MaxTextLength);
            body.Append(text);
            string typeText = Clip(type, MaxNameLength);
            int existing = _params.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                _params[existing] = (_params[existing].Name, typeText, body);
            }
            else if (_params.Count < MaxEntries)
            {
                _params.Add((name, typeText, body));
            }
            else
            {
                body = Discard;
            }

            _current = body;
        }

        private void StartReturn(ReadOnlySpan<char> rest)
        {
            ReadOnlySpan<char> text = SplitType(rest, out ReadOnlySpan<char> type);
            _returnType = Clip(type, MaxNameLength);
            _current = _returns;
            _returns.Clear();
            _returns.Append(text);
        }

        private void StartTag(string name, ReadOnlySpan<char> rest)
        {
            if (_tags.Count >= MaxEntries)
            {
                _current = Discard;
                return;
            }

            var body = new Text(MaxTextLength);
            body.Append(rest);
            _tags.Add((name, body));
            _current = body;
        }

        // The first word and what follows it, trimmed.
        private static ReadOnlySpan<char> SplitWord(ReadOnlySpan<char> text, out ReadOnlySpan<char> word)
        {
            text = text.TrimStart();
            int end = 0;
            while (end < text.Length && !char.IsWhiteSpace(text[end]))
            {
                end++;
            }

            word = text[..end];
            return text[end..].Trim();
        }

        // A type in braces at the start, which may contain braces of its own, and what follows it.
        private static ReadOnlySpan<char> SplitType(ReadOnlySpan<char> text, out ReadOnlySpan<char> type)
        {
            text = text.TrimStart();
            type = default;
            if (!text.StartsWith("{", StringComparison.Ordinal))
            {
                return text;
            }

            int depth = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '{')
                {
                    depth++;
                }
                else if (text[i] == '}' && --depth == 0)
                {
                    type = text[1..i].Trim();
                    return text[(i + 1)..].Trim();
                }
            }

            // A brace that never closes is not a type: it is skipped like a word.
            return SplitWord(text, out _);
        }

        private static string Clip(ReadOnlySpan<char> text, int limit) =>
            text.Length <= limit ? text.ToString() : text[..limit].ToString();
    }
}

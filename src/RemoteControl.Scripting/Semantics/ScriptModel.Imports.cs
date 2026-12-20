namespace RemoteControl.Scripting.Semantics;

/// <summary>
/// The type an <c>import</c> brings into a script. The server reads <c>import a.class_b;</c> as "the type <c>b</c> is made by the
/// class <c>a.class_b</c>": <c>new b(arguments)</c> makes an object that joins the class and calls the class's public function
/// <c>b</c> on it (its constructor), and the value of the <c>new</c> is what that function returns.
/// </summary>
/// <param name="TypeName">The type, as the import writes it: the part of the class name after its last dot, without a <c>class_</c> start.</param>
/// <param name="ClassName">The imported class, as written.</param>
/// <param name="Start">Offset of the class name in the text.</param>
/// <param name="Length">Length of the class name in the text.</param>
public sealed record ImportedType(string TypeName, string ClassName, int Start, int Length);

// The types the imports of a script bring, read as the server reads them: a line "import name;" (spaces and tabs before, a "//"
// comment after), the name made of letters, digits, "_" and dots; the type is compared without case and the first import of a
// type is the one that counts.
public sealed partial class ScriptModel
{
    private IReadOnlyList<ImportedType> _importedTypes = [];

    /// <summary>The types the imports of the script bring, each type once (the first import of it), in the order written.</summary>
    public IReadOnlyList<ImportedType> ImportedTypes => _importedTypes;

    /// <summary>The import that brings a type, for <c>new TypeName(</c>.</summary>
    /// <param name="typeName">The name written after <c>new</c>; compared without case.</param>
    /// <returns>The imported type, or null when no import of the script brings it.</returns>
    public ImportedType? FindImportedType(string typeName)
    {
        if (string.IsNullOrEmpty(typeName))
        {
            return null;
        }

        foreach (ImportedType type in _importedTypes)
        {
            if (type.TypeName.Equals(typeName, StringComparison.OrdinalIgnoreCase))
            {
                return type;
            }
        }

        return null;
    }

    /// <summary>The type an imported class brings: its name after the last dot or slash, without a <c>class_</c> start (any case).</summary>
    /// <param name="className">The class as the import writes it.</param>
    /// <returns>The type name; empty when nothing is left.</returns>
    public static string ImportTypeName(string className)
    {
        string name = (className ?? string.Empty).Trim();
        int cut = name.LastIndexOfAny(['.', '/']);
        if (cut >= 0)
        {
            name = name[(cut + 1)..];
        }

        return name.StartsWith("class_", StringComparison.OrdinalIgnoreCase) ? name["class_".Length..] : name;
    }

    // Takes the imports of the joins that the server reads as imports: the type of each, the first of a type only.
    private void ReadImportedTypes()
    {
        List<ImportedType>? types = null;
        foreach (JoinInfo join in _joins)
        {
            if (!join.IsImport || !IsServerImport(join))
            {
                continue;
            }

            string typeName = ImportTypeName(join.ClassName);
            if (typeName.Length == 0 || (types ??= []).Exists(type => type.TypeName.Equals(typeName, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            types.Add(new ImportedType(typeName, join.ClassName, join.Start, join.Length));
        }

        _importedTypes = types is null ? [] : types.AsReadOnly();
    }

    // Whether an import is one the server takes: the line holds only spaces or tabs before "import", spaces or tabs between it and
    // the name (written without quotes), then ";", so that "import name" being typed, a quoted name and an import after other code
    // on its line bring nothing.
    private bool IsServerImport(JoinInfo join)
    {
        string text = Text;
        int start = join.Start;
        int end = start + join.Length;
        if (join.Length <= 0 || end > text.Length || !IsImportName(text.AsSpan(start, join.Length)))
        {
            return false;
        }

        int after = end;
        while (after < text.Length && text[after] is ' ' or '\t')
        {
            after++;
        }

        if (after >= text.Length || text[after] != ';')
        {
            return false;
        }

        int keyword = start;
        while (keyword > 0 && text[keyword - 1] is ' ' or '\t')
        {
            keyword--;
        }

        if (keyword == start || keyword < "import".Length
            || string.Compare(text, keyword - "import".Length, "import", 0, "import".Length, StringComparison.OrdinalIgnoreCase) != 0)
        {
            return false;
        }

        int lineStart = keyword - "import".Length;
        while (lineStart > 0 && text[lineStart - 1] is ' ' or '\t')
        {
            lineStart--;
        }

        return lineStart == 0 || text[lineStart - 1] is '\n' or '\r' or '﻿';
    }

    // A name as the server's import takes it: a letter or "_" first, then letters, digits, "_" and dots.
    private static bool IsImportName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty || !(char.IsAsciiLetter(name[0]) || name[0] == '_'))
        {
            return false;
        }

        foreach (char character in name)
        {
            if (!(char.IsAsciiLetterOrDigit(character) || character is '_' or '.'))
            {
                return false;
            }
        }

        return true;
    }
}

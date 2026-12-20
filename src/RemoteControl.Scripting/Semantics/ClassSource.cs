namespace RemoteControl.Scripting.Semantics;

/// <summary>What the editor knows of a class (or a weapon or an NPC) of the server.</summary>
/// <remarks>
/// Existence comes from the server's list alone; whether the account may read a script is learned only from its text arriving.
/// Nothing about the inside of a script is claimed unless it is <see cref="Readable"/>.
/// </remarks>
public enum ClassState
{
    /// <summary>The list is loaded and does not have the name.</summary>
    Missing,

    /// <summary>The text was asked for and has not arrived yet. This is never taken as missing.</summary>
    Loading,

    /// <summary>The text arrived and was read: <see cref="ClassLookup.Summary"/> holds what it declares.</summary>
    Readable,

    /// <summary>
    /// The name may exist but there is no text to read: no rights, no answer, no connection, too large, or the list is not
    /// loaded. Nothing is offered from it and nothing is reported about it.
    /// </summary>
    Unreadable,
}

/// <summary>What one script declares that another script can use: its functions, enums, imports and joins.</summary>
/// <param name="Name">The name of the script, as the server spells it.</param>
/// <param name="Functions">The named functions, of both sides, in the order written.</param>
/// <param name="Enums">The enums, in the order written.</param>
/// <param name="Imports">The classes the script imports, each once (names compare without case), in the order written.</param>
/// <param name="Joins">
/// The classes the script itself joins (a join of the whole script, not one of a <c>with</c> block, a Gui block or a
/// variable), each once, in the order written.
/// </param>
public sealed record ClassSummary(
    string Name,
    IReadOnlyList<FunctionInfo> Functions,
    IReadOnlyList<EnumInfo> Enums,
    IReadOnlyList<string> Imports,
    IReadOnlyList<string> Joins)
{
    /// <summary>The summary of a script read by <see cref="ScriptModel.Build"/>.</summary>
    /// <param name="name">The name of the script, as the server spells it.</param>
    /// <param name="model">The model of its text.</param>
    /// <returns>The summary; joins are those whose <see cref="JoinInfo.OwnerKey"/> is <c>script</c>.</returns>
    public static ClassSummary From(string name, ScriptModel model)
    {
        if (model is null)
        {
            return new ClassSummary(name ?? string.Empty, [], [], [], []);
        }

        var imports = new List<string>();
        var joins = new List<string>();
        var seenImports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenJoins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JoinInfo join in model.Joins)
        {
            if (string.IsNullOrWhiteSpace(join.ClassName))
            {
                continue;
            }

            if (join.IsImport)
            {
                if (seenImports.Add(join.ClassName))
                {
                    imports.Add(join.ClassName);
                }
            }
            else if (join.OwnerKey == "script" && seenJoins.Add(join.ClassName))
            {
                joins.Add(join.ClassName);
            }
        }

        return new ClassSummary(name ?? string.Empty, model.Functions, model.Enums, imports.AsReadOnly(), joins.AsReadOnly());
    }
}

/// <summary>
/// The answer of a <see cref="IClassSource"/> for one name. A <c>default</c> lookup reads as <see cref="ClassState.Missing"/>
/// but has no <see cref="ExactName"/>: a caller must never take a defaulted lookup as proof that a class does not exist. A
/// genuine answer always carries a name (the server's spelling, else the name as asked); <see cref="IsAnswer"/> says so, and
/// nothing is claimed about a class (missing, existing or its spelling) from a lookup that is not an answer.
/// </summary>
/// <param name="State">What is known of the script.</param>
/// <param name="ExactName">The name as the server spells it when the list has it, else the name as asked; never null in a genuine answer.</param>
/// <param name="Summary">What the script declares; only for <see cref="ClassState.Readable"/>, otherwise null.</param>
public readonly record struct ClassLookup(ClassState State, string ExactName, ClassSummary? Summary)
{
    /// <summary>Whether this is a genuine answer of a source: false for a <c>default</c> lookup, whose name is null.</summary>
    public bool IsAnswer => ExactName is not null;

    /// <summary>
    /// Whether the source cannot say that the name exists: the list is not loaded, it does not hold the name, the name cannot be
    /// asked, or the source failed. An <see cref="ClassState.Unreadable"/> answer with this set claims nothing, not even that the
    /// class is there; false (the default) means the list holds the name.
    /// </summary>
    public bool ExistenceUnknown { get; init; }
}

/// <summary>
/// Where the editor finds the scripts of the server that a script names: classes, weapons and NPCs. An implementation answers
/// at once from what it holds, may start reading a script it does not hold, and raises <see cref="Changed"/> when it learns
/// something, so that the editor asks again.
/// </summary>
public interface IClassSource
{
    /// <summary>Whether the server's list of classes reached the editor. Until it does, nothing is ever <see cref="ClassState.Missing"/>.</summary>
    bool IsListLoaded { get; }

    /// <summary>What is known of a class. Never blocks and never throws.</summary>
    /// <param name="name">The class, as the script writes it; names compare without case.</param>
    /// <returns><see cref="ClassState.Missing"/> only when the list is loaded and does not have the name.</returns>
    ClassLookup FindClass(string name);

    /// <summary>What is known of the script of a weapon. Never blocks and never throws.</summary>
    /// <param name="name">The weapon, as the script writes it.</param>
    /// <returns>The state of the weapon's script.</returns>
    ClassLookup FindWeapon(string name);

    /// <summary>What is known of the script of a database NPC. Never blocks and never throws.</summary>
    /// <param name="name">The NPC, as the script writes it.</param>
    /// <returns>The state of the NPC's script.</returns>
    ClassLookup FindNpc(string name);

    /// <summary>Raised when what the source knows changed: a script arrived, changed or became unreadable, or the list changed.</summary>
    event EventHandler? Changed;
}

/// <summary>The source used without a session: it knows no list and can read nothing.</summary>
public sealed class NoClassSource : IClassSource
{
    private NoClassSource()
    {
    }

    /// <summary>The one instance.</summary>
    public static NoClassSource Instance { get; } = new();

    /// <summary>Always false.</summary>
    public bool IsListLoaded => false;

    /// <summary>Never raised.</summary>
    public event EventHandler? Changed
    {
        add { }
        remove { }
    }

    /// <summary>Answers <see cref="ClassState.Unreadable"/>.</summary>
    /// <param name="name">The class.</param>
    /// <returns>An unreadable answer with the name as asked.</returns>
    public ClassLookup FindClass(string name) => Unreadable(name);

    /// <summary>Answers <see cref="ClassState.Unreadable"/>.</summary>
    /// <param name="name">The weapon.</param>
    /// <returns>An unreadable answer with the name as asked.</returns>
    public ClassLookup FindWeapon(string name) => Unreadable(name);

    /// <summary>Answers <see cref="ClassState.Unreadable"/>.</summary>
    /// <param name="name">The NPC.</param>
    /// <returns>An unreadable answer with the name as asked.</returns>
    public ClassLookup FindNpc(string name) => Unreadable(name);

    private static ClassLookup Unreadable(string name) => new(ClassState.Unreadable, name ?? string.Empty, null);
}

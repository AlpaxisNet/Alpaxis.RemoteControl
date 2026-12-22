using RemoteControl.Scripting.Semantics;
using RemoteControl.Scripting.Server;

namespace RemoteControl.Scripting.Intelligence;

/// <summary>What kind of object the expression before a <c>.</c> or <c>::</c> is.</summary>
public enum ReceiverKind
{
    /// <summary>Not known, or a value without members (a number, a boolean, nil).</summary>
    None,

    /// <summary>A player: <c>player</c>, <c>findplayer(...)</c> or a variable that holds one.</summary>
    Player,

    /// <summary>An NPC: <c>findnpc(...)</c> or a variable that holds one.</summary>
    Npc,

    /// <summary>A weapon: <c>findweapon(...)</c> or a variable that holds one.</summary>
    Weapon,

    /// <summary>A level: <c>level</c>, <c>findlevel(...)</c>, <c>player.level</c> or a variable that holds one.</summary>
    Level,

    /// <summary>The server's variables: <c>server</c>, <c>serverr</c> or <c>serveroptions</c>.</summary>
    Server,

    /// <summary>A Gui control: <c>this</c> in a <c>new GuiXxx() { }</c> block, or a variable given <c>new GuiXxx(...)</c>.</summary>
    Gui,

    /// <summary>A control profile (<c>GuiControlProfile</c>), such as the <c>profile</c> of a control.</summary>
    GuiProfile,

    /// <summary>A string: a literal, or a variable given one.</summary>
    String,

    /// <summary>An array: a literal list, or a variable given one.</summary>
    Array,

    /// <summary>A class named before <c>::</c>: its public functions.</summary>
    ClassStatic,

    /// <summary>An object made with <c>new Name(...)</c> that is neither a Gui control nor a profile.</summary>
    Class,

    /// <summary>An object that classes were joined to, where it was written (<c>temp.o.join("X")</c>, a <c>join</c> in a block).</summary>
    Joined,

    /// <summary>The object of the script itself: <c>this</c> outside every <c>with</c> and Gui block, or <c>thiso</c>.</summary>
    This,

    /// <summary>A show image (<c>TShowImg</c>): <c>findimg(...)</c>, <c>showimg(...)</c> and the like, or a variable that holds one.</summary>
    ShowImg,
}

/// <summary>The object before a <c>.</c> or <c>::</c>, as far as the script shows it.</summary>
/// <param name="Kind">What kind of object it is.</param>
/// <param name="TypeName">
/// The type, as the tables name it: <c>TServerPlayer</c> (<c>TPlayer</c> for <c>player</c> on the client side), <c>TServerNPC</c>, <c>TServerLevel</c>, <c>string</c>, <c>array</c>,
/// <c>GuiControlProfile</c>, <c>TShowImg</c>, <c>weapon</c>; the Gui class or the class as written for <see cref="ReceiverKind.Gui"/>,
/// <see cref="ReceiverKind.Class"/> and <see cref="ReceiverKind.ClassStatic"/>; for <see cref="ReceiverKind.Joined"/>, the type of
/// the object the classes were joined to (empty when it is not known). Empty for the other kinds.
/// </param>
/// <param name="Name">
/// What names this one object when the script shows it: the literal given to a finder (the NPC, weapon, level or player), the
/// value of a string, the class of <see cref="ReceiverKind.Class"/> (for <c>new Type(...)</c> of a type an import of the script
/// brings, the imported class; otherwise the name written) and of <see cref="ReceiverKind.ClassStatic"/>. Otherwise empty.
/// </param>
/// <param name="JoinedClasses">
/// The classes joined (by <c>join</c>, not <c>import</c>) to this object where it was written, each once in the order written: for
/// <see cref="ReceiverKind.Joined"/>, and for <see cref="ReceiverKind.This"/> the joins of the script. Empty otherwise.
/// </param>
/// <remarks>
/// Nothing here says that a class exists or can be read: a consumer reads the functions of <see cref="JoinedClasses"/>, of a
/// <see cref="ReceiverKind.ClassStatic"/> or <see cref="ReceiverKind.Class"/> class, or of an NPC or weapon, through the class
/// source, which gives nothing for what the account cannot read.
/// </remarks>
public sealed record Receiver(ReceiverKind Kind, string TypeName, string Name, IReadOnlyList<string> JoinedClasses)
{
    /// <summary>
    /// The scope word in lower case when the receiver is a bare scope word (<c>player</c>, <c>level</c>, <c>server</c>,
    /// <c>serverr</c>, <c>serveroptions</c>, <c>temp</c>, <c>client</c>, <c>clientr</c>, <c>this</c>, <c>thiso</c>); otherwise
    /// empty. The variables of the receiver are then the model's members of that scope
    /// (<see cref="ScriptModel.MembersVisibleAt"/> at the dot).
    /// </summary>
    public string Scope { get; init; } = string.Empty;

    /// <summary>
    /// For <see cref="ReceiverKind.Array"/>, what its elements are, as the model names types (<c>player</c>, <c>npc</c>, a class name);
    /// empty when it is not known, and for the other kinds.
    /// </summary>
    public string ElementType { get; init; } = string.Empty;
}

/// <summary>
/// Works out what the expression before a <c>.</c> (or <c>::</c>) is, from the model of the script, the server and Gui tables and
/// the API definitions: <c>player.</c>, <c>temp.w.</c>, <c>findnpc("Shop").</c>, <c>("text").</c>, <c>this.</c> in a <c>with</c>
/// or Gui block, <c>Class::</c>. Names compare without case.
/// </summary>
/// <remarks>
/// <para>
/// The resolution reads the tokens from the start of the function around the dot (the whole script outside functions) up to the
/// dot, and follows a chain of at most 64 tokens back from it. The type of a variable is the one the model gave it (the last
/// assignment in the text wins). When that last assignment could not be typed, the last finished assignment of the same variable
/// before the dot is used instead, so that an assignment being typed (<c>temp.v = temp.v.</c>) does not hide the type. A
/// <c>with</c> inside a <c>with</c> is followed 4 levels deep.
/// </para>
/// <para>
/// The class source is never asked: whether a class exists or can be read is the consumer's question. The methods never throw.
/// </para>
/// </remarks>
public static partial class ReceiverResolver
{
    private const int MaxNameLength = 128;
    private const int MaxJoinedClasses = 64;
    private const string PlayerType = "TServerPlayer";
    private const string NpcType = "TServerNPC";
    private const string LevelType = "TServerLevel";
    private const string ObjectType = "T\u0047raalVar";
    private const string ProfileType = "GuiControlProfile";

    private static readonly IReadOnlyList<string> NoClasses = [];
    private static readonly Receiver Unknown = new(ReceiverKind.None, string.Empty, string.Empty, NoClasses);

    /// <summary>The receiver of the <c>.</c> at an offset, or of the <c>::</c> whose first or second colon is at it.</summary>
    /// <param name="context">The model of the script and what goes with it.</param>
    /// <param name="dotOffset">The offset of the <c>.</c> (or of a colon of <c>::</c>) in the model's text.</param>
    /// <returns>
    /// Null when there is no receiver: the offset is not a <c>.</c> or <c>::</c> of code (it is in a comment, a string or a
    /// number, or out of the text), nothing that can have members comes before it, or the text is too large to be analysed. A
    /// receiver of kind <see cref="ReceiverKind.None"/> when something comes before it but what it is cannot be known.
    /// </returns>
    public static Receiver? Resolve(IntelligenceContext context, int dotOffset)
    {
        try
        {
            return ResolveDot(context, dotOffset);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// What <c>this</c> means at an offset: the Gui control of the innermost Gui block, what the expression of the innermost
    /// <c>with</c> is, or the script itself (<see cref="ReceiverKind.This"/>), with the classes joined there.
    /// </summary>
    /// <param name="context">The model of the script and what goes with it.</param>
    /// <param name="offset">An offset in the model's text.</param>
    /// <returns>The receiver, with <see cref="Receiver.Scope"/> <c>this</c>; null for an offset outside the text or a text too large to be analysed.</returns>
    public static Receiver? ThisAt(IntelligenceContext context, int offset)
    {
        try
        {
            if (context?.Model is not { } model || offset < 0 || offset > model.Text.Length || EditorLimits.IsLargeContent(model.Text))
            {
                return null;
            }

            return ThisOf(context, offset, depth: 0) with { Scope = "this" };
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The members the server and Gui tables give a receiver. On the server side: the members of the player, NPC or level type
    /// (or of a type of the tables made with <c>new</c>), with those every object has (<c>T\u0047raalVar</c>), which are also all that
    /// a weapon and the script's own object get from the tables. On the client side players, NPCs, weapons and levels have the
    /// members of the client's classes, and the script's own object gives nothing. The
    /// members of strings, arrays, Gui controls with what they return, profiles, show images and particle emitters come on both sides; a
    /// socket has those of its side. An object of a class the tables do not have,
    /// server variables, <see cref="ReceiverKind.ClassStatic"/> and <see cref="ReceiverKind.None"/> give nothing.
    /// </summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="side">The side of the script where the receiver is.</param>
    /// <returns>The members, each name once (the type's own first); empty for a null receiver.</returns>
    /// <remarks>
    /// The members of a particular Gui class (<c>GuiWindowCtrl.text</c>) are in the API definitions
    /// (<see cref="ApiDefinitionSet.MembersOf"/> of <see cref="Receiver.TypeName"/>), and the functions of classes, NPCs and
    /// weapons in the class source: they are not part of this list.
    /// </remarks>
    public static IReadOnlyList<ServerMember> ServerMembers(Receiver receiver, ScriptSide side)
    {
        try
        {
            if (receiver is null)
            {
                return [];
            }

            bool server = side == ScriptSide.Server;
            return receiver.Kind switch
            {
                ReceiverKind.Gui => GuiCatalog.MembersOf(receiver.TypeName ?? string.Empty),
                ReceiverKind.GuiProfile => GuiCatalog.ProfileMembers,
                ReceiverKind.ShowImg => ShowImageCatalog.Members,
                ReceiverKind.String => ServerCatalog.MembersOf("string"),
                ReceiverKind.Array => ServerCatalog.MembersOf("array"),
                ReceiverKind.Player => server ? WithObjectMembers(PlayerType) : ClientCatalog.MembersOf(receiver.TypeName ?? string.Empty),
                ReceiverKind.Npc => server ? WithObjectMembers(NpcType) : ClientCatalog.MembersOf(NpcType),
                ReceiverKind.Level => server ? WithObjectMembers(LevelType) : ClientCatalog.MembersOf(LevelType),
                ReceiverKind.Weapon when !server => ClientCatalog.MembersOf(ObjectTypes.ClientClassOf("weapon")),
                ReceiverKind.Weapon or ReceiverKind.This => server ? ServerCatalog.MembersOf(ObjectType) : [],
                ReceiverKind.Class or ReceiverKind.Joined => MembersOfType(receiver.TypeName ?? string.Empty, server),
                _ => [],
            };
        }
        catch (Exception)
        {
            return [];
        }
    }

    // The members of an object known only by its type name: a Gui class, a profile, a type of the server's tables, or the
    // members every object of the server has.
    private static IReadOnlyList<ServerMember> MembersOfType(string typeName, bool server)
    {
        if (typeName.Equals(ProfileType, StringComparison.OrdinalIgnoreCase))
        {
            return GuiCatalog.ProfileMembers;
        }

        // Only a Gui control class is a control: "new GuiHelpers()" may well be an object of a class or a template.
        if (GuiCatalog.IsControlType(typeName))
        {
            return GuiCatalog.MembersOf(typeName);
        }

        if (typeName.Equals("string", StringComparison.OrdinalIgnoreCase) || typeName.Equals("array", StringComparison.OrdinalIgnoreCase))
        {
            return ServerCatalog.MembersOf(typeName);
        }

        // What a control returns, a particle emitter, a socket. The server has a socket of its own.
        if (ClientCatalog.Has(typeName) && !(server && ServerCatalog.MembersOf(typeName).Count > 0))
        {
            return ClientCatalog.MembersOf(typeName);
        }

        // An object of a class (or joined to classes) whose type the tables do not have gets nothing from them: what it has comes
        // from its classes, read through the class source or not at all.
        return server && typeName.Length > 0 && ServerCatalog.MembersOf(typeName).Count > 0 ? WithObjectMembers(typeName) : [];
    }

    // The members of a type of the server followed by those of every object, each name once.
    private static List<ServerMember> WithObjectMembers(string typeName)
    {
        IReadOnlyList<ServerMember> own = ServerCatalog.MembersOf(typeName);
        var members = new List<ServerMember>(own.Count + 64);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ServerMember member in own)
        {
            if (names.Add(member.Name))
            {
                members.Add(member);
            }
        }

        if (!typeName.Equals(ObjectType, StringComparison.OrdinalIgnoreCase))
        {
            foreach (ServerMember member in ServerCatalog.MembersOf(ObjectType))
            {
                if (names.Add(member.Name))
                {
                    members.Add(member);
                }
            }
        }

        return members;
    }

    private static Receiver Make(ReceiverKind kind, string typeName, string name = "") => new(kind, typeName, name, NoClasses);

    private static string Short(string? value) => value is { Length: <= MaxNameLength } ? value : string.Empty;

    // What a type of the model (or of a table) makes of a receiver: null for an empty type, which says nothing. The model, when
    // given, says which types its imports bring.
    private static Receiver? FromType(string? type, string? argument, IReadOnlyList<string>? values, ApiDefinitionSet api, ScriptModel? model)
    {
        if (string.IsNullOrEmpty(type))
        {
            return null;
        }

        if (type.Length > MaxNameLength)
        {
            return Unknown;
        }

        if (ObjectTypes.ElementOf(type) is { Length: > 0 } element)
        {
            return Make(ReceiverKind.Array, "array") with { ElementType = element };
        }

        return ScriptModel.FoldName(type) switch
        {
            "number" or "bool" or "boolean" or "nil" or "null" or "integer" or "int" or "float" or "object" => Unknown,
            "string" => Make(ReceiverKind.String, "string", values is { Count: 1 } ? Short(values[0]) : string.Empty),
            "array" => Make(ReceiverKind.Array, "array"),
            "player" => Make(ReceiverKind.Player, PlayerType, Short(argument)),
            "tplayer" => Make(ReceiverKind.Player, ClientCatalog.OwnPlayerType),
            "npc" => Make(ReceiverKind.Npc, NpcType, Short(argument)),
            "weapon" => Make(ReceiverKind.Weapon, "weapon", Short(argument)),
            "level" => Make(ReceiverKind.Level, LevelType, Short(argument)),
            "showimg" or "tshowimg" => Make(ReceiverKind.ShowImg, ShowImageCatalog.TypeName),
            _ => FromTypeName(type, api, model),
        };
    }

    // The object "new Name(...)" makes: an object of the class an import of the script brings the type from (the server joins it
    // to the class and calls the class's constructor, before any type of its own), a profile, a Gui control (a known one, or a Gui
    // name the API has members for), an object of a class of the client's or the server's own (which has no script of that name to
    // read), or an object of a class of that name.
    private static Receiver FromTypeName(string type, ApiDefinitionSet api, ScriptModel? model)
    {
        if (type.Length is 0 or > MaxNameLength)
        {
            return Unknown;
        }

        if (model?.FindImportedType(type) is { } imported && imported.ClassName.Length <= MaxNameLength)
        {
            return Make(ReceiverKind.Class, type, imported.ClassName);
        }

        if (type.Equals(ProfileType, StringComparison.OrdinalIgnoreCase))
        {
            return Make(ReceiverKind.GuiProfile, ProfileType);
        }

        if (GuiCatalog.IsControlType(type)
            || (type.StartsWith("Gui", StringComparison.OrdinalIgnoreCase) && api.MembersOf(type).Count > 0))
        {
            return Make(ReceiverKind.Gui, type);
        }

        return ClientCatalog.Has(type) ? Make(ReceiverKind.Class, type) : Make(ReceiverKind.Class, type, type);
    }

    // The object of a Gui block: a profile for "new GuiControlProfile", else a control of the class written (GuiControl when
    // nothing is written).
    private static Receiver FromGuiBlock(string typeName, ApiDefinitionSet api)
    {
        if (string.IsNullOrEmpty(typeName))
        {
            return Make(ReceiverKind.Gui, "GuiControl");
        }

        Receiver receiver = FromTypeName(typeName, api, model: null);
        return receiver.Kind == ReceiverKind.GuiProfile ? receiver : Make(ReceiverKind.Gui, Short(typeName));
    }

    // The object of the script, with the classes the script joins.
    private static Receiver ScriptThis(ScriptModel model) =>
        new(ReceiverKind.This, string.Empty, string.Empty, JoinsOf(model, "script", string.Empty));

    // What "this" means at an offset; "depth" counts the with blocks whose expressions are being read.
    private static Receiver ThisOf(IntelligenceContext context, int offset, int depth)
    {
        ScriptModel model = context.Model;
        int index = model.ScopeIndexAt(offset);
        for (int guard = 0; index > 0 && model.Scopes[index].Kind is not (ScopeKind.With or ScopeKind.Gui) && guard < ScriptModel.MaxScopes; guard++)
        {
            index = model.ScopeParent(index);
        }

        if (index <= 0 || index >= model.Scopes.Count)
        {
            return ScriptThis(model);
        }

        ScopeBlock block = model.Scopes[index];
        Receiver around = block.Kind == ScopeKind.Gui
            ? FromGuiBlock(block.TypeName, ApiOf(context))
            : ChainReader.ReadWith(context, block, depth);
        IReadOnlyList<string> joined = JoinsOf(model, block.Key, string.Empty);
        return joined.Count > 0 ? new Receiver(ReceiverKind.Joined, around.TypeName, around.Name, joined) : around;
    }

    // The classes joined (not imported) by an owner of the model to a receiver written as "receiver" (with no spaces and in
    // lower case; empty for the owner's own joins), each once in the order written.
    private static IReadOnlyList<string> JoinsOf(ScriptModel model, string ownerKey, string receiver)
    {
        List<string>? classes = null;
        HashSet<string>? seen = null;
        foreach (JoinInfo join in model.Joins)
        {
            if (join.IsImport || join.OwnerKey != ownerKey || string.IsNullOrWhiteSpace(join.ClassName)
                || !SameReceiver(join.Receiver, receiver))
            {
                continue;
            }

            seen ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (seen.Add(join.ClassName))
            {
                (classes ??= []).Add(join.ClassName);
                if (classes.Count >= MaxJoinedClasses)
                {
                    break;
                }
            }
        }

        return classes is null ? NoClasses : classes.AsReadOnly();
    }

    // Whether a receiver as written is the same as one without spaces and in lower case (ASCII letters only, as names compare).
    private static bool SameReceiver(string written, string normalized)
    {
        int position = 0;
        foreach (char character in written)
        {
            if (char.IsWhiteSpace(character))
            {
                continue;
            }

            char folded = character is >= 'A' and <= 'Z' ? (char)(character + 32) : character;
            if (position >= normalized.Length || normalized[position] != folded)
            {
                return false;
            }

            position++;
        }

        return position == normalized.Length;
    }

    private static ApiDefinitionSet ApiOf(IntelligenceContext context) => context.Api ?? ApiDefinitionSet.BuiltInOnly;

    private static Receiver? ResolveDot(IntelligenceContext context, int dotOffset)
    {
        if (context?.Model is not { } model)
        {
            return null;
        }

        string text = model.Text;
        if (dotOffset < 0 || dotOffset >= text.Length || EditorLimits.IsLargeContent(text))
        {
            return null;
        }

        int dot = dotOffset;
        bool isStatic = false;
        switch (text[dot])
        {
            case '.':
                // ".5" is a number, wherever it is.
                if (dot + 1 < text.Length && TextHelpers.IsDigit(text[dot + 1]))
                {
                    return null;
                }

                break;
            case ':':
                isStatic = true;
                if (dot > 0 && text[dot - 1] == ':')
                {
                    dot--;
                }
                else if (dot + 1 >= text.Length || text[dot + 1] != ':')
                {
                    return null;
                }

                break;
            default:
                return null;
        }

        // The tokens are read from the brace of the function around the dot, a place that is code, or from the start.
        int start = model.FunctionAt(dot) is { BodyStart: >= 0 } function && function.BodyStart < dot && text[function.BodyStart] == '{'
            ? function.BodyStart
            : 0;
        int end = Math.Min(text.Length, dot + (isStatic ? 2 : 1));
        return ChainReader.ReadDot(context, text.Substring(start, end - start), start, dot, isStatic);
    }
}

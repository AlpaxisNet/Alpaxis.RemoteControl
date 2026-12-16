using RemoteControl.Scripting.Semantics;
using RemoteControl.Scripting.Server;

namespace RemoteControl.Scripting.Intelligence;

// The texts of a hover: how a function, a member of the server, an API entry, an enum or a class is written as blocks, and how
// the blocks are kept to the size of a hover. The signature help takes its definitions from the same resolution.
public static partial class ScriptIntelligence
{
    private static EnumMember? FindEnumMember(EnumInfo enumeration, string word) =>
        enumeration.Members.FirstOrDefault(member => member.Name.Equals(word, StringComparison.OrdinalIgnoreCase));

    // A named enum by its name, or a member of an enum without a name alone.
    private static List<HoverBlock>? EnumHover(IReadOnlyList<EnumInfo> enums, string word, string origin)
    {
        if (MatchEnum(enums, word) is not { } match)
        {
            return null;
        }

        return match.Member is { } member
            ? EnumMemberBlocks(member, match.Enum)
            :
            [
                new HoverBlock("enum " + match.Enum.Name, true),
                new HoverBlock("Members: " + Listed(match.Enum.Members.Select(item => item.Name).ToList()) + "\n" + origin, false),
            ];
    }

    // The first enum a bare word names: a named enum by its name (Member null), or a member of an enum without a name.
    private static (EnumInfo Enum, EnumMember? Member)? MatchEnum(IReadOnlyList<EnumInfo> enums, string word)
    {
        foreach (EnumInfo enumeration in enums)
        {
            if (enumeration.Name.Length > 0 && enumeration.Name.Equals(word, StringComparison.OrdinalIgnoreCase))
            {
                return (enumeration, null);
            }

            if (enumeration.Name.Length == 0 && FindEnumMember(enumeration, word) is { } member)
            {
                return (enumeration, member);
            }
        }

        return null;
    }

    private static List<HoverBlock> EnumMemberBlocks(EnumMember member, EnumInfo enumeration) =>
    [
        new HoverBlock(member.Name + (member.Value is { Length: > 0 } value ? " = " + value : string.Empty), true),
        new HoverBlock(enumeration.Name.Length == 0 ? "Member of enum (without a name)" : "Member of enum " + enumeration.Name, false),
    ];

    // A constant: "const NAME = value", then what it is (with the type of a literal value) and its side, then its comment.
    private static List<HoverBlock> ConstantBlocks(ConstantInfo constant)
    {
        var blocks = new List<HoverBlock>
        {
            new(ConstantSignature(constant), true),
            new("Constant" + (constant.Type.Length > 0 ? " · " + constant.Type : string.Empty) + " · " + SideText(constant.Side), false),
        };
        if (constant.Doc.Length > 0)
        {
            blocks.Add(new HoverBlock(constant.Doc, false));
        }

        return blocks;
    }

    // A function of a script: its signature, then its kind, side, visibility and origin, then its JSDoc. "origin" is where it
    // comes from ("In this script", "From class X").
    private static (List<HoverBlock>, ApiDefinition) FunctionHover(FunctionInfo function, string? origin)
    {
        ApiDefinition definition = FunctionDefinition(function);
        var facts = new List<string> { "Function", SideText(function.Side) };
        if (function.Visibility != FunctionVisibility.Implicit)
        {
            facts.Add(function.Visibility == FunctionVisibility.Public ? "Public" : "Private");
        }

        if (origin is not null)
        {
            facts.Add(origin);
        }

        var blocks = new List<HoverBlock> { new(definition.Signature, true), new(string.Join(" · ", facts), false) };
        string documentation = (function.Doc ?? JsDoc.Empty).ToText();
        if (documentation.Length > 0)
        {
            blocks.Add(new HoverBlock(documentation, false));
        }

        return (blocks, definition);
    }

    // A member, global or event of the server's tables or the Gui tables. The members common to every Gui control share one
    // sentence of help that says nothing about them, so their text says what is known instead: kind, owner and type.
    private static (List<HoverBlock>, ApiDefinition) ServerMemberHover(ServerMember member, string owner, ScriptSide side)
    {
        bool callable = member.Kind is ServerMemberKind.Function or ServerMemberKind.Event;
        bool common = member.Receiver.Equals(CommonGuiReceiver, StringComparison.OrdinalIgnoreCase);
        string kind = member.Kind switch
        {
            ServerMemberKind.Function => common ? "Method" : "Function",
            ServerMemberKind.Event => "Event",
            ServerMemberKind.ReadOnlyProperty => "Read-only property",
            ServerMemberKind.Variable => "Variable",
            _ => "Property",
        };
        string ownerText = owner.Length == 0 ? " of the server" : " of " + owner;
        if (common)
        {
            ownerText += ", common to every Gui control";
        }

        var lines = new List<string> { kind + ownerText + " · " + SideText(side) };
        if (member.Returns.Length > 0)
        {
            lines.Add((callable ? "Returns: " : "Type: ") + member.Returns);
        }

        var definition = new ApiDefinition(member.Name, kind.ToLowerInvariant(), member.Parameters, member.Returns, string.Empty, common ? string.Empty : member.Help);
        var blocks = new List<HoverBlock> { new(callable ? definition.Signature : member.Name, true), new(string.Join('\n', lines), false) };
        if (!common && member.Help.Length > 0)
        {
            blocks.Add(new HoverBlock(member.Help, false));
        }

        return (blocks, definition);
    }

    // An entry of the API, as the old hover shows it; a property without parentheses.
    private static (List<HoverBlock>, ApiDefinition) ApiHover(ApiDefinition definition)
    {
        bool value = definition.Type.ToLowerInvariant() is "property" or "variable";
        var blocks = new List<HoverBlock> { new(value ? definition.Name : definition.Signature, true) };
        if (definition.Info.Length > 0)
        {
            blocks.Add(new HoverBlock(definition.Info, false));
        }

        return (blocks, definition);
    }

    // Who has a member: the Gui class of a control, else the type the tables give it.
    private static string OwnerOf(Receiver receiver, ServerMember member) =>
        receiver.Kind == ReceiverKind.Gui && receiver.TypeName.Length is > 0 and <= MaxName ? receiver.TypeName : member.Receiver;

    private static string SideText(ScriptSide side) => side == ScriptSide.Client ? "Client side" : "Server side";

    // Whether a class name may be looked up and talked about: the one rule of ClassNames.IsSafe.
    private static bool IsAskableClass(string? name) => ClassNames.IsSafe(name);

    private static string Listed(IReadOnlyList<string> names) =>
        string.Join(", ", names.Take(MaxNamesListed).Select(name => Clip(name, MaxName))) + (names.Count > MaxNamesListed ? ", ..." : string.Empty);

    // The blocks cut to the size of a hover: each block at most MaxHoverBlock characters, the whole text (with a separator of up
    // to two characters between blocks) at most MaximumHoverLength.
    private static List<HoverBlock> Bounded(List<HoverBlock> blocks)
    {
        var bounded = new List<HoverBlock>(blocks.Count);
        int total = 0;
        foreach (HoverBlock block in blocks)
        {
            int separator = bounded.Count == 0 ? 0 : 2;
            int room = Math.Min(MaxHoverBlock, MaximumHoverLength - total - separator);
            if (room < 2)
            {
                break;
            }

            string text = Clip(block.Text ?? string.Empty, room);
            bounded.Add(block with { Text = text });
            total += separator + text.Length;
        }

        return bounded;
    }

    // A text of at most "limit" characters (limit at least 2): a longer one is cut, never inside a surrogate pair, and ends with "…".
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
}

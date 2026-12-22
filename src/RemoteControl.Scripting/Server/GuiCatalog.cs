namespace RemoteControl.Scripting.Server;

/// <summary>
/// The members of the Gui objects a clientside script creates: the common members of every control (<c>GuiControl</c>) and the
/// members of a control profile (<c>GuiControlProfile</c>, with the type of each value). The control members and the profile
/// types come from the author's other client, re-typed here as data; the profile's 52 entries are those of the game server's help
/// (<c>gs2-serverside.md</c>, "The other classes of the help"), spelled the way scripts usually write them. Tables are built once.
/// </summary>
public static class GuiCatalog
{
    private const string ControlReceiver = "GuiControl";
    private const string ProfileReceiver = "GuiControlProfile";

    private static readonly string[] ControlTypes =
    [
        "GuiControl", "GuiMLTextCtrl", "GuiScrollCtrl", "GuiTextCtrl", "GuiTextEditCtrl", "GuiTextListCtrl", "GuiArrayCtrl", "GuiButtonCtrl",
        "GuiBitmapCtrl", "GuiBitmapButtonCtrl", "GuiCheckBoxCtrl", "GuiContainer", "GuiWindowCtrl", "GuiCanvas", "GuiPopUpMenuCtrl",
        "GuiShowImgCtrl", "GuiStretchCtrl", "GuiProgressCtrl", "GuiRadioCtrl", "GuiHtmlCtrl",
    ];

    private static readonly Lazy<IReadOnlyList<ServerMember>> Control = new(BuildControlMembers);
    private static readonly Lazy<IReadOnlyList<ServerMember>> Profile = new(BuildProfileMembers);

    /// <summary>Every member common to the Gui controls (<c>GuiControl</c>), properties and methods; the type of a value is in <see cref="ServerMember.Returns"/> when the help gives one.</summary>
    public static IReadOnlyList<ServerMember> ControlMembers => Control.Value;

    /// <summary>The members of a control profile (<c>GuiControlProfile</c>); a property's value type is in <see cref="ServerMember.Returns"/>.</summary>
    public static IReadOnlyList<ServerMember> ProfileMembers => Profile.Value;

    /// <summary>The names of the Gui control classes a script can create, <c>GuiControl</c> itself included, in the order the editor lists them.</summary>
    internal static IReadOnlyList<string> ControlTypeNames => ControlTypes;

    /// <summary>Whether a name is one of the Gui control classes, also one only the client's table has (<c>GuiWindowCtrl</c>, <c>GuiTextCtrl</c>...), compared without regard to case.</summary>
    /// <param name="name">The type name; null or empty gives false.</param>
    public static bool IsControlType(string name)
    {
        if (string.IsNullOrEmpty(name) || !name.StartsWith("Gui", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (string known in ControlTypes)
        {
            if (string.Equals(known, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return ClientCatalog.IsControl(name);
    }

    /// <summary>The members of a Gui control: those common to every control, then those of its class.</summary>
    /// <param name="typeName">The class of the control; one no table has gives the common members.</param>
    public static IReadOnlyList<ServerMember> MembersOf(string typeName)
    {
        var members = new List<ServerMember>(ControlMembers);
        var names = new HashSet<string>(members.Select(member => member.Name), StringComparer.OrdinalIgnoreCase);
        members.AddRange(ClientCatalog.MembersOf(ClientCatalog.IsControl(typeName) ? typeName : ControlReceiver).Where(member => names.Add(member.Name)));
        return members;
    }

    private static List<ServerMember> BuildControlMembers()
    {
        var members = new List<ServerMember>();
        foreach (string name in (string[])
        [
            "active", "awake", "canMove", "canResize", "clipChildren", "clipMove", "clipToBounds", "controls", "cursor",
            "editing", "extent", "flickering", "flickerTime", "height", "hint", "horizSizing", "layer", "minExtent",
            "minSize", "parent", "position", "profile", "resizeHeight", "resizeWidth", "scrollLineX", "scrollLineY",
            "showHint", "useOwnProfile", "vertSizing", "visible", "width", "x", "y",
        ])
        {
            string type = name switch
            {
                "profile" => ProfileReceiver,
                "parent" => ControlReceiver,
                "controls" => ControlReceiver + ObjectTypes.ListSuffix,
                _ => string.Empty,
            };
            members.Add(new ServerMember(ControlReceiver, name, ServerMemberKind.Property, [], type, "A property common to the Gui controls."));
        }

        foreach ((string name, string[] parameters) in (ReadOnlySpan<(string, string[])>)
        [
            ("addControl", ["control"]), ("removeControl", ["control"]), ("clearControls", []),
            ("makeFirstResponder", ["bool"]), ("isFirstResponder", []), ("bringToFront", []), ("pushToBack", []),
            ("show", []), ("hide", []), ("showTop", []), ("destroy", []), ("getParent", []), ("getRoot", []),
            ("globalToLocalCoord", ["coord"]), ("localToGlobalCoord", ["coord"]), ("resize", ["x", "y", "width", "height"]),
            ("tabFirst", []),
        ])
        {
            members.Add(new ServerMember(ControlReceiver, name, ServerMemberKind.Function, parameters, name is "getParent" or "tabFirst" ? ControlReceiver : string.Empty, "A method common to the Gui controls."));
        }

        return members;
    }

    private static List<ServerMember> BuildProfileMembers()
    {
        var members = new List<ServerMember>();
        foreach ((string name, string type, string help) in (ReadOnlySpan<(string, string, string)>)
        [
            ("align", "string", "The text alignment."),
            ("autoSizeHeight", "boolean", "Whether a control sizes its height to its content."),
            ("autoSizeWidth", "boolean", "Whether a control sizes its width to its content."),
            ("backgroundInset", "string", "The inset applied when the background is drawn."),
            ("bitmap", "string", "The bitmap of the profile."),
            ("border", "integer", "The border style."),
            ("borderColor", "array", "The border color."),
            ("borderColorHL", "array", "The border color when highlighted."),
            ("borderColorNA", "array", "The border color when disabled."),
            ("borderThickness", "integer", "The border thickness."),
            ("boxExtent", "string", "The size of the boxes of a GuiCheckBoxCtrl."),
            ("canKeyFocus", "boolean", "Whether a control can take the keyboard focus."),
            ("cursorColor", "array", "The color of the text cursor."),
            ("fillColor", "array", "The fill color."),
            ("fillColorHL", "array", "The fill color when highlighted."),
            ("fillColorNA", "array", "The fill color when disabled."),
            ("fillOnlyNonChildArea", "boolean", "When opaque, fill only the part not covered by child controls."),
            ("focusOnShow", "boolean", "Whether a control takes the keyboard focus when it is shown."),
            ("fontColor", "array", "The font color."),
            ("fontColorHL", "array", "The font color when highlighted."),
            ("fontColorLink", "array", "The font color of a link."),
            ("fontColorLinkHL", "array", "The font color of a link when highlighted."),
            ("fontColorNA", "array", "The font color when disabled."),
            ("fontColorSEL", "array", "The font color when selected."),
            ("fontSize", "integer", "The font size."),
            ("fontStyle", "string", "The font style."),
            ("fontStyleControlWords", "string", "The font style of control words."),
            ("fontStyleIdentifiers", "string", "The font style of identifiers."),
            ("fontStyleNumbers", "string", "The font style of numbers."),
            ("fontStyleStrings", "string", "The font style of strings."),
            ("fontType", "string", "The name of the font."),
            ("gradientColor", "string", "The second color of a gradient."),
            ("justify", "string", "The same as align."),
            ("lineSpacing", "integer", "The space between lines of text."),
            ("modal", "boolean", "Whether a control is modal."),
            ("mouseOverSelected", "boolean", "Whether the pointer over a control shows it as selected."),
            ("numbersOnly", "boolean", "Whether a GuiTextEditCtrl accepts only numbers."),
            ("opaque", "boolean", "Whether the background is drawn opaque."),
            ("overrideStyleFont", "boolean", "Set to true to replace the font attributes of the Gui style."),
            ("returnTab", "boolean", "Whether the control keeps the tab and return keys."),
            ("shadowColor", "array", "The color of the text shadow."),
            ("shadowOffset", "array", "The offset of the text shadow."),
            ("soundButtonDown", "string", "The sound played when a button is pressed."),
            ("soundButtonOver", "string", "The sound played when the pointer enters a button."),
            ("tab", "boolean", "Whether a control takes part in the tab order."),
            ("textGradient", "boolean", "Whether the text is drawn with a gradient."),
            ("textOffset", "string", "The offset of the text."),
            ("textShadow", "boolean", "Whether the text has a shadow."),
            ("transparency", "float", "The transparency."),
        ])
        {
            members.Add(new ServerMember(ProfileReceiver, name, ServerMemberKind.Property, [], type, help));
        }

        members.Add(new ServerMember(ProfileReceiver, "getTextHeight", ServerMemberKind.Function, [], "integer", "The height of text drawn with the font of the profile."));
        members.Add(new ServerMember(ProfileReceiver, "getTextWidth", ServerMemberKind.Function, ["text"], "integer", "The width of text drawn with the font of the profile."));
        members.Add(new ServerMember(ProfileReceiver, "preloadFont", ServerMemberKind.Function, [], string.Empty, "Loads the font of the profile and keeps it in memory until a script calls freeAllResources()."));
        return members;
    }
}

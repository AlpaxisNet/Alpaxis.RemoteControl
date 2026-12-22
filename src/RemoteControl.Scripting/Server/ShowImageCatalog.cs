namespace RemoteControl.Scripting.Server;

/// <summary>
/// The image that <c>findimg(...)</c>, <c>showimg(...)</c> and the other show functions return (<c>TShowImg</c>). The members and
/// their types are those the Alpaxis client registers for the class (<c>TShowImgProperties.cs</c> of Alpaxis.Suite), with the
/// <c>level</c> it has from <c>TLevelObject</c>. The server's help only calls the value "object". The table is built once.
/// </summary>
public static class ShowImageCatalog
{
    /// <summary>The name of the type.</summary>
    public const string TypeName = "TShowImg";

    private static readonly Lazy<IReadOnlyList<ServerMember>> All = new(Build);

    /// <summary>The members of a show image; a property's value type is in <see cref="ServerMember.Returns"/>.</summary>
    public static IReadOnlyList<ServerMember> Members => All.Value;

    /// <summary>Whether a function returns a show image.</summary>
    /// <param name="name">The function's name in lower case.</param>
    internal static bool IsReturnedBy(string name) =>
        name is "findimg" or "showimg" or "showimg2" or "showani" or "showani2" or "showpoly" or "showpoly2" or "showtext" or "showtext2";

    private static ServerMember[] Build() =>
    [
        Member("actor", "object", "The animated object of an image that shows an animation (read only).", readOnly: true),
        Member("alpha", "float", "The opacity, from 0 (invisible) to 1."),
        Member("angle", "float", "The direction of a particle's movement, in radians."),
        Member("ani", "string", "The animation shown."),
        Member("attachoffset", "string", "The offset from the owner of an image attached to it."),
        Member("attachtoowner", "boolean", "Whether the image moves with its owner."),
        Member("blue", "float", "The blue part of the colour, from 0 to 1."),
        Member("code", "string", "The letter code of the text, such as \"c\" for centered."),
        Member("dimension", "integer", "The dimension of the points of the polygon: 2 or 3."),
        Member("dir", "integer", "The direction of the animation shown."),
        Member("emitter", "TParticleEmitter", "The particle emitter of the image (read only).", readOnly: true),
        Member("flashfile", "string", "The flash file shown."),
        Member("font", "string", "The font of the text."),
        Member("green", "float", "The green part of the colour, from 0 to 1."),
        Member("height", "float", "The height."),
        Member("image", "string", "The image file shown."),
        Member("imageindex", "integer", "The index of the image (read only).", readOnly: true),
        Member("layer", "integer", "The layer the image is drawn on."),
        Member("level", "level", "The level the image is in (read only).", readOnly: true),
        Member("lifetime", "float", "How long a particle lives, in seconds."),
        Member("mode", "integer", "The drawing mode: 0 add, 1 transparent, 2 subtract, 3 daynight."),
        Member("movementvector", "string", "The movement of a particle: angle, zangle and speed."),
        Member("parth", "integer", "The height of the part of the image shown."),
        Member("partw", "integer", "The width of the part of the image shown."),
        Member("partx", "integer", "The left edge of the part of the image shown."),
        Member("party", "integer", "The top edge of the part of the image shown."),
        Member("playerlook", "boolean", "Whether the animation takes its head, body, sword, shield and attributes from the owner."),
        Member("polygon", "array", "The points of the polygon shown."),
        Member("position", "string", "The position: x, y and z."),
        Member("red", "float", "The red part of the colour, from 0 to 1."),
        Member("rotation", "float", "The rotation, in radians."),
        Member("rotationcenter", "string", "The point the image turns around; used when useowncenter is true."),
        Member("shader", "object", "The shader the image is drawn with."),
        Member("shadowcolor", "string", "The colour of the text's shadow."),
        Member("shadowoffset", "string", "The offset of the text's shadow."),
        Member("sound", "string", "The sound of the image."),
        Member("speed", "float", "The speed of a particle."),
        Member("spin", "float", "How fast the image turns."),
        Member("stretchx", "float", "The horizontal stretch."),
        Member("stretchy", "float", "The vertical stretch."),
        Member("style", "string", "The style of the text, such as \"b\" for bold."),
        Member("text", "string", "The text shown."),
        Member("textshadow", "boolean", "Whether the text has a shadow."),
        Member("uniqueparticle", "boolean", "Whether each particle keeps its own data (for emitters of texts)."),
        Member("useowncenter", "boolean", "Whether the image turns around rotationcenter instead of its middle."),
        Member("width", "float", "The width."),
        Member("x", "float", "The horizontal position."),
        Member("y", "float", "The vertical position."),
        Member("z", "float", "The height above the ground."),
        Member("zangle", "float", "The vertical direction of a particle's movement, in radians."),
        Member("zoom", "float", "The size: 1 is the image's own."),
    ];

    private static ServerMember Member(string name, string type, string help, bool readOnly = false) =>
        new(TypeName, name, readOnly ? ServerMemberKind.ReadOnlyProperty : ServerMemberKind.Property, [], type, help);
}

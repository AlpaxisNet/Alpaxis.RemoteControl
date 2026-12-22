namespace RemoteControl.Scripting.Server;

// The web and SQL requests and the drawing panel of the game server, from ServerScriptNetworkHttpRequestProperties.cs,
// ServerScriptNetworkCurlRequestProperties.cs, ServerScriptDataRequestProperties.cs and ServerScriptDrawingPanelProperties.cs of
// Alpaxis.Suite: the inventory the other tables come from has no member tables for them.
public static partial class ServerCatalog
{
    private const string Http = "THTTPRequest";
    private const string Curl = "TCURLRequest";
    private const string Sql = "TSQLRequest";
    private const string Panel = "TDrawingPanel";

    private static ServerMember[] RequestData() =>
    [
        M(Http, "address", ServerMemberKind.ReadOnlyProperty, "string", "The address of the server that answered."),
        M(Http, "allowredirectext", ServerMemberKind.Property, "boolean", "Whether a redirected game file may take the redirected file's extension (by default true)."),
        M(Http, "contentlanguage", ServerMemberKind.ReadOnlyProperty, "string", "The answer's language."),
        M(Http, "contentlength", ServerMemberKind.ReadOnlyProperty, "integer", "The answer's length."),
        M(Http, "contenttype", ServerMemberKind.ReadOnlyProperty, "string", "The answer's content type."),
        M(Http, "downloadcomplete", ServerMemberKind.ReadOnlyProperty, "boolean", "Whether the answer is in."),
        M(Http, "file", ServerMemberKind.ReadOnlyProperty, "string", "The file asked for."),
        M(Http, "fulldata", ServerMemberKind.ReadOnlyProperty, "string", "The whole body of the answer."),
        M(Http, "gamefile", ServerMemberKind.ReadOnlyProperty, "string", "The game file the data is saved as."),
        M(Http, "lastdatatime", ServerMemberKind.ReadOnlyProperty, "float", "The time the answer's data arrived."),
        M(Http, "lastmodified", ServerMemberKind.ReadOnlyProperty, "string", "The answer's modification time, as the server wrote it."),
        M(Http, "location", ServerMemberKind.ReadOnlyProperty, "string", "The redirection location."),
        M(Http, "port", ServerMemberKind.ReadOnlyProperty, "integer", "The web server's port."),
        M(Http, "returncode", ServerMemberKind.ReadOnlyProperty, "integer", "The HTTP status code of the answer (0 without one)."),
        M(Http, "returnmessage", ServerMemberKind.ReadOnlyProperty, "string", "The status text of the answer."),
        M(Http, "server", ServerMemberKind.ReadOnlyProperty, "string", "The web server's name."),
        M(Http, "url", ServerMemberKind.ReadOnlyProperty, "string", "The URL asked for."),
        M(Http, "objecttype", ServerMemberKind.Function, "string", "Returns the object's type, THTTPRequest."),

        M(Curl, "data", ServerMemberKind.ReadOnlyProperty, "string", "The data the server returned."),
        M(Curl, "headers", ServerMemberKind.Property, "array", "The HTTP header lines to send, as an array of texts."),
        M(Curl, "post", ServerMemberKind.Property, "boolean", "Whether a POST is sent instead of a GET (by default false)."),
        M(Curl, "postdata", ServerMemberKind.Property, "string", "The data a POST sends."),
        M(Curl, "quick", ServerMemberKind.Property, "boolean", "Whether the server's certificate is accepted without checking it (same as skipsslverification)."),
        M(Curl, "returncode", ServerMemberKind.ReadOnlyProperty, "integer", "The HTTP status code of the answer (0 without one)."),
        M(Curl, "skipsslverification", ServerMemberKind.Property, "boolean", "Whether the server's certificate is accepted without checking it (by default false)."),
        M(Curl, "url", ServerMemberKind.Property, "string", "The URL to request."),
        M(Curl, "sendrequest", ServerMemberKind.Function, "", "Sends the request; onReceiveData follows when the answer is in."),
        M(Curl, "destroy", ServerMemberKind.Function, "", "Destroys the request: an answer still out is not applied."),
        M(Curl, "objecttype", ServerMemberKind.Function, "string", "Returns the object's type, TCURLRequest."),

        M(Sql, "affectedrows", ServerMemberKind.ReadOnlyProperty, "integer", "The number of rows the query changed."),
        M(Sql, "completed", ServerMemberKind.ReadOnlyProperty, "boolean", "Whether the query has finished (always true: the script gets the request when it has)."),
        M(Sql, "error", ServerMemberKind.ReadOnlyProperty, "string", "The database's error message, or the empty text after success."),
        M(Sql, "lastinsertid", ServerMemberKind.ReadOnlyProperty, "integer", "The row id of the last inserted row."),
        M(Sql, "rows", ServerMemberKind.ReadOnlyProperty, "array", "The rows the query returned, each by position and by column name."),

        M(Panel, "width", ServerMemberKind.ReadOnlyProperty, "integer", "The panel's width."),
        M(Panel, "height", ServerMemberKind.ReadOnlyProperty, "integer", "The panel's height."),
        M(Panel, "partx", ServerMemberKind.ReadOnlyProperty, "integer", "The panel's left edge in its buffer (0)."),
        M(Panel, "party", ServerMemberKind.ReadOnlyProperty, "integer", "The panel's top edge in its buffer (0)."),
        M(Panel, "partw", ServerMemberKind.ReadOnlyProperty, "integer", "The panel's width."),
        M(Panel, "parth", ServerMemberKind.ReadOnlyProperty, "integer", "The panel's height."),
        M(Panel, "isclear", ServerMemberKind.ReadOnlyProperty, "boolean", "Whether nothing was drawn since the panel was cleared."),
        M(Panel, "setsize", ServerMemberKind.Function, "", "Sets the panel's size (at most 2048 a side are kept); a new size starts cleared.", "width", "height"),
        M(Panel, "clearall", ServerMemberKind.Function, "", "Clears the whole panel."),
        M(Panel, "clearrectangle", ServerMemberKind.Function, "", "Clears a rectangle.", "x", "y", "width", "height"),
        M(Panel, "drawimage", ServerMemberKind.Function, "", "Draws an image at x, y.", "x", "y", "image"),
        M(Panel, "drawimagerectangle", ServerMemberKind.Function, "", "Draws a part of an image.", "x", "y", "image", "sourcex", "sourcey", "sourcewidth", "sourceheight"),
        M(Panel, "drawimagestretched", ServerMemberKind.Function, "", "Draws a part of an image stretched.", "x", "y", "width", "height", "image", "sourcex", "sourcey", "sourcewidth", "sourceheight"),
        M(Panel, "maskimage", ServerMemberKind.Function, "boolean", "Draws an image over the panel with the mask operation \"add\" or \"multiply\"; returns whether it ran.", "x", "y", "image", "mode"),
        M(Panel, "saveimage", ServerMemberKind.Function, "boolean", "Saves the panel as a PNG file (the file functions' rules); returns whether it was written.", "filename"),
        M(Panel, "saveimagetostring", ServerMemberKind.Function, "string", "Returns the panel as the bytes of a PNG file; the name gives the type (.png keeps the alpha).", "filename"),
        M(Panel, "destroy", ServerMemberKind.Function, "", "Lets go of the panel's picture."),
    ];
}

namespace RemoteControl.Scripting.Server;

// The TSocket of the game server, from ServerSocketProperties.cs of Alpaxis.Suite: the inventory the other tables come from has no
// member table for it.
public static partial class ServerCatalog
{
    private const string Socket = "TSocket";

    private static ServerMember[] SocketData() =>
    [
        M(Socket, "address", ServerMemberKind.ReadOnlyProperty, "string", "The host this socket connected to (or the address it is bound to or accepted from)."),
        M(Socket, "clients", ServerMemberKind.ReadOnlyProperty, "TSocket[]", "The clients this bound socket accepted that are still open."),
        M(Socket, "data", ServerMemberKind.Property, "string", "The received data; the script clears it when it no longer needs it."),
        M(Socket, "enablessl", ServerMemberKind.Property, "boolean", "Whether connect() uses SSL/TLS; set it before connect()."),
        M(Socket, "error", ServerMemberKind.ReadOnlyProperty, "string", "The last problem, or the empty text."),
        M(Socket, "ipaddress", ServerMemberKind.ReadOnlyProperty, "string", "The address as text."),
        M(Socket, "isconnected", ServerMemberKind.ReadOnlyProperty, "boolean", "Whether the socket is connected or bound."),
        M(Socket, "outdatalength", ServerMemberKind.ReadOnlyProperty, "integer", "How much sent data has not reached the other side yet."),
        M(Socket, "packagedelimiter", ServerMemberKind.Property, "string", "Splits the received data into packages raised as onReceiveDataPackage(package)."),
        M(Socket, "parent", ServerMemberKind.ReadOnlyProperty, "TSocket", "The bound socket that accepted this client."),
        M(Socket, "port", ServerMemberKind.ReadOnlyProperty, "integer", "The port this socket is connected to or bound."),
        M(Socket, "sslcertfile", ServerMemberKind.Property, "string", "The PEM file of the client certificate (with sslkeyfile)."),
        M(Socket, "sslcipherlist", ServerMemberKind.Property, "string", "The cipher suites to allow (IANA names separated by ':')."),
        M(Socket, "sslkeyfile", ServerMemberKind.Property, "string", "The PEM file of the client certificate's key."),
        M(Socket, "sslprotocol", ServerMemberKind.Property, "string", "The TLS protocol (TLSv1.2, TLSv1.3), normally not needed."),
        M(Socket, "sslverifycert", ServerMemberKind.Property, "string", "The certificates (PEM text) the server's certificate must chain to."),
        M(Socket, "use\u0067raalsockets", ServerMemberKind.Property, "boolean", "Not supported: bind() then fails."),
        M(Socket, "bind", ServerMemberKind.Function, "", "Binds a port, for UDP when the second argument is true; onBind or onBindFailed follows.", "port", "udp?"),
        M(Socket, "close", ServerMemberKind.Function, "", "Closes the socket (disconnects it or ends its binding)."),
        M(Socket, "connect", ServerMemberKind.Function, "", "Connects to a host and port; onConnect or onConnectFailed follows.", "host", "port"),
        M(Socket, "destroy", ServerMemberKind.Function, "", "Closes the socket without an event and forgets it."),
        M(Socket, "objecttype", ServerMemberKind.Function, "string", "Returns the object's type, TSocket."),
        M(Socket, "send", ServerMemberKind.Function, "", "Sends data to the other side of the connection.", "data"),
        M(Socket, "sendudp", ServerMemberKind.Function, "", "Sends data to an IP address and port over UDP.", "data", "ip", "port"),
    ];
}

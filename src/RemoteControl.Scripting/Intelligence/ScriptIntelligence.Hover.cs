using RemoteControl.Scripting.Semantics;
using RemoteControl.Scripting.Server;

namespace RemoteControl.Scripting.Intelligence;

// Hover by context: what the word under the pointer is, and the text that says so.
public static partial class ScriptIntelligence
{
    /// <summary>The most characters the text of a hover by context has (separators between its blocks included); a longer text is cut.</summary>
    public const int MaximumHoverLength = 4000;

    // The most characters of one block, the most names a block lists, and the most values of a variable it shows.
    private const int MaxHoverBlock = 2000;
    private const int MaxNamesListed = 20;
    private const int MaxValuesShown = 3;
    private const int MaxValueShown = 64;

    // The receiver the Gui tables give the members common to every control.
    private const string CommonGuiReceiver = "GuiControl";

    /// <summary>
    /// What the word under the pointer is, by context: a function (of the script, of a class it joins or imports, of a weapon or
    /// NPC a finder returned, a function after <c>Class::</c>, or of the API), a member of an
    /// object with its type (from the server's tables, the Gui tables or the API), a parameter, a variable with its type and
    /// values, an enum or one of its members, the constructor of a type an <c>import</c> brings (after <c>new</c>), a class named by
    /// <c>import</c>, <c>join</c>, <c>::</c> or <c>new</c> (never as missing after <c>new</c>), or a word of the
    /// language. The first block is the signature (bold); then the side, the visibility and where it comes from; then the JSDoc
    /// or the help of the member.
    /// </summary>
    /// <param name="context">The model of the script (its text is the text pointed at) and what goes with it.</param>
    /// <param name="offset">The character under the pointer, in the model's text.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>
    /// The hover, with the range of the word (for a class in <c>join("...")</c>, the name inside the quotes), at most
    /// <see cref="MaximumHoverLength"/> characters. A class that is in the class list but whose script cannot be read gives only
    /// <c>Class X exists, but its script cannot be read.</c> (<c>The script of class X cannot be read.</c> when the source cannot say
    /// that the name exists, <see cref="ClassLookup.ExistenceUnknown"/>); a class the loaded class list does not have gives only
    /// <c>No class named X.</c>. Null when this layer has no opinion: inside a comment or a string, a word it cannot resolve, an
    /// offset outside the text, no model, a text too large to analyse, or a failure; the old hover then applies.
    /// </returns>
    /// <exception cref="OperationCanceledException">The token was cancelled. Nothing else is thrown.</exception>
    public static HoverContent? Hover(IntelligenceContext context, int offset, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (context?.Model is null || EditorLimits.IsLargeContent(context.Model.Text))
            {
                return null;
            }

            return new HoverRequest(context, offset, cancellationToken).Run();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// What the word at an offset is declared as, resolved exactly as the hover resolves it (go to definition): set only for
    /// what a script that was read declares. The caller has checked the model and the size of its text.
    /// </summary>
    internal static Resolved? Declaration(IntelligenceContext context, int offset, CancellationToken cancellationToken)
    {
        var request = new HoverRequest(context, offset, cancellationToken);
        request.Run();
        return request.Found;
    }

    /// <summary>Whether an offset of a text that can be analysed is inside a comment or a string, where no definition is shown.</summary>
    internal static bool IsCommentOrString(string text, int offset) =>
        !EditorLimits.IsLargeContent(text) && LexicalAt(text, offset).Kind != LexicalKind.Code;

    private sealed class HoverRequest
    {
        private readonly IntelligenceContext _context;
        private readonly ScriptModel _model;
        private readonly string _text;
        private readonly int _offset;
        private readonly CancellationToken _cancellationToken;
        private readonly ApiDefinitionSet _api;
        private readonly IClassSource _classes;
        private ClassWalk? _walk;
        private FunctionInfo? _function;

        public HoverRequest(IntelligenceContext context, int offset, CancellationToken cancellationToken)
        {
            _context = context;
            _model = context.Model;
            _text = _model.Text;
            _offset = offset;
            _cancellationToken = cancellationToken;
            _api = context.Api ?? ApiDefinitionSet.BuiltInOnly;
            _classes = context.Classes ?? NoClassSource.Instance;
        }

        // One walk per request: each class is asked of the source once.
        private ClassWalk Walk => _walk ??= new ClassWalk(_classes, _cancellationToken);

        // Where the thing the hover describes is declared, when a text that was read declares it (go to definition).
        public Resolved? Found { get; private set; }

        public HoverContent? Run()
        {
            if (_offset < 0 || _offset >= _text.Length)
            {
                return null;
            }

            // The name of a class in an import or a join (inside the quotes of a string): the whole name is the word.
            foreach (JoinInfo join in _model.Joins)
            {
                if (join.Length > 0 && _offset >= join.Start && _offset < join.Start + join.Length)
                {
                    return Content(join.Start, join.Length, ClassBlocks(join.ClassName), null);
                }
            }

            if (!HoverInfo.WordRange(_text, _offset, out int start, out int end))
            {
                return null;
            }

            string word = _text.Substring(start, end - start);
            if (!IsPlainName(word) || LexicalAt(_text, start).Kind != LexicalKind.Code)
            {
                return null;
            }

            (List<HoverBlock>? blocks, ApiDefinition? definition) = Describe(word, start, end);
            return Content(start, end - start, blocks, definition);
        }

        /// <summary>
        /// What the word at a place calls, for the signature help: the definition the hover would show for it, and, when it is
        /// a function written in a script, the function (for its JSDoc). Both are null when the word is not a function that
        /// can be named.
        /// </summary>
        public (ApiDefinition? Definition, FunctionInfo? Function) Callee(string word, int start, int end)
        {
            _function = null;
            ApiDefinition? definition = Describe(word, start, end).Definition;
            return (definition, definition is null ? null : _function);
        }

        private static HoverContent? Content(int start, int length, List<HoverBlock>? blocks, ApiDefinition? definition) =>
            blocks is { Count: > 0 } ? new HoverContent(start, length, Bounded(blocks), definition) : null;

        private (List<HoverBlock>? Blocks, ApiDefinition? Definition) Describe(string word, int start, int end)
        {
            // The name where a function is declared shows that function.
            foreach (FunctionInfo function in _model.Functions)
            {
                if (function.NameStart == start)
                {
                    return FunctionBlocks(function, "In this script", Resolved.InScript(function));
                }
            }

            if (start > 0 && _text[start - 1] == '.')
            {
                return Member(start - 1, word);
            }

            if (start > 1 && _text[start - 1] == ':' && _text[start - 2] == ':')
            {
                return StaticFunction(start - 1, word);
            }

            if (end + 1 < _text.Length && _text[end] == ':' && _text[end + 1] == ':')
            {
                return (ClassBlocks(word), null);
            }

            if (AfterKeyword(_text, start, "new"))
            {
                return Constructor(word);
            }

            return General(word, start);
        }

        // A word after a dot: a member of the object before it.
        private (List<HoverBlock>?, ApiDefinition?) Member(int dot, string word)
        {
            Receiver? receiver = ReceiverResolver.Resolve(_context, dot);
            _cancellationToken.ThrowIfCancellationRequested();
            ScriptSide side = _model.SideAt(dot);
            if (receiver is null || receiver.Kind == ReceiverKind.None)
            {
                if (receiver is { Scope.Length: > 0 })
                {
                    return (Variable(receiver.Scope, word, dot), null);
                }

                // A name the resolver does not know may be an enum.
                string before = WordBefore(_text, dot, out bool afterDot);
                if (before.Length > 0 && !afterDot && FindEnum(before, dot) is { } enumeration
                    && FindEnumMember(enumeration, word) is { } member)
                {
                    Found = _model.Enums.Any(own => ReferenceEquals(own, enumeration)) ? Resolved.Enum(enumeration, member) : null;
                    return (EnumMemberBlocks(member, enumeration), null);
                }

                return (null, null);
            }

            if (receiver.Kind is ReceiverKind.Gui or ReceiverKind.GuiProfile or ReceiverKind.Joined or ReceiverKind.Class && receiver.TypeName.Length > 0
                && FindApiMember(receiver.TypeName, word, side) is { } documented)
            {
                return ApiHover(documented);
            }

            foreach (ServerMember member in ReceiverResolver.ServerMembers(receiver, side))
            {
                if (member.Name.Equals(word, StringComparison.OrdinalIgnoreCase))
                {
                    return ServerMemberHover(member, OwnerOf(receiver, member), side);
                }
            }

            if (receiver.Scope.Length > 0 && Variable(receiver.Scope, word, dot) is { } variable)
            {
                return (variable, null);
            }

            switch (receiver.Kind)
            {
                case ReceiverKind.This:
                    return ScriptFunction(word, side) ?? Walked(ScriptRoots(_model, receiver), side, word);
                case ReceiverKind.Joined:
                    return Walked(receiver.JoinedClasses.Select(name => (name, true)), side, word);
                case ReceiverKind.Class when receiver.Name.Length > 0:
                    return Walked([(receiver.Name, false)], side, word);
                case ReceiverKind.Npc or ReceiverKind.Weapon when receiver.Name.Length > 0:
                    return ScriptOfFinder(receiver, side, word);
                default:
                    return (null, null);
            }
        }

        // A word after "Class::": a public function of the class, with what it imports.
        private (List<HoverBlock>?, ApiDefinition?) StaticFunction(int colon, string word)
        {
            Receiver? receiver = ReceiverResolver.Resolve(_context, colon);
            _cancellationToken.ThrowIfCancellationRequested();
            return receiver is { Kind: ReceiverKind.ClassStatic, Name.Length: > 0 }
                ? Walked([(receiver.Name, false)], _model.SideAt(colon), word)
                : (null, null);
        }

        // A word after "new". The server looks the type up among the types the script's imports bring first: "new Type(" of an
        // imported class joins a new object to the class and calls the class's public function of the type's name, its
        // constructor. Any other "new" makes an object of a type of the server, a profile or a global template, never an object of
        // a class: a type of the API, the Gui tables or the server's tables, else what the class list knows of a class of that
        // name, but never that such a class is missing.
        private (List<HoverBlock>?, ApiDefinition?) Constructor(string word)
        {
            if (_model.FindImportedType(word) is { } imported)
            {
                return ImportedConstructor(imported, word);
            }

            if (_api.Find(word) is { } definition && definition.Type.Equals("class", StringComparison.OrdinalIgnoreCase))
            {
                return ApiHover(definition);
            }

            if (GuiCatalog.IsControlType(word) || word.Equals("GuiControlProfile", StringComparison.OrdinalIgnoreCase))
            {
                return ([new HoverBlock(word, true), new HoverBlock("Gui class · Client side", false)], null);
            }

            if (ServerCatalog.Receivers.Contains(word, StringComparer.OrdinalIgnoreCase))
            {
                return ([new HoverBlock(word, true), new HoverBlock("Object type of the server", false)], null);
            }

            return (ClassBlocks(word, claimMissing: false), null);
        }

        // The constructor of a type an import brings: the public function of the type's name in the imported class (or in what it
        // imports and joins), read from its text. Nothing is said while the class list is not loaded, or when the function was not
        // found (the class cannot be read, is loading, or has no such public function).
        private (List<HoverBlock>?, ApiDefinition?) ImportedConstructor(ImportedType imported, string word)
        {
            if (FindConstructor(Walk, _classes, imported, word, _model.SideAt(_offset)) is not { } found)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                return (null, null);
            }

            return FunctionBlocks(found.Function, ConstructorOrigin(imported, found), Resolved.InScriptOf(DefinitionKind.Class, found.ClassName, found.Function));
        }

        // Any other word: what the script has at the place, the object "this" is there, its classes, the API, the language.
        private (List<HoverBlock>?, ApiDefinition?) General(string word, int start)
        {
            ScriptSide side = _model.SideAt(start);

            // A constant comes first: the server puts its value wherever its name is written, a parameter's name included.
            if (_model.FindConstant(word, start) is { } constant)
            {
                Found = Resolved.OfConstant(constant);
                return (ConstantBlocks(constant), null);
            }

            if (_model.FunctionAt(start) is { } function
                && function.Parameters.FirstOrDefault(parameter => parameter.Equals(word, StringComparison.OrdinalIgnoreCase)) is { } parameter)
            {
                return (ParameterBlocks(parameter, function, start), null);
            }

            if (ScriptFunction(word, side) is { } own)
            {
                return own;
            }

            List<EnumInfo> enums = OnSide(_model.Enums, side);
            if (EnumHover(enums, word, "In this script") is { } scriptEnum)
            {
                Found = MatchEnum(enums, word) is { } match ? Resolved.Enum(match.Enum, match.Member) : null;
                return (scriptEnum, null);
            }

            Receiver? self = ReceiverResolver.ThisAt(_context, start);
            _cancellationToken.ThrowIfCancellationRequested();
            if (self is { Kind: not (ReceiverKind.This or ReceiverKind.None) })
            {
                if (self.Kind is ReceiverKind.Gui or ReceiverKind.GuiProfile or ReceiverKind.Joined && self.TypeName.Length > 0
                    && FindApiMember(self.TypeName, word, side) is { } documented)
                {
                    return ApiHover(documented);
                }

                foreach (ServerMember member in ReceiverResolver.ServerMembers(self, side))
                {
                    if (member.Name.Equals(word, StringComparison.OrdinalIgnoreCase))
                    {
                        return ServerMemberHover(member, OwnerOf(self, member), side);
                    }
                }
            }

            List<(string Name, bool Joined)> roots = ScriptRoots(_model, self);
            if (Walked(roots, side, word) is { Item1: not null } walked)
            {
                return walked;
            }

            if (EnumHover(OnSide(Walk.Enums(roots.Select(root => root.Name).Where(IsAskableClass).ToList()), side), word, "From a class the script joins or imports") is { } classEnum)
            {
                return (classEnum, null);
            }

            if (_api.Find(word) is { } definition && !definition.Name.Contains('.', StringComparison.Ordinal) && IsAvailable(definition, side))
            {
                return ApiHover(definition);
            }

            if (side == ScriptSide.Server)
            {
                foreach (ServerMember global in ServerCatalog.Globals)
                {
                    if (global.Name.Equals(word, StringComparison.OrdinalIgnoreCase))
                    {
                        return ServerMemberHover(global, string.Empty, side);
                    }
                }
            }

            foreach (string keyword in Keywords)
            {
                if (keyword.Equals(word, StringComparison.OrdinalIgnoreCase))
                {
                    string info = ScriptModel.IsVariableScope(keyword) ? "Scope of variables" : "Word of the language";
                    return ([new HoverBlock(keyword, true), new HoverBlock(info, false)], null);
                }
            }

            return (null, null);
        }

        // A function of a script written as blocks; the function is kept for the signature help, where it is declared for go to
        // definition.
        private (List<HoverBlock>, ApiDefinition) FunctionBlocks(FunctionInfo function, string? origin, Resolved found)
        {
            _function = function;
            Found = found;
            return FunctionHover(function, origin);
        }

        private (List<HoverBlock>?, ApiDefinition?)? ScriptFunction(string word, ScriptSide side)
        {
            foreach (FunctionInfo function in _model.Functions)
            {
                if (function.Side == side && function.Name.Equals(word, StringComparison.OrdinalIgnoreCase))
                {
                    return FunctionBlocks(function, "In this script", Resolved.InScript(function));
                }
            }

            return null;
        }

        // The first function of a name that the classes bring; nothing is said when none is found (a class may be unreadable).
        private (List<HoverBlock>?, ApiDefinition?) Walked(IEnumerable<(string Name, bool Joined)> roots, ScriptSide side, string word)
        {
            // A name that is not safe is never asked for: it is left out of the roots.
            WalkedFunction? found = Walk.Find(roots.Where(root => IsAskableClass(root.Name)).ToList(), side, word);
            _cancellationToken.ThrowIfCancellationRequested();
            return found is null ? (null, null) : FunctionBlocks(found.Function, "From class " + found.ClassName, Resolved.InScriptOf(DefinitionKind.Class, found.ClassName, found.Function));
        }

        // A public function of the script of the weapon or NPC a finder returned, when that script can be read.
        private (List<HoverBlock>?, ApiDefinition?) ScriptOfFinder(Receiver receiver, ScriptSide side, string word)
        {
            bool npc = receiver.Kind == ReceiverKind.Npc;

            // findweapon and findnpc exist on the server only: a client side script cannot call what the script of a weapon or an NPC
            // declares, so nothing of it is shown there.
            if (side != ScriptSide.Server || !ClassNames.IsSafeScriptName(receiver.Name))
            {
                return (null, null);
            }

            ClassLookup lookup = npc ? _classes.FindNpc(receiver.Name) : _classes.FindWeapon(receiver.Name);
            _cancellationToken.ThrowIfCancellationRequested();
            if (lookup.State != ClassState.Readable || lookup.Summary is not { } summary)
            {
                return (null, null);
            }

            string exact = ClassNames.IsSafeScriptName(lookup.ExactName) ? lookup.ExactName : receiver.Name;
            string origin = (npc ? "From NPC " : "From weapon ") + (string.IsNullOrEmpty(lookup.ExactName) ? receiver.Name : lookup.ExactName);
            foreach (FunctionInfo function in summary.Functions)
            {
                if (function.Side == side && function.Visibility == FunctionVisibility.Public
                    && function.Name.Equals(word, StringComparison.OrdinalIgnoreCase))
                {
                    return FunctionBlocks(function, origin, Resolved.InScriptOf(npc ? DefinitionKind.Npc : DefinitionKind.Weapon, exact, function));
                }
            }

            return (null, null);
        }

        // What is known of a class by its name. Only the class list says that a class exists or not; only a script that was read
        // says what is inside. Nothing is claimed while the list is not loaded or the script is still being read. Without
        // "claimMissing" a name the list lacks gives nothing (a name after "new" that is no class is not a missing class).
        private List<HoverBlock>? ClassBlocks(string written, bool claimMissing = true)
        {
            string name = written ?? string.Empty;
            if (!IsAskableClass(name) || !_classes.IsListLoaded)
            {
                return null;
            }

            ClassLookup lookup = _classes.FindClass(name);
            _cancellationToken.ThrowIfCancellationRequested();
            if (!lookup.IsAnswer)
            {
                // A defaulted lookup (no name) is no answer: it proves neither that the class exists nor that it does not.
                return null;
            }

            string exact = IsAskableClass(lookup.ExactName) ? lookup.ExactName : name;
            switch (lookup.State)
            {
                case ClassState.Missing:
                    return claimMissing ? [new HoverBlock("No class named " + name + ".", false)] : null;
                case ClassState.Unreadable when lookup.ExistenceUnknown:
                    // The list does not hold the name (or the source cannot tell): nothing is claimed, not even that it exists.
                    return [new HoverBlock("The script of class " + exact + " cannot be read.", false)];
                case ClassState.Unreadable:
                    return [new HoverBlock("Class " + exact + " exists, but its script cannot be read.", false)];
                case ClassState.Readable when lookup.Summary is { } summary:
                    Found = Resolved.OfClass(exact);
                    var blocks = new List<HoverBlock> { new("class " + exact, true) };
                    ScriptSide side = _model.SideAt(_offset);
                    List<string> names = summary.Functions
                        .Where(function => function.Side == side && function.Visibility == FunctionVisibility.Public)
                        .Select(function => function.Name)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(MaxNamesListed + 1)
                        .ToList();
                    blocks.Add(new HoverBlock(names.Count == 0
                        ? "Class of the server"
                        : "Public functions (" + SideText(side).ToLowerInvariant() + "): " + Listed(names), false));
                    return blocks;
                default:
                    return null;
            }
        }

        private List<HoverBlock>? Variable(string scope, string word, int offset)
        {
            if (_model.FindMember(scope, word, offset) is not { } member)
            {
                return null;
            }

            Found = Resolved.Variable(member);

            var lines = new List<string> { (member.Dynamic ? "Dynamic variable of " : "Variable of ") + member.Scope };
            if (member.Type.Length > 0)
            {
                lines.Add("Type: " + member.Type + (member.TypeArgument.Length > 0 ? " \"" + Clip(member.TypeArgument, MaxValueShown) + "\"" : string.Empty));
            }

            if (member.Values.Count > 0)
            {
                string values = string.Join(", ", member.Values.Take(MaxValuesShown).Select(value => "\"" + Clip(value, MaxValueShown) + "\""));
                lines.Add((member.Values.Count == 1 ? "Value: " : "Values: ") + values + (member.Values.Count > MaxValuesShown ? ", ..." : string.Empty));
            }

            return [new HoverBlock(member.Scope + "." + member.Name, true), new HoverBlock(string.Join('\n', lines), false)];
        }

        private List<HoverBlock> ParameterBlocks(string parameter, FunctionInfo function, int offset)
        {
            JsDocParam? documented = function.Doc?.Params.FirstOrDefault(item => item.Name.Equals(parameter, StringComparison.OrdinalIgnoreCase));
            string type = documented is { Type.Length: > 0 } ? documented.Type : _model.TypeOfParameter(parameter, offset);
            Found = Resolved.OfParameter(function, parameter);
            var lines = new List<string> { "Parameter of " + function.Name };
            if (type.Length > 0)
            {
                lines.Add("Type: " + type);
            }

            var blocks = new List<HoverBlock> { new(parameter, true), new(string.Join('\n', lines), false) };
            if (documented is { Text.Length: > 0 })
            {
                blocks.Add(new HoverBlock(documented.Text, false));
            }

            return blocks;
        }

        // The enum of a name on the side of the offset, for a word after "Name.": the script's, else one of the classes it joins or imports.
        private EnumInfo? FindEnum(string name, int offset)
        {
            ScriptSide side = _model.SideAt(offset);
            foreach (EnumInfo enumeration in OnSide(_model.Enums, side))
            {
                if (enumeration.Members.Count > 0 && enumeration.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return enumeration;
                }
            }

            foreach (EnumInfo enumeration in OnSide(Walk.Enums(ScriptRoots(_model, ReceiverResolver.ThisAt(_context, offset)).Select(root => root.Name).Where(IsAskableClass).ToList()), side))
            {
                if (enumeration.Members.Count > 0 && enumeration.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return enumeration;
                }
            }

            return null;
        }

        // A member of an API type (GuiWindowCtrl.canClose) that exists on the side.
        private ApiDefinition? FindApiMember(string typeName, string word, ScriptSide side) =>
            _api.MembersOf(typeName).FirstOrDefault(definition => definition.Name.Equals(word, StringComparison.OrdinalIgnoreCase) && IsAvailable(definition, side));
    }
}

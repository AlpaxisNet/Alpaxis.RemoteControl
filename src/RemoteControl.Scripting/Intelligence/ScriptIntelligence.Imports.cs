using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Intelligence;

// The constructors that imports bring: "import a.class_b;" lets the script write "new b(...)", which the server turns into a new
// object joined to the class and a call of the class's public function "b" on it. The hover, the go to definition, the signature
// help, the parameter names and the completion after "new" share what is here.
public static partial class ScriptIntelligence
{
    // The most imported types offered after "new".
    private const int MaxImportedConstructors = 64;

    // The constructor of an imported type: the public function of the type's name that the imported class brings (with what it
    // imports and joins), as the server calls it on an object of its own. Null while the class list is not loaded, for a class
    // name that is never asked, and when the walk did not find it (the class cannot be read, is loading, or has no such function).
    private static WalkedFunction? FindConstructor(ClassWalk walk, IClassSource classes, ImportedType imported, string typeName, ScriptSide side)
    {
        if (!IsAskableClass(imported.ClassName) || string.IsNullOrEmpty(typeName) || !IsListLoaded(classes))
        {
            return null;
        }

        return walk.Find([(imported.ClassName, false)], side, typeName);
    }

    // Where a constructor comes from, for the hover: the import, and the class that declares it when that is another one.
    private static string ConstructorOrigin(ImportedType imported, WalkedFunction found) =>
        "Constructor from import " + Clip(imported.ClassName, MaxName)
        + (found.ClassName.Equals(imported.ClassName, StringComparison.OrdinalIgnoreCase) ? string.Empty : " (class " + Clip(found.ClassName, MaxName) + ")");

    // Whether the source says that the class list is loaded; a source that fails says nothing.
    private static bool IsListLoaded(IClassSource classes)
    {
        try
        {
            return classes.IsListLoaded;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

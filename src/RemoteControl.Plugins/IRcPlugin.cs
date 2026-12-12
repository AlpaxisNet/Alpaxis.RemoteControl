using Avalonia.Controls;

namespace RemoteControl.Plugins;

/// <summary>A plugin: a class with a public parameterless constructor in the DLL named by <c>plugin.json</c>. It is created once, when the program starts.</summary>
public interface IRcPlugin
{
    /// <summary>The name shown in the log.</summary>
    string Name { get; }

    /// <summary>Called once, on the UI thread, when the plugin is loaded.</summary>
    /// <param name="host">What the plugin can add to the program.</param>
    void Load(IRcPluginHost host);
}

/// <summary>What a plugin can add to the program.</summary>
public interface IRcPluginHost
{
    /// <summary>The folder the plugin was loaded from.</summary>
    string Folder { get; }

    /// <summary>The folder the program keeps its settings in.</summary>
    string UserDirectory { get; }

    /// <summary>Adds an item to a menu of every session's main window; the menu is created when it is not there.</summary>
    /// <param name="menu">The title of the top menu (for example "Misc" or "Scripts").</param>
    /// <param name="header">The text of the item.</param>
    /// <param name="open">Called on the UI thread when the item is chosen; it shows a window and returns it, or returns null.</param>
    void AddMenuItem(string menu, string header, Func<IRcPluginContext, Window?> open);

    /// <summary>Adds a button to the graphical header of every session's main window, next to the program's own buttons.</summary>
    /// <param name="toolTip">The tool tip.</param>
    /// <param name="icon">A PNG picture of about 32 by 32 pixels, or null for a plain button.</param>
    /// <param name="open">Called on the UI thread when the button is clicked; it shows a window and returns it, or returns null.</param>
    void AddHeaderButton(string toolTip, byte[]? icon, Func<IRcPluginContext, Window?> open);

    /// <summary>Writes a line to the program's log.</summary>
    /// <param name="line">The text.</param>
    void Log(string line);
}

/// <summary>The session a plugin was asked to act for.</summary>
public interface IRcPluginContext
{
    /// <summary>The name of the server the session is connected to.</summary>
    string ServerName { get; }

    /// <summary>The main window of the session, for dialogs to be owned by.</summary>
    Window? Owner { get; }

    /// <summary>Opens a window of the program by its tool name (for example "classes" or "files").</summary>
    /// <param name="toolId">The name.</param>
    /// <param name="argument">What the tool needs, or null.</param>
    /// <returns>The window that was shown, or null.</returns>
    Window? OpenTool(string toolId, object? argument = null);
}

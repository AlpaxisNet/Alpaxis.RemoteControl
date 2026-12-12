using Avalonia.Controls;

namespace RemoteControl.Plugins;

/// <summary>One menu item a plugin added.</summary>
/// <param name="Menu">The top menu it belongs under.</param>
/// <param name="Header">The text.</param>
/// <param name="Open">What choosing it does.</param>
public sealed record RcPluginMenuItem(string Menu, string Header, Func<IRcPluginContext, Window?> Open);

/// <summary>One button a plugin added to the graphical header.</summary>
/// <param name="ToolTip">The tool tip.</param>
/// <param name="Icon">A PNG picture, or null.</param>
/// <param name="Open">What clicking it does.</param>
public sealed record RcPluginHeaderButton(string ToolTip, byte[]? Icon, Func<IRcPluginContext, Window?> Open);

/// <summary>What the loaded plugins added; the main window reads it when it is built. Used on the UI thread only.</summary>
public sealed class RcPluginRegistry
{
    private readonly List<RcPluginMenuItem> _items = [];

    /// <summary>The menu items, in the order they were added.</summary>
    public IReadOnlyList<RcPluginMenuItem> MenuItems => _items;

    /// <summary>The header buttons, in the order they were added.</summary>
    public List<RcPluginHeaderButton> HeaderButtons { get; } = [];

    /// <summary>The names of the plugins that were loaded.</summary>
    public List<string> Loaded { get; } = [];

    /// <summary>Adds a menu item.</summary>
    /// <param name="item">The item.</param>
    public void Add(RcPluginMenuItem item) => _items.Add(item);
}

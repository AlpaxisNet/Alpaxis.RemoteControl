using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using RemoteControl.Protocol.Session;
using RemoteControl.Ui.Common;
using RemoteControl.Ui.TestKit;

namespace RemoteControl.Ui.Files.Tests;

public sealed class FileBrowserSortScrollTests
{
    /// <summary>Turning the direction of a sort leaves the list where the user scrolled it, whatever is selected.</summary>
    [AvaloniaTheory]
    [InlineData(300, -1, 0)]
    [InlineData(300, -1, 1000)]
    [InlineData(300, 2, 0)]
    [InlineData(300, 2, 1000)]
    [InlineData(300, 150, 1000)]
    [InlineData(19, -1, 18)]
    [InlineData(19, 2, 18)]
    public void Sorting_keeps_the_scroll_position(int count, int selected, double offset)
    {
        using var f = new Fixture();
        FileBrowserEntry[] files = Enumerable.Range(0, count).Select(i => Fixture.File($"f{i:000}.nw", modified: 1_700_000_000 + (i * 7919 % count) * 60)).ToArray();
        FileBrowserWindow window = f.OpenWithListing("levels/", files);
        var list = TestUi.Find<ListBox>(window, "FileList");
        window.SortBy(3);
        TestUi.Settle();
        FileRow? row = selected < 0 ? null : window.Rows[selected];
        if (row is not null) list.SelectedItem = row;
        TestUi.Settle();
        var scroll = (ScrollViewer)list.Scroll!;
        scroll.Offset = new Vector(0, offset);
        TestUi.Settle();
        Assert.Equal(offset, scroll.Offset.Y);

        for (int click = 0; click < 3; click++)
        {
            window.SortBy(3);
            TestUi.Settle();
            Assert.Equal(offset, scroll.Offset.Y);
            Assert.Equal(row is null ? [] : new[] { row }, list.SelectedItems!.OfType<FileRow>());
        }
    }

    /// <summary>The list does not follow the selection by itself, but the keyboard still brings the row it moves to into view.</summary>
    [AvaloniaFact]
    public void The_keyboard_still_scrolls_to_the_row_it_selects()
    {
        using var f = new Fixture();
        FileBrowserWindow window = f.OpenWithListing("levels/", Enumerable.Range(0, 300).Select(i => Fixture.File($"f{i:000}.nw")).ToArray());
        var list = TestUi.Find<ListBox>(window, "FileList");
        list.SelectedIndex = 0;
        TestUi.Settle();
        list.ContainerFromIndex(0)!.Focus();
        for (int press = 0; press < 60; press++)
        {
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            TestUi.Settle();
        }

        Assert.Equal(60, list.SelectedIndex);
        Assert.True(((ScrollViewer)list.Scroll!).Offset.Y > 0);
    }
}

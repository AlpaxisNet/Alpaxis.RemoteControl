using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

public sealed class ClassNamesTests
{
    [Theory]
    [InlineData("Utils")]
    [InlineData("my_class$2")]
    [InlineData("My Secret")]
    [InlineData("naïve𝒜")]
    [InlineData("a.b")]
    [InlineData("x")]
    public void Plain_names_are_safe(string name) => Assert.True(ClassNames.IsSafe(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../secret")]
    [InlineData("a..b")]
    [InlineData("..")]
    [InlineData("C:x")]
    [InlineData("C:/x")]
    [InlineData("a:b")]
    [InlineData("a/b")]
    [InlineData("/a")]
    [InlineData("a\\b")]
    [InlineData("\\a")]
    [InlineData("a\nb")]
    [InlineData("a\0")]
    [InlineData("tab\tname")]
    public void Unsafe_names_are_refused(string? name) => Assert.False(ClassNames.IsSafe(name));

    [Fact]
    public void Length_is_capped()
    {
        Assert.True(ClassNames.IsSafe(new string('a', ClassNames.MaxLength)));
        Assert.False(ClassNames.IsSafe(new string('a', ClassNames.MaxLength + 1)));
    }

    [Theory]
    [InlineData("Bow", true)]
    [InlineData("Tools/Bow", true)]
    [InlineData("-System/Admin Tools", true)]
    [InlineData("/Bow", false)]
    [InlineData("Bow/", false)]
    [InlineData("a//b", false)]
    [InlineData("../Bow", false)]
    [InlineData("Tools/../Bow", false)]
    [InlineData("C:Bow", false)]
    [InlineData("a\\b", false)]
    [InlineData("a\nb", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Weapon_and_npc_names_may_have_folders(string? name, bool safe) => Assert.Equal(safe, ClassNames.IsSafeScriptName(name));
}

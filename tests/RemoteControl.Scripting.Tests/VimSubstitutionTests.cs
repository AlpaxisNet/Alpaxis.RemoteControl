using System.Text.RegularExpressions;

namespace RemoteControl.Scripting.Tests;

public sealed class VimSubstitutionTests
{
    private static string Run(string text, string arguments, string? last = null)
    {
        VimSubstitution? substitution = VimSubstitution.Parse(arguments, last, out string problem);
        Assert.True(substitution is not null, problem);
        return LineEditing.Apply(text, substitution.Find(text, 0, text.Length).Edits);
    }

    [Theory]
    [InlineData("a a\na a", "/a/b/", "b a\nb a")]
    [InlineData("a a\na a", "/a/b/g", "b b\nb b")]
    [InlineData("a a", "/a/b", "b a")]
    [InlineData("a a", "/a", " a")]
    [InlineData("a/b", "#a/b#c#", "c")]
    [InlineData("a/b", "/a\\/b/c\\/d/", "c/d")]
    [InlineData("A a", "/a/b/", "A b")]
    [InlineData("A a", "/a/b/gi", "b b")]
    [InlineData("A a", "/\\ca/b/g", "b b")]
    [InlineData("A a", "/\\ca/b/gI", "A b")]
    // What is no pattern in Vim is a plain character: GS2 is full of ( ) { } $ + ?
    [InlineData("f(a) + b", "/f(a) +/g(a) -/", "g(a) - b")]
    [InlineData("$pref::x = {1}", "/$pref::x = {1}/y/", "y")]
    [InlineData("a|b a?", "/a|b a?/x/", "x")]
    [InlineData("*a", "/*a/b/", "b")]
    [InlineData("a^b$c", "/a^b$c/x/", "x")]
    // Patterns.
    [InlineData("aab ab", "/a\\+b/x/g", "x x")]
    [InlineData("aab ab b", "/a*b/x/g", "x x x")]
    [InlineData("color colour", "/colou\\=r/c/g", "c c")]
    [InlineData("foo bar", "/\\(foo\\) \\(bar\\)/\\2 \\1/", "bar foo")]
    [InlineData("foo bar baz", "/foo\\|baz/x/g", "x bar x")]
    [InlineData("i in i2 i", "/\\<i\\>/j/g", "j in i2 j")]
    [InlineData("a1b22", "/\\d\\+/<&>/g", "a<1>b<22>")]
    [InlineData("aaaa", "/a\\{2}/b/", "baa")]
    [InlineData("aaaa", "/a\\{-1,3}/b/", "baaa")]
    [InlineData("<a><b>", "/<.\\{-}>/x/", "x<b>")]
    [InlineData("foo bar", "/\\v(foo) (bar)/\\2 \\1/", "bar foo")]
    [InlineData("aab", "/\\va+b/x/", "x")]
    [InlineData("a.b axb", "/\\Va.b/x/g", "x axb")]
    [InlineData("foobar", "/foo\\zsbar/x/", "foox")]
    [InlineData("foobar", "/foo\\zebar/x/", "xbar")]
    [InlineData("a-b_c]", "/[-_\\]]/x/g", "axbxcx")]
    [InlineData("a[0]", "/\\[0\\]/.x/", "a.x")]
    [InlineData("a[b", "/a[b/x/", "x")]
    [InlineData("ab12", "/[[:alpha:]]\\+/x/", "x12")]
    [InlineData("abc\ndef", "/[^b]/x/g", "xbx\nxxx")]
    [InlineData("aa bb", "/\\(.\\)\\1/x/g", "x x")]
    // Lines.
    [InlineData("a\nb\n", "/^/> /", "> a\n> b\n> ")]
    [InlineData("a\r\nb", "/$/;/", "a;\r\nb;")]
    [InlineData("a;\nb", "/;*$/;/g", "a;\nb;")]
    [InlineData("a  \r\nb\t", "/\\s\\+$//", "a\r\nb")]
    [InlineData("abc", "/x*/-/g", "-a-b-c")]
    [InlineData("a\nb\nc", "/\\n/, /", "a, b, c")]
    [InlineData("a\r\nb", "/a\\nb/x/", "x")]
    [InlineData("a, b", "/, /,\\r/", "a,\nb")]
    [InlineData("a, b\r\n", "/, /,\\r/", "a,\r\nb\r\n")]
    // Replacements.
    [InlineData("foo", "/foo/a\\&b\\\\c\\td/", "a&b\\c\td")]
    [InlineData("foo bar", "/\\w\\+/\\u&/g", "Foo Bar")]
    [InlineData("foo bar", "/\\(foo\\) \\(bar\\)/\\U\\1\\E \\2/", "FOO bar")]
    [InlineData("$1", "/$1/$2${x}/", "$2${x}")]
    public void It_changes_what_vim_changes(string text, string arguments, string expected) => Assert.Equal(expected, Run(text, arguments));

    [Fact]
    public void An_empty_pattern_is_the_last_one()
    {
        Assert.Equal("x b", Run("a b", "//x/", "a"));
        Assert.Null(VimSubstitution.Parse("//x/", null, out string problem));
        Assert.NotEmpty(problem);
    }

    [Theory]
    [InlineData("")]
    [InlineData("et")]
    [InlineData("/a/b/x")]
    [InlineData("/a/b/g 3")]
    [InlineData("/\\(a/b/")]
    [InlineData("/a\\)/b/")]
    [InlineData("/a\\@=b/x/")]
    [InlineData("/a\\{x}/b/")]
    [InlineData("/a\\{99999}/b/")]
    [InlineData("/a\\{/b/")]
    [InlineData("/\\q/b/")]
    [InlineData("/a/\\=1+1/")]
    public void What_cannot_be_read_says_why(string arguments)
    {
        Assert.Null(VimSubstitution.Parse(arguments, null, out string problem));
        Assert.NotEmpty(problem);
    }

    [Fact]
    public void Only_the_lines_asked_for_are_changed_and_counted()
    {
        const string text = "a a\na a\nb\na";
        VimSubstitution all = VimSubstitution.Parse("/a/x/g", null, out _)!;
        VimSubstitutionResult result = all.Find(text, 4, 8);
        Assert.Equal("a a\nx x\nb\na", LineEditing.Apply(text, result.Edits));
        Assert.Equal((2, 1), (result.Edits.Count, result.Lines));
        // The line end of the last line is part of it, and nothing of the next one.
        VimSubstitution join = VimSubstitution.Parse("/\\n/-/", null, out _)!;
        Assert.Equal("a a-a a\nb\na", LineEditing.Apply(text, join.Find(text, 0, 0).Edits));
        Assert.Equal((4, 2), (all.Find(text, 0, 4).Edits.Count, all.Find(text, 0, 4).Lines));
    }

    [Fact]
    public void A_pattern_that_never_ends_is_stopped()
    {
        VimSubstitution slow = VimSubstitution.Parse("/\\(a*\\)*b/x/", null, out _)!;
        string text = new string('a', 60);
        Assert.Throws<RegexMatchTimeoutException>(() => slow.Find(text, 0, text.Length));
    }
}

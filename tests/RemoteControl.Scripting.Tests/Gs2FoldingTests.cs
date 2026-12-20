using System.Diagnostics;

namespace RemoteControl.Scripting.Tests;

public sealed class Gs2FoldingTests
{
    // The region from the nth "{" (or the given marker) to just after the matching "}" found by the test itself.
    private static FoldRegion Between(string text, string open, string close, int from = 0)
    {
        int start = text.IndexOf(open, from, StringComparison.Ordinal);
        int end = text.IndexOf(close, start + open.Length, StringComparison.Ordinal) + close.Length;
        return new FoldRegion(start, end);
    }

    [Fact]
    public void A_function_body_over_three_lines_is_one_region()
    {
        const string text = "function onCreated()\n{\n  this.x = 1;\n}\n";
        IReadOnlyList<FoldRegion> regions = Gs2Folding.Regions(text);
        Assert.Equal([new FoldRegion(text.IndexOf('{'), text.IndexOf('}') + 1)], regions);
    }

    [Fact]
    public void Nested_blocks_come_outer_first()
    {
        const string text = "function f() {\n  if (a) {\n    b();\n  }\n}\n";
        IReadOnlyList<FoldRegion> regions = Gs2Folding.Regions(text);
        Assert.Equal(2, regions.Count);
        Assert.Equal(new FoldRegion(text.IndexOf('{'), text.LastIndexOf('}') + 1), regions[0]);
        Assert.Equal(new FoldRegion(text.IndexOf('{', 15), text.IndexOf('}') + 1), regions[1]);
    }

    [Fact]
    public void A_block_on_one_line_is_not_a_region() => Assert.Empty(Gs2Folding.Regions("function f() { return 1; }\nif (a) { b(); }\n"));

    [Fact]
    public void Braces_in_strings_and_comments_are_ignored()
    {
        const string text = "function f() {\n  s = \"{\";\n  t = '}';\n  // }\n  /* } */\n  u = \"a\\\"}\";\n}\n";
        IReadOnlyList<FoldRegion> regions = Gs2Folding.Regions(text);
        Assert.Equal([new FoldRegion(text.IndexOf('{'), text.LastIndexOf('}') + 1)], regions);
    }

    [Fact]
    public void A_multi_line_block_comment_is_a_region()
    {
        const string text = "x = 1;\n/*\n a\n b\n*/\ny = 2;\n";
        Assert.Equal([Between(text, "/*", "*/")], Gs2Folding.Regions(text));
    }

    [Fact]
    public void A_documentation_comment_is_a_region()
    {
        const string text = "/**\n * Does it.\n * @param a x\n */\nfunction f(a) {\n  return a;\n}\n";
        IReadOnlyList<FoldRegion> regions = Gs2Folding.Regions(text);
        Assert.Equal(2, regions.Count);
        Assert.Equal(Between(text, "/**", "*/"), regions[0]);
        Assert.Equal(new FoldRegion(text.IndexOf('{'), text.LastIndexOf('}') + 1), regions[1]);
    }

    [Fact]
    public void A_block_comment_on_one_line_and_an_unclosed_one_are_not_regions()
    {
        Assert.Empty(Gs2Folding.Regions("/* one line */\nx = 1;\n"));
        Assert.Empty(Gs2Folding.Regions("x = 1;\n/* never\n closed\n"));
    }

    [Fact]
    public void An_unclosed_brace_makes_no_region_but_balanced_ones_before_it_stay()
    {
        const string text = "function a() {\n  x();\n}\nfunction b() {\n  if (q) {\n    y();\n  }\n";
        IReadOnlyList<FoldRegion> regions = Gs2Folding.Regions(text);
        Assert.Equal(2, regions.Count);
        Assert.Equal(new FoldRegion(text.IndexOf('{'), text.IndexOf('}') + 1), regions[0]);
        Assert.Equal(new FoldRegion(text.LastIndexOf("{\n    y", StringComparison.Ordinal), text.LastIndexOf('}') + 1), regions[1]);
    }

    [Fact]
    public void A_stray_closing_brace_is_ignored()
    {
        const string text = "}\nfunction a() {\n  x();\n}\n}\n";
        Assert.Equal([new FoldRegion(text.IndexOf('{'), text.IndexOf('}', 5) + 1)], Gs2Folding.Regions(text));
    }

    [Fact]
    public void An_unterminated_string_ends_at_the_end_of_its_line()
    {
        const string text = "function a() {\n  s = \"abc;\n  b();\n}\n";
        Assert.Equal([new FoldRegion(text.IndexOf('{'), text.LastIndexOf('}') + 1)], Gs2Folding.Regions(text));
    }

    [Fact]
    public void Deeply_nested_blocks_do_not_overflow_and_are_capped()
    {
        const int depth = 20000;
        string text = string.Concat(Enumerable.Repeat("{\n", depth)) + string.Concat(Enumerable.Repeat("}\n", depth));
        var watch = Stopwatch.StartNew();
        IReadOnlyList<FoldRegion> regions = Gs2Folding.Regions(text);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "took " + watch.Elapsed);
        Assert.Equal(Gs2Folding.MaximumRegions, regions.Count);
        Assert.Equal(0, regions[0].Start);
        Assert.Equal(text.Length - 1, regions[0].End);
        for (int i = 1; i < regions.Count; i++) Assert.True(regions[i].Start > regions[i - 1].Start);
    }

    [Fact]
    public void Twenty_thousand_opening_braces_never_closed_make_no_region()
    {
        string text = string.Concat(Enumerable.Repeat("{\n", 20000));
        Assert.Empty(Gs2Folding.Regions(text));
    }

    [Fact]
    public void Carriage_return_and_line_feed_line_breaks_count_as_one_line()
    {
        const string text = "function a() {\r\n  x();\r\n}\r\nif (b) {\r\n}\r\n";
        IReadOnlyList<FoldRegion> regions = Gs2Folding.Regions(text);
        Assert.Equal(2, regions.Count);
        Assert.Equal(new FoldRegion(text.IndexOf('{'), text.IndexOf('}') + 1), regions[0]);
        Assert.Equal(new FoldRegion(text.LastIndexOf('{'), text.LastIndexOf('}') + 1), regions[1]);
    }

    [Fact]
    public void A_lone_carriage_return_is_a_line_break()
    {
        const string text = "function a() {\r  x();\r}\rif (b) { c(); }\r";
        IReadOnlyList<FoldRegion> regions = Gs2Folding.Regions(text);
        Assert.Equal([new FoldRegion(text.IndexOf('{'), text.IndexOf('}') + 1)], regions);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("}")]
    [InlineData("\"")]
    [InlineData("/*")]
    [InlineData("\\")]
    public void Odd_texts_do_not_throw(string? text) => Assert.Empty(Gs2Folding.Regions(text));
}

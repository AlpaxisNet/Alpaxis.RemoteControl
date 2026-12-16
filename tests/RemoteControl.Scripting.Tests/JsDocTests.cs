using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

public sealed class JsDocTests
{
    [Fact]
    public void Parses_summary_params_and_return()
    {
        JsDoc doc = JsDocParser.Parse("/** Adds. @param {int} a first @param b second @return {int} the sum */");

        Assert.Equal("Adds.", doc.Summary);
        Assert.Equal(2, doc.Params.Count);
        Assert.Equal(new JsDocParam("a", "int", "first"), doc.Params[0]);
        Assert.Equal(new JsDocParam("b", "", "second"), doc.Params[1]);
        Assert.Equal("int", doc.ReturnType);
        Assert.Equal("the sum", doc.ReturnText);
        Assert.Empty(doc.Tags);
        Assert.False(doc.IsEmpty);
    }

    [Fact]
    public void Aliases_are_read_as_param_and_return()
    {
        JsDoc doc = JsDocParser.Parse("/**\n * @arg x one\n * @argument {string} y two\n * @returns {bool} yes\n */");

        Assert.Equal(["x", "y"], doc.Params.Select(p => p.Name));
        Assert.Equal("string", doc.Params[1].Type);
        Assert.Equal("bool", doc.ReturnType);
        Assert.Equal("yes", doc.ReturnText);
    }

    [Fact]
    public void Optional_brackets_removed()
    {
        JsDoc doc = JsDocParser.Parse("/** @param {object} [opts] extra settings @param [n=5] a count */");

        Assert.Equal("opts", doc.Params[0].Name);
        Assert.Equal("extra settings", doc.Params[0].Text);
        Assert.Equal("n", doc.Params[1].Name);
        Assert.Equal("a count", doc.Params[1].Text);
    }

    [Fact]
    public void Multiline_description_continues()
    {
        JsDoc doc = JsDocParser.Parse(
            "/**\r\n * First line.\r\n * Second line.\r\n *\r\n * @param a the first\r\n *   continues here\r\n * @return the end\r\n *   of it\r\n */");

        Assert.Equal("First line.\nSecond line.", doc.Summary);
        Assert.Equal("the first\ncontinues here", doc.Params[0].Text);
        Assert.Equal("the end\nof it", doc.ReturnText);
    }

    [Fact]
    public void Description_tag_goes_into_the_summary()
    {
        JsDoc doc = JsDocParser.Parse("/** @description Does it. @desc More. */");

        Assert.Equal("Does it.\nMore.", doc.Summary);
        Assert.Empty(doc.Tags);
    }

    [Fact]
    public void Other_tags_kept()
    {
        JsDoc doc = JsDocParser.Parse("/** Text. @see Foo\n * @deprecated use bar\n * @private */");

        Assert.Equal(["see", "deprecated", "private"], doc.Tags.Select(t => t.Name));
        Assert.Equal("Foo", doc.Tags[0].Text);
        Assert.Equal("use bar", doc.Tags[1].Text);
        Assert.Equal("", doc.Tags[2].Text);
    }

    [Fact]
    public void Lone_at_sign_is_ignored()
    {
        JsDoc doc = JsDocParser.Parse("/** @ */");
        Assert.True(doc.IsEmpty);

        doc = JsDocParser.Parse("/**\n * Hello\n * @\n * @param a x\n */");
        Assert.Equal("Hello", doc.Summary);
        Assert.Single(doc.Params);
        Assert.Empty(doc.Tags);

        doc = JsDocParser.Parse("/** mail me@host or @ here */");
        Assert.Equal("mail me@host or @ here", doc.Summary);
    }

    [Theory]
    [InlineData("/* x */")]
    [InlineData("// x")]
    [InlineData("")]
    [InlineData("/**/")]
    [InlineData("/** */")]
    public void Not_a_doc_comment_is_empty(string comment)
    {
        JsDoc doc = JsDocParser.Parse(comment);

        Assert.True(doc.IsEmpty);
        Assert.Equal(JsDoc.Empty.Summary, doc.Summary);
        Assert.Empty(doc.Params);
    }

    [Fact]
    public void Unterminated_comment_is_still_read()
    {
        JsDoc doc = JsDocParser.Parse("/** Typing {int @param {int a");

        Assert.Equal("Typing {int", doc.Summary);
        Assert.Equal("a", doc.Params[0].Name);
    }

    [Fact]
    public void Nested_braces_in_a_type_are_matched()
    {
        JsDoc doc = JsDocParser.Parse("/** @param {Map<{a:int}>} m the map */");

        Assert.Equal("Map<{a:int}>", doc.Params[0].Type);
        Assert.Equal("the map", doc.Params[0].Text);
    }

    [Fact]
    public void Huge_comment_is_bounded()
    {
        string huge = "/** " + new string('x', 200_000) + " */";
        JsDoc doc = JsDocParser.Parse(huge);
        Assert.Equal(8_000, doc.Summary.Length);

        string manyParams = "/** " + string.Concat(Enumerable.Range(0, 5_000).Select(i => "@param p" + i + " " + new string('y', 100) + " ")) + "*/";
        JsDoc many = JsDocParser.Parse(manyParams);
        Assert.Equal(256, many.Params.Count);
        Assert.Equal(Enumerable.Range(0, 256).Select(i => "p" + i), many.Params.Select(p => p.Name));
        Assert.All(many.Params, p => Assert.Equal(new string('y', 100), p.Text));

        string manyLines = "/**" + string.Concat(Enumerable.Repeat("\n * line", 50_000)) + "\n */";
        Assert.Equal(8_000, JsDocParser.Parse(manyLines).Summary.Length);
    }

    [Fact]
    public void Tags_are_capped_at_256_and_the_first_ones_are_kept()
    {
        string comment = "/** " + string.Concat(Enumerable.Range(0, 1_000).Select(i => "@tag" + i + " text" + i + " ")) + "*/";

        JsDoc doc = JsDocParser.Parse(comment);

        Assert.Equal(256, doc.Tags.Count);
        Assert.Equal(Enumerable.Range(0, 256).Select(i => "tag" + i), doc.Tags.Select(t => t.Name));
        Assert.Equal("text255", doc.Tags[255].Text);
    }

    [Fact]
    public void Params_past_the_cap_do_not_take_the_text_that_follows()
    {
        string comment = "/** " + string.Concat(Enumerable.Range(0, 257).Select(i => "@param p" + i + " t" + i + " ")) + "\n * more text */";

        JsDoc doc = JsDocParser.Parse(comment);

        Assert.Equal(256, doc.Params.Count);
        Assert.Equal("t255", doc.Params[255].Text);
        Assert.Equal("", doc.Summary);
    }

    [Fact]
    public void A_repeated_param_name_replaces_the_earlier_entry_in_place()
    {
        JsDoc doc = JsDocParser.Parse("/** @param {int} a first @param b other @param {string} A second */");

        Assert.Equal(2, doc.Params.Count);
        Assert.Equal(new JsDocParam("a", "string", "second"), doc.Params[0]);
        Assert.Equal(new JsDocParam("b", "", "other"), doc.Params[1]);
    }

    [Fact]
    public void ToText_lists_summary_params_return_and_tags()
    {
        JsDoc doc = JsDocParser.Parse("/** Adds. @param {int} a first @param b @return {int} the sum @see Foo */");

        Assert.Equal(
            "Adds.\nParameters:\n  a (int): first\n  b\nReturns (int): the sum\nSee: Foo",
            doc.ToText());
        Assert.Equal("", JsDoc.Empty.ToText());
        Assert.Equal("Returns: done", JsDocParser.Parse("/** @return done */").ToText());
    }

    [Fact]
    public void Garbage_never_throws()
    {
        string[] samples = ["/**", "/***/", "/** @param", "/** @param {", "/** @param [", "/** @return {", "/** \0 @\0 */", "\ud800/** @param \ud800 x */"];
        foreach (string sample in samples)
        {
            JsDocParser.Parse(sample);
        }
    }
}

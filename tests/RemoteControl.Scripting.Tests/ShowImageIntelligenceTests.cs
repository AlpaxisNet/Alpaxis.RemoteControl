using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

/// <summary>The image that <c>findimg(...)</c> and the show functions return: its members in a <c>with</c> and after a dot.</summary>
public sealed class ShowImageIntelligenceTests
{
    private const string Client = "//#CLIENTSIDE\n";

    private static readonly ApiDefinitionSet Api = ApiDefinitionSet.Create([new ApiDefinition("setTimer", "function", ["seconds"], scope: "script")]);

    private static (IntelligenceContext Context, int Caret) Read(string textWithCaret)
    {
        int caret = textWithCaret.IndexOf('|', StringComparison.Ordinal);
        return (new IntelligenceContext(ScriptModel.Build(textWithCaret.Remove(caret, 1)), Api, NoClassSource.Instance, NoGameNames.Instance), caret);
    }

    private static string[] Names(string textWithCaret)
    {
        (IntelligenceContext context, int caret) = Read(textWithCaret);
        return ScriptIntelligence.Complete(context, caret, CompletionTrigger.UserRequested)?.Items.Select(item => item.InsertText).ToArray() ?? [];
    }

    [Theory]
    [InlineData("function onCreated() { with (findimg(200)) { | } }")]
    [InlineData("function onCreated() { with (findimg()) { | } }")]
    [InlineData("function onCreated() { with (this.findimg(200)) { | } }")]
    [InlineData("function onCreated() { with (FindImg(200)) { this.| } }")]
    [InlineData("function onCreated() { with (showimg(200, \"a.png\", 1, 2)) { | } }")]
    [InlineData("function onCreated() { findimg(200).| }")]
    [InlineData("function onCreated() { temp.i = showtext(200, 1, 2, \"Arial\", \"c\", \"hi\"); temp.i.| }")]
    [InlineData("function onCreated() { this.i = findimg(200); with (this.i) { | } }")]
    public void The_members_of_a_show_image_are_offered(string text)
    {
        foreach (string script in new[] { Client + text, text })
        {
            string[] names = Names(script);
            foreach (string member in new[] { "layer", "alpha", "zoom", "rotation", "attachtoowner", "emitter" }) Assert.Contains(member, names);
        }
    }

    [Fact]
    public void Only_the_image_has_them_and_its_level_is_a_level()
    {
        Assert.DoesNotContain("attachtoowner", Names(Client + "function onCreated() { with (findimg(200)) { } | }"));
        Assert.DoesNotContain("attachtoowner", Names(Client + "function onCreated() { with (other(200)) { | } }"));

        // The rest of the general context stays, and what is typed filters.
        Assert.Contains("setTimer", Names(Client + "function onCreated() { with (findimg(200)) { setT| } }"));
        Assert.DoesNotContain("setTimer", Names(Client + "function onCreated() { findimg(200).| }"));

        (IntelligenceContext context, int caret) = Read("function onCreated() { findimg(200).level.| }");
        Assert.Equal(ReceiverKind.Level, ReceiverResolver.Resolve(context, caret - 1)!.Kind);
    }

    [Fact]
    public void The_hover_names_the_type()
    {
        (IntelligenceContext context, int caret) = Read(Client + "function onCreated() { with (findimg(200)) { la|yer = 1; } }");
        HoverContent? hover = ScriptIntelligence.Hover(context, caret);
        Assert.NotNull(hover);
        Assert.Contains(hover.Blocks, block => block.Text.Contains("TShowImg", StringComparison.Ordinal));
    }
}

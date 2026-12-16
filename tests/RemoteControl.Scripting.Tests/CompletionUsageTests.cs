using System.Text;
using RemoteControl.Scripting.Intelligence;
using RemoteControl.Scripting.Semantics;

namespace RemoteControl.Scripting.Tests;

public sealed class CompletionUsageTests
{
    // The factor of one Record: 100 records of other keys halve a weight.
    private static readonly double Decay = Math.Pow(0.5, 1.0 / CompletionUsage.HalfLifeRecords);

    private static IntelligenceContext Context(string text, CompletionUsage? usage) =>
        new(ScriptModel.Build(text), ApiDefinitionSet.BuiltInOnly, NoClassSource.Instance, NoGameNames.Instance, usage);

    private static CompletionResult Complete(string textWithCaret, CompletionUsage? usage)
    {
        int caret = textWithCaret.IndexOf('|', StringComparison.Ordinal);
        Assert.True(caret >= 0, "the text needs a caret marker");
        string text = textWithCaret.Remove(caret, 1);
        CompletionResult? result = ScriptIntelligence.Complete(Context(text, usage), caret, CompletionTrigger.UserRequested);
        Assert.NotNull(result);
        return result;
    }

    private static string[] Names(string textWithCaret, CompletionUsage? usage) =>
        Complete(textWithCaret, usage).Items.Select(item => item.InsertText).ToArray();

    private const string ThreeFunctions =
        "function alpha() { }\nfunction beta() { }\nfunction gamma() { }\nfunction onTest() { | }";

    [Fact]
    public void Used_more_ranks_first_within_equal_match()
    {
        var usage = new CompletionUsage();
        string[] before = Names(ThreeFunctions, usage);
        Assert.True(Array.IndexOf(before, "alpha") < Array.IndexOf(before, "beta"));
        Assert.True(Array.IndexOf(before, "beta") < Array.IndexOf(before, "gamma"));

        usage.Record("gamma");
        usage.Record("gamma");
        usage.Record("beta");
        string[] after = Names(ThreeFunctions, usage);
        Assert.True(Array.IndexOf(after, "gamma") < Array.IndexOf(after, "beta"));
        Assert.True(Array.IndexOf(after, "beta") < Array.IndexOf(after, "alpha"));
    }

    [Fact]
    public void Recent_beats_old()
    {
        var usage = new CompletionUsage();
        usage.Record("old");
        usage.Record("old");
        usage.Record("old");
        for (int index = 0; index < 300; index++)
        {
            usage.Record("filler" + index);
        }

        usage.Record("recent");
        Assert.True(usage.Score("recent") > usage.Score("old"));

        // Through the ranking: alpha was used three times long ago, beta once just now.
        var ranking = new CompletionUsage();
        for (int index = 0; index < 3; index++)
        {
            ranking.Record("alpha");
        }

        for (int index = 0; index < 300; index++)
        {
            ranking.Record("other" + index);
        }

        ranking.Record("beta");
        string[] names = Names(ThreeFunctions, ranking);
        Assert.True(Array.IndexOf(names, "beta") < Array.IndexOf(names, "alpha"));
    }

    [Fact]
    public void Bounded_to_maximum()
    {
        var usage = new CompletionUsage();
        for (int index = 0; index < CompletionUsage.MaximumKeys * 3; index++)
        {
            usage.Record("key" + index);
            Assert.True(usage.Count <= CompletionUsage.MaximumKeys);
        }

        // The least used (the oldest) went; the newest stayed.
        Assert.Equal(0, usage.Score("key0"));
        Assert.True(usage.Score("key" + (CompletionUsage.MaximumKeys * 3 - 1)) > 0);
        CompletionUsage back = CompletionUsage.FromJson(usage.ToJson());
        Assert.True(back.Count <= CompletionUsage.MaximumKeys);
        Assert.True(back.Count > CompletionUsage.MaximumKeys / 2);
    }

    [Fact]
    public void Bounded_drops_the_least_used_not_the_most_used()
    {
        var usage = new CompletionUsage();
        for (int index = 0; index < 40; index++)
        {
            usage.Record("hot");
        }

        for (int index = 0; index < CompletionUsage.MaximumKeys + 200; index++)
        {
            usage.Record("cold" + index);
            if (index % 50 == 0)
            {
                usage.Record("hot");
            }
        }

        Assert.True(usage.Count <= CompletionUsage.MaximumKeys);
        Assert.True(usage.Score("hot") > 0);
    }

    [Fact]
    public void Json_round_trips()
    {
        var usage = new CompletionUsage();
        usage.Record("player.account");
        usage.Record("gamma");
        usage.Record("gamma");
        usage.Record("beta");
        string json = usage.ToJson();
        Assert.Contains("\"v\":1", json, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', json);

        CompletionUsage back = CompletionUsage.FromJson(json);
        Assert.Equal(usage.Count, back.Count);
        foreach (string key in new[] { "player.account", "gamma", "beta", "missing" })
        {
            Assert.Equal(usage.Score(key), back.Score(key), 9);
        }

        // The loaded table goes on decaying the same way.
        usage.Record("next");
        back.Record("next");
        Assert.Equal(usage.Score("gamma"), back.Score("gamma"), 9);
        Assert.Equal(usage.Score("next"), back.Score("next"), 9);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("garbage")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("42")]
    [InlineData("\"text\"")]
    [InlineData("{\"v\":1")]
    [InlineData("{\"v\":2,\"s\":{\"a\":1}}")]
    [InlineData("{\"s\":{\"a\":1}}")]
    [InlineData("{\"v\":\"1\",\"s\":{\"a\":1}}")]
    [InlineData("{\"v\":1,\"s\":[1,2]}")]
    [InlineData("{\"v\":1,\"s\":\"a\"}")]
    [InlineData("{\"v\":1,\"s\":{\"a\":\"x\",\"b\":null,\"c\":[1],\"d\":{}}}")]
    [InlineData("\0\0\0ÿþ")]
    public void Garbage_json_gives_empty(string? json)
    {
        CompletionUsage usage = CompletionUsage.FromJson(json!);
        Assert.Equal(0, usage.Count);
        Assert.Equal(0, usage.Score("a"));
        Assert.Equal("{\"v\":1,\"s\":{}}", usage.ToJson());
    }

    [Fact]
    public void Deeply_nested_json_gives_empty_without_throwing()
    {
        string nested = new string('[', 100_000) + new string(']', 100_000);
        Assert.Equal(0, CompletionUsage.FromJson(nested).Count);
        string objects = string.Concat(Enumerable.Repeat("{\"a\":", 50_000)) + "1" + new string('}', 50_000);
        Assert.Equal(0, CompletionUsage.FromJson(objects).Count);
    }

    [Fact]
    public void Match_score_still_wins_over_use()
    {
        // "abc" matches "ab" as a prefix and was never used; "axb" only by subsequence and was used a lot.
        const string text = "function abc() { }\nfunction axb() { }\nfunction onTest() { ab| }";
        var usage = new CompletionUsage();
        for (int index = 0; index < 50; index++)
        {
            usage.Record("axb");
        }

        string[] names = Names(text, usage);
        Assert.True(Array.IndexOf(names, "abc") >= 0 && Array.IndexOf(names, "axb") >= 0);
        Assert.True(Array.IndexOf(names, "abc") < Array.IndexOf(names, "axb"));
    }

    [Fact]
    public void Tie_in_match_score_inside_one_group_is_broken_by_use()
    {
        // Both are prefix matches of "ab" (score 10) and script functions; name order says abc first.
        const string text = "function abc() { }\nfunction abd() { }\nfunction onTest() { ab| }";
        string[] plain = Names(text, new CompletionUsage());
        Assert.True(Array.IndexOf(plain, "abc") < Array.IndexOf(plain, "abd"));

        var usage = new CompletionUsage();
        usage.Record("abd");
        string[] used = Names(text, usage);
        Assert.True(Array.IndexOf(used, "abd") < Array.IndexOf(used, "abc"));
    }

    [Fact]
    public void Use_never_moves_a_candidate_across_groups()
    {
        // A script function (group 2) stays before the keywords (group 4), however used the keywords are.
        const string text = "function zzzfunc() { }\nfunction onTest() { | }";
        var usage = new CompletionUsage();
        for (int index = 0; index < 100; index++)
        {
            usage.Record("while");
            usage.Record("return");
        }

        string[] names = Names(text, usage);
        int function = Array.IndexOf(names, "zzzfunc");
        Assert.True(function >= 0);
        Assert.True(function < Array.IndexOf(names, "while"));
        Assert.True(function < Array.IndexOf(names, "return"));

        // Inside the one group of the keywords the used one comes first: "while" sorts before "with" by name.
        var keywords = new CompletionUsage();
        keywords.Record("with");
        string[] typed = Names("function onTest() { w| }", keywords);
        Assert.True(Array.IndexOf(typed, "with") >= 0 && Array.IndexOf(typed, "with") < Array.IndexOf(typed, "while"));
    }

    [Fact]
    public void Without_usage_the_order_is_unchanged()
    {
        string[] texts =
        [
            ThreeFunctions,
            "function onCreated() { player.| }",
            "function onCreated() { temp.a = 1; temp.b = 2; temp.| }",
            "function onTest() { | }",
            "function onTest() { ab| }",
            "function onTest() { new | }",
            "function onTest() { play| }",
        ];
        foreach (string text in texts)
        {
            string[] baseline = Names(text, null);
            Assert.Equal(baseline, Names(text, new CompletionUsage()));
            var unrelated = new CompletionUsage();
            unrelated.Record("nothing.here");
            unrelated.Record("another");
            Assert.Equal(baseline, Names(text, unrelated));
        }
    }

    [Fact]
    public void Used_members_rank_first_after_a_dot_and_the_item_names_its_key()
    {
        const string text = "function onCreated() { player.| }";
        CompletionResult first = Complete(text, new CompletionUsage());
        CompletionItem last = first.Items[^1];
        Assert.NotEqual(first.Items[0].InsertText, last.InsertText);
        Assert.Contains(".", last.UsageKey, StringComparison.Ordinal);
        Assert.EndsWith("." + last.InsertText.ToLowerInvariant(), last.UsageKey, StringComparison.Ordinal);
        Assert.Equal(last.UsageKey, last.UsageKey.ToLowerInvariant());

        var usage = new CompletionUsage();
        usage.Record(last.UsageKey);
        CompletionResult second = Complete(text, usage);
        Assert.Equal(last.InsertText, second.Items[0].InsertText);

        // Another receiver does not borrow the use: the key carries the receiver.
        CompletionResult level = Complete("function onCreated() { level.| }", usage);
        Assert.DoesNotContain(level.Items, item => item.UsageKey == last.UsageKey && item.Scope != last.Scope);
    }

    [Fact]
    public void A_plain_name_is_its_own_key_and_names_hold_no_text_of_the_script()
    {
        CompletionResult result = Complete("/** Secret summary {braces} */\nfunction gamma(secret) { return 1; }\nfunction onTest() { gam| }", null);
        CompletionItem gamma = result.Items.First(item => item.InsertText == "gamma");
        Assert.Equal("gamma", gamma.UsageKey);
        foreach (CompletionItem item in result.Items)
        {
            Assert.DoesNotContain("{", item.UsageKey, StringComparison.Ordinal);
            Assert.DoesNotContain("Secret", item.UsageKey, StringComparison.OrdinalIgnoreCase);
            Assert.True(item.UsageKey.Length <= 128 + 128 + 1);
        }

        var usage = new CompletionUsage();
        usage.Record(gamma.UsageKey);
        Assert.DoesNotContain("Secret", usage.ToJson(), StringComparison.Ordinal);
    }

    [Fact]
    public void Class_function_key_is_class_dot_name()
    {
        var classes = new OneClass("util", "public function show() { }");
        var model = ScriptModel.Build("function onCreated() { util::sh }");
        var context = new IntelligenceContext(model, ApiDefinitionSet.BuiltInOnly, classes, NoGameNames.Instance);
        CompletionResult? result = ScriptIntelligence.Complete(context, model.Text.IndexOf("sh", StringComparison.Ordinal) + 2, CompletionTrigger.UserRequested);
        Assert.NotNull(result);
        Assert.Equal("util.show", result.Items.First(item => item.InsertText == "show").UsageKey);
    }

    private sealed class OneClass(string name, string text) : IClassSource
    {
        private readonly ClassSummary _summary = ClassSummary.From(name, ScriptModel.Build(text));

        public bool IsListLoaded => true;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public ClassLookup FindClass(string requested) =>
            requested.Equals(name, StringComparison.OrdinalIgnoreCase)
                ? new ClassLookup(ClassState.Readable, name, _summary)
                : new ClassLookup(ClassState.Missing, requested, null);

        public ClassLookup FindWeapon(string requested) => new(ClassState.Missing, requested, null);

        public ClassLookup FindNpc(string requested) => new(ClassState.Missing, requested, null);
    }

    [Fact]
    public void Key_hygiene_long_control_and_case()
    {
        var usage = new CompletionUsage();
        usage.Record(new string('a', 129));
        usage.Record("bad\nkey");
        usage.Record("bad\u0000key");
        usage.Record("tab\tkey");
        usage.Record("del\u007fkey");
        usage.Record("");
        usage.Record(null!);
        Assert.Equal(0, usage.Count);
        Assert.Equal(0, usage.Score(new string('a', 129)));
        Assert.Equal(0, usage.Score(null!));
        Assert.Equal(0, usage.Score(""));

        usage.Record(new string('a', 128));
        Assert.Equal(1, usage.Count);
        Assert.Equal(1.0, usage.Score(new string('A', 128)), 12);

        usage.Record("Player.Account");
        usage.Record("player.ACCOUNT");
        Assert.Equal(2, usage.Count);
        Assert.Equal(usage.Score("PLAYER.account"), usage.Score("player.account"));
        Assert.True(usage.Score("player.account") > 1.0);
        Assert.Contains("player.account", usage.ToJson(), StringComparison.Ordinal);
        Assert.DoesNotContain("Player", usage.ToJson(), StringComparison.Ordinal);

        // Loading applies the same rules.
        string json = "{\"v\":1,\"s\":{\"" + new string('b', 129) + "\":3,\"ok\":2,\"bad\\nkey\":4,\"Mixed.Case\":5,\"\":6}}";
        CompletionUsage loaded = CompletionUsage.FromJson(json);
        Assert.Equal(2, loaded.Count);
        Assert.Equal(2.0, loaded.Score("ok"), 12);
        Assert.Equal(5.0, loaded.Score("mixed.case"), 12);
    }

    [Fact]
    public void Scores_on_load_must_be_finite_and_not_negative()
    {
        const string json = "{\"v\":1,\"s\":{\"neg\":-1,\"inf\":1e999,\"ninf\":-1e999,\"text\":\"NaN\",\"zero\":0,\"ok\":1.5,\"big\":1e300}}";
        CompletionUsage usage = CompletionUsage.FromJson(json);
        Assert.Equal(1.5, usage.Score("ok"), 12);
        Assert.Equal(0, usage.Score("neg"));
        Assert.Equal(0, usage.Score("inf"));
        Assert.Equal(0, usage.Score("ninf"));
        Assert.Equal(0, usage.Score("text"));
        Assert.Equal(0, usage.Score("zero"));
        Assert.True(double.IsFinite(usage.Score("big")));
        Assert.True(usage.Score("big") >= usage.Score("ok"));
        Assert.True(double.IsFinite(usage.Score("missing")));

        // A huge loaded score does not break later records or the JSON.
        usage.Record("next");
        Assert.True(double.IsFinite(usage.Score("big")));
        Assert.True(double.IsFinite(usage.Score("next")));
        Assert.Equal(usage.Count, CompletionUsage.FromJson(usage.ToJson()).Count);
    }

    [Fact]
    public void Oversize_json_gives_empty()
    {
        string padded = "{\"v\":1,\"s\":{\"a\":1}}" + new string(' ', 1024 * 1024);
        Assert.Equal(0, CompletionUsage.FromJson(padded).Count);
        var builder = new StringBuilder("{\"v\":1,\"s\":{");
        for (int index = 0; index < 100_000; index++)
        {
            builder.Append("\"k").Append(index).Append("\":1,");
        }

        builder.Append("\"z\":1}}");
        Assert.True(builder.Length > 1024 * 1024);
        Assert.Equal(0, CompletionUsage.FromJson(builder.ToString()).Count);

        // Just under the cap still loads.
        string under = "{\"v\":1,\"s\":{\"a\":1}}" + new string(' ', 1024 * 1024 - 100);
        Assert.Equal(1, CompletionUsage.FromJson(under).Count);
    }

    [Fact]
    public void Many_valid_entries_on_load_are_bounded_to_the_maximum()
    {
        var builder = new StringBuilder("{\"v\":1,\"s\":{");
        for (int index = 0; index < CompletionUsage.MaximumKeys + 1500; index++)
        {
            builder.Append(index == 0 ? "" : ",").Append("\"k").Append(index).Append("\":").Append(index + 1);
        }

        builder.Append("}}");
        Assert.True(builder.Length < 1024 * 1024);
        CompletionUsage usage = CompletionUsage.FromJson(builder.ToString());
        Assert.True(usage.Count <= CompletionUsage.MaximumKeys);
        Assert.True(usage.Score("k" + (CompletionUsage.MaximumKeys + 1499)) > 0, "the highest scores are kept");
        Assert.Equal(0, usage.Score("k0"));
    }

    [Fact]
    public void Decay_math_is_pinned()
    {
        Assert.Equal(100, CompletionUsage.HalfLifeRecords);
        var usage = new CompletionUsage();
        Assert.Equal(0, usage.Score("a"));

        usage.Record("a");
        Assert.Equal(1.0, usage.Score("a"), 12);

        usage.Record("b");
        Assert.Equal(Decay, usage.Score("a"), 12);
        Assert.Equal(1.0, usage.Score("b"), 12);

        // The same key again: the old weight decays, then one is added.
        usage.Record("a");
        Assert.Equal(1.0 + Decay * Decay, usage.Score("a"), 12);
        Assert.Equal(Decay, usage.Score("b"), 12);

        // 100 records of other keys halve a weight.
        var half = new CompletionUsage();
        half.Record("x");
        for (int index = 0; index < 100; index++)
        {
            half.Record("y" + index);
        }

        Assert.Equal(0.5, half.Score("x"), 9);
        for (int index = 0; index < 100; index++)
        {
            half.Record("z" + index);
        }

        Assert.Equal(0.25, half.Score("x"), 9);
    }

    [Fact]
    public void Decay_stays_exact_over_very_many_records()
    {
        var usage = new CompletionUsage();
        usage.Record("a");
        for (int index = 0; index < 200_000; index++)
        {
            usage.Record("k" + (index % 50));
        }

        double a = usage.Score("a");
        Assert.True(double.IsFinite(a));
        Assert.True(a >= 0);
        double recent = usage.Score("k49");
        Assert.True(double.IsFinite(recent));
        Assert.True(recent > 0.5, "a key used again and again keeps a weight above one half");
        Assert.True(CompletionUsage.FromJson(usage.ToJson()).Count == usage.Count);
    }
}

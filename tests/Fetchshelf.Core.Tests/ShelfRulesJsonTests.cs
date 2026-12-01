using Fetchshelf.Core.Catalog;

namespace Fetchshelf.Core.Tests;

public sealed class ShelfRulesJsonTests
{
    [Fact]
    public void Write_ThenRead_GivesTheSameRules()
    {
        var rules = new ShelfRuleGroup(ShelfRuleJoin.And,
        [
            new ShelfRule(ShelfRuleFields.MediaType, ShelfRuleFields.EqualsOp, ["Audiobook"]),
            new ShelfRule(ShelfRuleFields.Genre, ShelfRuleFields.IncludesAny, ["13", "41"]),
            new ShelfRuleGroup(ShelfRuleJoin.Or,
            [
                new ShelfRule(ShelfRuleFields.Added, ShelfRuleFields.WithinLast, ["6"], Unit: "months"),
                new ShelfRule(ShelfRuleFields.Shelf, ShelfRuleFields.IncludesAny, ["3"]),
                new ShelfRule(ShelfRuleFields.Size, ShelfRuleFields.InBetween, ["100"], "500.5"),
            ]),
            new ShelfRule(ShelfRuleFields.Narrator, ShelfRuleFields.IsEmpty, []),
        ]);

        var json = ShelfRulesJson.Write(rules);
        var read = ShelfRulesJson.Read(json);

        Assert.Equal(json, ShelfRulesJson.Write(read));
        Assert.StartsWith("""{"version":1,"join":"and","rules":[{"field":"media_type","operator":"equals","value":"Audiobook"}""", json, StringComparison.Ordinal);
        Assert.Contains("""{"field":"added","operator":"within_last","value":6,"unit":"months"}""", json, StringComparison.Ordinal);
        Assert.Contains("""{"field":"shelf","operator":"includes_any","value":[3]}""", json, StringComparison.Ordinal);
        Assert.Contains("""{"field":"size","operator":"in_between","value":100,"valueEnd":500.5}""", json, StringComparison.Ordinal);
        var nested = Assert.IsType<ShelfRuleGroup>(read.Rules[2]);
        Assert.True(nested.IsOr);
        var size = Assert.IsType<ShelfRule>(nested.Rules[2]);
        Assert.Equal(("100", "500.5"), (size.Value, size.ValueEnd));
        Assert.Equal(["13", "41"], ((ShelfRule)read.Rules[1]).Values);
    }

    [Theory]
    [InlineData("""{"rules":[{"field":"rating","operator":"equals","value":5}]}""", "Unknown field: rating.")]
    [InlineData("""{"rules":[{"field":"title","operator":"sounds_like","value":"x"}]}""", "Unknown operator for title: sounds_like.")]
    [InlineData("""{"version":2,"rules":[]}""", "The rules are of version 2, written by a newer Fetchshelf.")]
    [InlineData("""{"join":"xor","rules":[]}""", "Unknown join: xor.")]
    [InlineData("[]", "The rules aren't a group.")]
    public void Read_RulesItCantRead_AreRefused_WithWhatTheyWere(string json, string message)
    {
        Assert.Equal(message, Assert.Throws<ShelfRuleException>(() => ShelfRulesJson.Read(json)).Message);
    }

    [Fact]
    public void Read_NoVersionOrJoin_IsAnAndGroupOfVersion1()
    {
        var rules = ShelfRulesJson.Read("""{"rules":[{"field":"title","operator":"contains","value":"Dune"}]}""");

        Assert.False(rules.IsOr);
        Assert.Equal("Dune", Assert.IsType<ShelfRule>(Assert.Single(rules.Rules)).Value);
    }
}

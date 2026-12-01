using Fetchshelf.Core.Catalog;

namespace Fetchshelf.Core.Tests;

/// <summary>The rule editor's lines: rules to lines and back, and the editor's buttons.</summary>
public sealed class ShelfRuleOutlineTests
{
    private static readonly ShelfRuleGroup Rules = new(ShelfRuleJoin.And,
    [
        new ShelfRule(ShelfRuleFields.Title, ShelfRuleFields.Contains, ["Moon"]),
        new ShelfRuleGroup(ShelfRuleJoin.Or,
        [
            new ShelfRule(ShelfRuleFields.Author, ShelfRuleFields.IncludesAny, ["Ann Leckie"]),
        ]),
        new ShelfRule(ShelfRuleFields.Size, ShelfRuleFields.LessThan, ["100"]),
    ]);

    [Fact]
    public void From_ThenToRules_GivesTheSameRules()
    {
        var rows = ShelfRuleOutline.From(Rules);

        Assert.Equal([0, 1, 1, 2, 1], rows.Select(row => row.Depth));
        var (rules, ruleAt) = ShelfRuleOutline.ToRules(ShelfRuleOutline.Normalize(rows));
        Assert.Equal(ShelfRulesJson.Write(Rules), ShelfRulesJson.Write(rules));
        Assert.Equal([1, 3, 4], ruleAt.Keys.Order());
    }

    [Fact]
    public void AddRule_GoesLastInItsGroup_AndAddGroup_ComesWithARule()
    {
        var rows = ShelfRuleOutline.From(Rules);

        ShelfRuleOutline.Apply(rows, "add-rule:2");
        ShelfRuleOutline.Apply(rows, "add-group:0");

        var (rules, _) = ShelfRuleOutline.ToRules(rows);
        Assert.Equal(2, ((ShelfRuleGroup)rules.Rules[1]).Rules.Count);
        var added = Assert.IsType<ShelfRuleGroup>(rules.Rules[^1]);
        var rule = Assert.IsType<ShelfRule>(Assert.Single(added.Rules));
        Assert.Equal((ShelfRuleFields.Title, ShelfRuleFields.Contains), (rule.Field, rule.Operator));
        Assert.True(added.IsOr);
    }

    [Fact]
    public void Remove_TakesTheGroupWithItsRules_ButNotTheTopGroup()
    {
        var rows = ShelfRuleOutline.From(Rules);

        ShelfRuleOutline.Apply(rows, "remove:2");
        ShelfRuleOutline.Apply(rows, "remove:0");

        Assert.Equal(3, rows.Count);
        Assert.Equal([ShelfRuleFields.Title, ShelfRuleFields.Size], ShelfRuleOutline.ToRules(rows).Rules.AllRules().Select(rule => rule.Field));
    }

    [Fact]
    public void AFieldChanged_StartsItsOperatorAndValuesAgain()
    {
        var rows = ShelfRuleOutline.From(Rules);
        rows[1].Field = ShelfRuleFields.Added;

        ShelfRuleOutline.Apply(rows, "field:1");

        Assert.Equal((ShelfRuleFields.WithinLast, "months"), (rows[1].Operator, rows[1].Unit));
        Assert.Empty(rows[1].Values);
    }

    [Fact]
    public void Normalize_MakesPostedLinesWhole()
    {
        var rows = ShelfRuleOutline.Normalize(
        [
            new ShelfRuleRow { Depth = 4, Field = "rating", Operator = "equals" },
            new ShelfRuleRow { Depth = 7, Field = ShelfRuleFields.Title, Operator = "sounds_like" },
        ]);

        // A top group is put first, and each line comes under it, with a field and an operator it knows.
        Assert.True(rows[0].IsGroup);
        Assert.Equal([0, 1, 1], rows.Select(row => row.Depth));
        Assert.Equal((ShelfRuleFields.Title, ShelfRuleFields.EqualsOp), (rows[1].Field, rows[1].Operator));
        Assert.Equal(ShelfRuleFields.Contains, rows[2].Operator);
    }

    [Fact]
    public void ToRules_LeavesEmptyValuesOut()
    {
        var rows = ShelfRuleOutline.Normalize(
        [
            new ShelfRuleRow { IsGroup = true },
            new ShelfRuleRow { Depth = 1, Field = ShelfRuleFields.Author, Operator = ShelfRuleFields.IncludesAny, Values = ["Ann Leckie", "", null, " Frank Herbert "] },
        ]);

        Assert.Equal(["Ann Leckie", "Frank Herbert"], Assert.IsType<ShelfRule>(Assert.Single(ShelfRuleOutline.ToRules(rows).Rules.Rules)).Values);
    }
}

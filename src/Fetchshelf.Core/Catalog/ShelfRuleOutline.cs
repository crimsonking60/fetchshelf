using System.Globalization;

namespace Fetchshelf.Core.Catalog;

/// <summary>
/// One line of the rule editor's form: a group (with its join) or a rule, at its depth under the top group. The editor
/// posts the lines as they are, and <see cref="ShelfRuleOutline"/> turns them into rules and back.
/// </summary>
public sealed class ShelfRuleRow
{
    public int Depth { get; set; }

    public bool IsGroup { get; set; }

    public string? Join { get; set; }

    public string? Field { get; set; }

    public string? Operator { get; set; }

    public List<string?> Values { get; set; } = [];

    public string? ValueEnd { get; set; }

    public string? Unit { get; set; }

    /// <summary>Whether the editor shows an empty box for another name; set by <c>add-value</c>, not posted.</summary>
    public bool AnotherValue { get; set; }
}

/// <summary>
/// The rule editor's lines: a group's rules follow it one deeper, so the form is flat and the tree is rebuilt from it.
/// The first line is always the top group. <see cref="Apply"/> carries out the editor's buttons.
/// </summary>
public static class ShelfRuleOutline
{
    /// <summary>A rule added to the group on line <c>n</c>.</summary>
    public const string AddRule = "add-rule";

    /// <summary>A nested group, with one rule, added to the group on line <c>n</c>.</summary>
    public const string AddGroup = "add-group";

    /// <summary>The line <c>n</c> taken out, with what is under it.</summary>
    public const string Remove = "remove";

    /// <summary>The field on line <c>n</c> changed: its operator and values start again.</summary>
    public const string FieldChanged = "field";

    /// <summary>Another box for a name on line <c>n</c>.</summary>
    public const string AddValue = "add-value";

    /// <summary>The lines for these rules.</summary>
    public static List<ShelfRuleRow> From(ShelfRuleGroup rules)
    {
        var rows = new List<ShelfRuleRow>();
        AddGroupRows(rows, rules, 0);
        return rows;
    }

    private static void AddGroupRows(List<ShelfRuleRow> rows, ShelfRuleGroup group, int depth)
    {
        rows.Add(new ShelfRuleRow { Depth = depth, IsGroup = true, Join = group.IsOr ? ShelfRuleJoin.Or : ShelfRuleJoin.And });
        foreach (var node in group.Rules)
        {
            switch (node)
            {
                case ShelfRuleGroup nested:
                    AddGroupRows(rows, nested, depth + 1);
                    break;
                case ShelfRule rule:
                    rows.Add(RowOf(rule, depth + 1));
                    break;
            }
        }
    }

    private static ShelfRuleRow RowOf(ShelfRule rule, int depth) => new()
    {
        Depth = depth,
        Field = rule.Field,
        Operator = rule.Operator,
        Values = [.. rule.Values],
        ValueEnd = rule.ValueEnd,
        Unit = rule.Unit,
    };

    /// <summary>
    /// The lines made whole: a top group first, each line at most one deeper than the one before and under a group, an
    /// unknown field or operator replaced by the first, at most <see cref="ShelfRulesJson.MaxDepth"/> deep.
    /// </summary>
    public static List<ShelfRuleRow> Normalize(IEnumerable<ShelfRuleRow>? posted)
    {
        var rows = (posted ?? []).ToList();
        if (rows.Count == 0 || !rows[0].IsGroup)
        {
            rows.Insert(0, new ShelfRuleRow { IsGroup = true });
        }

        rows[0].Depth = 0;
        // The depth of the group each line is under: a line can go one deeper than the group before it, no more.
        var groupDepths = new Stack<int>();
        foreach (var row in rows)
        {
            if (groupDepths.Count > 0)
            {
                while (groupDepths.Count > 1 && row.Depth <= groupDepths.Peek())
                {
                    groupDepths.Pop();
                }

                row.Depth = Math.Clamp(groupDepths.Peek() + 1, 1, ShelfRulesJson.MaxDepth);
            }

            if (row.IsGroup)
            {
                row.Join = row.Join == ShelfRuleJoin.Or ? ShelfRuleJoin.Or : ShelfRuleJoin.And;
                (row.Field, row.Operator, row.Values, row.ValueEnd, row.Unit) = (null, null, [], null, null);
                if (row.Depth < ShelfRulesJson.MaxDepth)
                {
                    groupDepths.Push(row.Depth);
                }

                continue;
            }

            var field = ShelfRuleFields.Find(row.Field) ?? ShelfRuleFields.All[0];
            row.Field = field.Name;
            var op = field.Operator(row.Operator) ?? field.Operators[0];
            row.Operator = op.Name;
            row.Values = row.Values.Select(value => value?.Trim()).ToList();
            if (op.Shape == ShelfRuleShape.Duration && !ShelfRuleFields.Units.Any(unit => unit.Value == row.Unit))
            {
                row.Unit = ShelfRuleFields.Units[0].Value;
            }
        }

        return rows;
    }

    /// <summary>
    /// The rules the lines make (<see cref="Normalize"/>d first), and which rule each rule line is, by line number; values
    /// left empty are left out.
    /// </summary>
    public static (ShelfRuleGroup Rules, IReadOnlyDictionary<int, ShelfRule> RuleAt) ToRules(IReadOnlyList<ShelfRuleRow> rows)
    {
        var ruleAt = new Dictionary<int, ShelfRule>();
        var index = 1;
        var rules = ReadGroup(rows, ref index, 0, ruleAt);
        return (rules, ruleAt);
    }

    private static ShelfRuleGroup ReadGroup(IReadOnlyList<ShelfRuleRow> rows, ref int index, int groupRow, Dictionary<int, ShelfRule> ruleAt)
    {
        var depth = rows[groupRow].Depth;
        var nodes = new List<ShelfRuleNode>();
        while (index < rows.Count && rows[index].Depth > depth)
        {
            var row = rows[index];
            var at = index++;
            if (row.IsGroup)
            {
                nodes.Add(ReadGroup(rows, ref index, at, ruleAt));
            }
            else
            {
                var rule = new ShelfRule(
                    row.Field!, row.Operator!, row.Values.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!.Trim()).ToList(),
                    string.IsNullOrWhiteSpace(row.ValueEnd) ? null : row.ValueEnd.Trim(), row.Unit);
                ruleAt[at] = rule;
                nodes.Add(rule);
            }
        }

        return new ShelfRuleGroup(rows[groupRow].Join ?? ShelfRuleJoin.And, nodes);
    }

    /// <summary>
    /// Carries out an editor button, <c>name:line</c> (such as <c>add-rule:0</c>), on <see cref="Normalize"/>d lines; an
    /// unknown one, or one for a line that isn't there, changes nothing.
    /// </summary>
    public static void Apply(List<ShelfRuleRow> rows, string? action)
    {
        var parts = (action ?? string.Empty).Split(':', 2);
        if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var line) || line >= rows.Count)
        {
            return;
        }

        var row = rows[line];
        switch (parts[0])
        {
            case AddRule when row.IsGroup:
                rows.Insert(EndOf(rows, line), RowOf(ShelfRuleFields.NewRule(), row.Depth + 1));
                break;
            case AddGroup when row.IsGroup && row.Depth + 2 <= ShelfRulesJson.MaxDepth:
                var end = EndOf(rows, line);
                rows.Insert(end, new ShelfRuleRow { Depth = row.Depth + 1, IsGroup = true, Join = ShelfRuleJoin.Or });
                rows.Insert(end + 1, RowOf(ShelfRuleFields.NewRule(), row.Depth + 2));
                break;
            case Remove when line > 0:
                rows.RemoveRange(line, EndOf(rows, line) - line);
                break;
            case FieldChanged when !row.IsGroup:
                var fresh = ShelfRuleFields.NewRule(row.Field ?? string.Empty);
                (row.Operator, row.Values, row.ValueEnd, row.Unit) = (fresh.Operator, [], null, fresh.Unit);
                break;
            case AddValue when !row.IsGroup:
                row.AnotherValue = true;
                break;
        }
    }

    /// <summary>The line after the last one under line <paramref name="line"/>.</summary>
    private static int EndOf(List<ShelfRuleRow> rows, int line)
    {
        var end = line + 1;
        while (end < rows.Count && rows[end].Depth > rows[line].Depth)
        {
            end++;
        }

        return end;
    }
}

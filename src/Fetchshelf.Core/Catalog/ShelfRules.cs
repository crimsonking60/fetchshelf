namespace Fetchshelf.Core.Catalog;

/// <summary>A part of a magic shelf's rules: a rule, or a group of them.</summary>
public abstract record ShelfRuleNode;

/// <summary>
/// One rule of a magic shelf: a field of the book (<see cref="ShelfRuleFields"/>), an operator, and its values: one or
/// more for most operators, a second in <see cref="ValueEnd"/> for <c>in_between</c>, and a <see cref="Unit"/> for
/// <c>within_last</c> and <c>older_than</c>.
/// </summary>
public sealed record ShelfRule(string Field, string Operator, IReadOnlyList<string> Values, string? ValueEnd = null, string? Unit = null) : ShelfRuleNode
{
    /// <summary>The first value, or null when there is none.</summary>
    public string? Value => Values.Count > 0 ? Values[0] : null;
}

/// <summary>
/// A group of rules, each a rule or a nested group: all of them must match (<see cref="ShelfRuleJoin.And"/>), or one
/// (<see cref="ShelfRuleJoin.Or"/>). An empty group matches every book.
/// </summary>
public sealed record ShelfRuleGroup(string Join, IReadOnlyList<ShelfRuleNode> Rules) : ShelfRuleNode
{
    /// <summary>The rules of a new magic shelf: none, so every book, until rules are added.</summary>
    public static readonly ShelfRuleGroup Empty = new(ShelfRuleJoin.And, []);

    public bool IsOr => Join == ShelfRuleJoin.Or;

    /// <summary>Every rule in the group and its nested groups, in order.</summary>
    public IEnumerable<ShelfRule> AllRules() =>
        Rules.SelectMany(node => node switch
        {
            ShelfRule rule => [rule],
            ShelfRuleGroup group => group.AllRules(),
            _ => [],
        });
}

/// <summary>How a group's rules are joined.</summary>
public static class ShelfRuleJoin
{
    public const string And = "and";
    public const string Or = "or";
}

/// <summary>Why a magic shelf's rules couldn't be read: an unknown field or operator, or JSON that isn't rules.</summary>
public sealed class ShelfRuleException(string message) : Exception(message);

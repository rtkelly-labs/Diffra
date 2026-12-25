using Diffra.Protocol;

namespace Diffra.Engine;

/// <summary>What a rule says about a value, from least to most serious.</summary>
public enum Severity
{
    Pass,
    Warn,
    NeedsReview,
    Fail,
}

/// <summary>A size of change: an amount in the field's own unit, or a percentage.</summary>
public sealed record Bound(ExactDecimal Amount, bool Percent)
{
    /// <summary>Whether a change of <paramref name="delta"/> from <paramref name="from"/> is larger. Any change from zero is.</summary>
    public bool IsExceeded(ExactDecimal from, ExactDecimal delta) => Percent
        ? delta.Abs() * ExactDecimal.From(100) > Amount * from.Abs()
        : delta.Abs() > Amount;

    public string Text(FieldDefinition field) => Percent ? $"{Amount}%" : Show.Number(Amount, field);
}

/// <summary>Which way a value has to move for a rule to apply.</summary>
public enum Movement
{
    Increase,
    Decrease,

    /// <summary>Whichever way is worse for the field.</summary>
    Worse,
}

/// <summary>A change that is large enough to matter. With <see cref="And"/>, it has to exceed both.</summary>
public sealed record ChangeRule(Movement Movement, Bound Above, Bound? And)
{
    /// <summary>Whether going from one value to the other is such a change.</summary>
    public bool Matches(ExactDecimal from, ExactDecimal to, BetterDirection better)
    {
        var delta = to - from;
        var up = Movement switch
        {
            Movement.Increase => true,
            Movement.Decrease => false,
            _ => better != BetterDirection.Higher,
        };

        // With no better direction there is no worse one either, so either way counts.
        var direction = Movement == Movement.Worse && better == BetterDirection.None ? delta.Sign != 0 : up ? delta.Sign > 0 : delta.Sign < 0;
        return direction && Above.IsExceeded(from, delta) && (And is null || And.IsExceeded(from, delta));
    }

    public string Text(FieldDefinition field) =>
        $"{Movement switch { Movement.Increase => "increase", Movement.Decrease => "decrease", _ => "worse by" }}{(Movement == Movement.Worse ? " more than " : " above ")}{Above.Text(field)}{(And is null ? string.Empty : $" and {And.Text(field)}")}";
}

/// <summary>A change from one tag or enum member to another. <c>*</c> stands for any, and for no value at all.</summary>
public sealed record Transition(string From, string To)
{
    public bool Matches(string? from, string? to) =>
        from != to && (From == "*" || From == from) && (To == "*" || To == to);
}

/// <summary>What a value on its own must not be.</summary>
public sealed record CheckRule(Severity Severity)
{
    public ExactDecimal? Above { get; init; }

    public ExactDecimal? Below { get; init; }

    /// <summary>The age of a date, in nanoseconds.</summary>
    public ExactDecimal? AgeAbove { get; init; }

    /// <summary>The enum members or tags it must not be.</summary>
    public IReadOnlyList<string>? Is { get; init; }
}

/// <summary>What must not happen between the comparison point and this commit.</summary>
public sealed record VersusRule(Severity Severity)
{
    public IReadOnlyList<ChangeRule> Changes { get; init; } = [];

    public IReadOnlyList<Transition> Transitions { get; init; } = [];

    /// <summary>Any change counts, except the transitions in <see cref="Except"/>.</summary>
    public bool Changed { get; init; }

    public IReadOnlyList<Transition> Except { get; init; } = [];
}

/// <summary>How a value compares with the commits before it.</summary>
public sealed record SeriesRule(IReadOnlyList<VersusRule> Levels)
{
    public int? Commits { get; init; }

    /// <summary>How old a record may be, in nanoseconds.</summary>
    public ExactDecimal? MaxAge { get; init; }

    public int? MinPoints { get; init; }

    /// <summary>Compare with the mean of the window rather than its median.</summary>
    public bool Mean { get; init; }

    /// <summary>On a target branch, name the commit where the values shifted.</summary>
    public bool ChangePoint { get; init; }

    /// <summary>State a threshold of this many times the window's spread, for the reader to consider.</summary>
    public double? Suggest { get; init; }
}

/// <summary>Every rule for one field, or for one part of it.</summary>
public sealed record FieldRules
{
    public IReadOnlyList<CheckRule> Check { get; init; } = [];

    public IReadOnlyList<VersusRule> Versus { get; init; } = [];

    public SeriesRule? Series { get; init; }

    /// <summary>What a key that was not there before means. Null when no rule says.</summary>
    public Severity? Added { get; init; }

    public Severity? Removed { get; init; }

    /// <summary>What a contract element's own impact means.</summary>
    public IReadOnlyDictionary<string, Severity>? Impact { get; init; }

    public IReadOnlyDictionary<string, FieldRules> Parts { get; init; } = new Dictionary<string, FieldRules>();

    /// <summary>Rules for a variant's parts that apply only while it has one tag.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, FieldRules>> When { get; init; } = new Dictionary<string, IReadOnlyDictionary<string, FieldRules>>();
}

/// <summary>A named rule set of a dataset: rules by field, where <c>*</c> covers every field not named.</summary>
public sealed record RuleSet(string Name, IReadOnlyDictionary<string, FieldRules> Fields)
{
    /// <summary>The name of the rules Diffra suggests for each standard type.</summary>
    public const string Recommended = "recommended";

    public FieldRules? For(string field) => Fields.GetValueOrDefault(field) ?? Fields.GetValueOrDefault("*");
}

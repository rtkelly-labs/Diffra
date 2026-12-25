using System.Globalization;
using System.Text;
using System.Text.Json;
using Diffra.Protocol;
using Diffra.RootFile;

namespace Diffra.Engine;

/// <summary>A root file's rule sets by dataset, and what is wrong with them.</summary>
public sealed record RuleBook(IReadOnlyDictionary<string, IReadOnlyDictionary<string, RuleSet>> Datasets, IReadOnlyList<string> Problems)
{
    /// <summary>The rule set a project applies to a dataset, or null when it applies none.</summary>
    public RuleSet? Find(RootFileDocument root, string project, string dataset)
    {
        ArgumentNullException.ThrowIfNull(root);
        return root.Projects.GetValueOrDefault(project)?.Datasets.GetValueOrDefault(dataset) is { } name
            ? Datasets.GetValueOrDefault(dataset)?.GetValueOrDefault(name)
            : null;
    }
}

/// <summary>
/// Reads the rules of a root file that already loaded. The root-file library checks names and structure and leaves
/// rules alone; this reads each one against what its field holds, so <c>10KiB</c> on a count is a problem.
/// </summary>
public static class RuleReader
{
    private static readonly (string Suffix, long Size)[] ByteUnits = [("KiB", 1024), ("MiB", 1024 * 1024), ("GiB", 1024L * 1024 * 1024), ("B", 1)];
    private static readonly (string Suffix, long Size)[] TimeUnits =
        [("ns", 1), ("us", 1_000), ("ms", 1_000_000), ("s", 1_000_000_000), ("m", 60_000_000_000), ("h", 3_600_000_000_000), ("d", 86_400_000_000_000)];

    /// <summary>How many nanoseconds a unit of time is, or null when it is not one.</summary>
    internal static long? Nanoseconds(string? unit) => TimeUnits.Where(known => known.Suffix == unit).Select(known => (long?)known.Size).FirstOrDefault();

    /// <summary>Reads every dataset's rule sets, with the recommended one of each standard type.</summary>
    public static RuleBook Read(RootFileDocument root, string text)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(text);
        var problems = new List<string>();
        var book = new Dictionary<string, IReadOnlyDictionary<string, RuleSet>>(StringComparer.Ordinal);
        using var document = YamlJson.Convert(Encoding.UTF8.GetBytes(text));
        var datasets = document.RootElement[0].GetProperty("datasets");
        foreach (var dataset in root.Datasets.Values)
        {
            var fields = Definitions.Fields(dataset);
            var sets = new Dictionary<string, RuleSet>(StringComparer.Ordinal);
            if (RecommendedRules.For(dataset.TypeName) is { } recommended)
            {
                sets[RuleSet.Recommended] = recommended;
            }

            var custom = DatasetCatalog.Find(dataset.TypeName) is null;
            if (datasets.GetProperty(dataset.Name).TryGetProperty("rules", out var rules) && rules.ValueKind == JsonValueKind.Object)
            {
                foreach (var set in rules.EnumerateObject())
                {
                    var reader = new Reader(problems, $"{dataset.Name}.rules.{set.Name}");
                    sets[set.Name] = new RuleSet(set.Name, custom
                        ? new Dictionary<string, FieldRules> { [Definitions.CustomField] = reader.Field(set.Value, fields[0]) }
                        : reader.Fields(set.Value, fields, dataset.TypeName));
                }
            }

            book[dataset.Name] = sets;
        }

        return new RuleBook(book, problems);
    }

    /// <summary>Reads one amount, such as <c>10KiB</c>, <c>2ms</c>, <c>5%</c> or <c>0.01</c>.</summary>
    public static Bound? Amount(string text, FieldDefinition field)
    {
        var kind = field.Kind;
        if (text.EndsWith('%'))
        {
            return kind != MeasureKind.Ratio && kind != MeasureKind.Datetime && ExactDecimal.TryParse(text[..^1], out var share) && share.Sign >= 0 ? new Bound(share, true) : null;
        }

        var units = kind == MeasureKind.Bytes ? ByteUnits : kind is MeasureKind.Duration or MeasureKind.Datetime ? TimeUnits : null;
        if (units is null)
        {
            return ExactDecimal.TryParse(text, out var plain) ? new Bound(plain, false) : null;
        }

        // The longest suffix wins, so that 5ms is not 5m with an s left over.
        foreach (var (suffix, size) in units.OrderByDescending(unit => unit.Suffix.Length))
        {
            if (text.EndsWith(suffix, StringComparison.Ordinal) && ExactDecimal.TryParse(text[..^suffix.Length], out var number))
            {
                return new Bound(number * ExactDecimal.From(size), false);
            }
        }

        return null;
    }

    internal static string Word(Severity severity) => severity switch
    {
        Severity.Fail => "fail",
        Severity.NeedsReview => "needs-review",
        Severity.Warn => "warn",
        _ => "pass",
    };

    private sealed class Reader(List<string> problems, string path)
    {
        public Dictionary<string, FieldRules> Fields(JsonElement set, IReadOnlyList<FieldDefinition> definitions, string type)
        {
            var result = new Dictionary<string, FieldRules>(StringComparer.Ordinal);
            Members(set, member =>
            {
                if (member.Name != "fields")
                {
                    return false;
                }

                foreach (var field in Objects(member.Value))
                {
                    // Only a table takes fields its converter does not declare: a metric names its own.
                    if (definitions.FirstOrDefault(candidate => candidate.Name == field.Name) is null && DatasetCatalog.Find(type)!.Name != DatasetCatalog.Table)
                    {
                        problems.Add($"{path}: {type} has no field '{field.Name}'; it has {string.Join(", ", definitions.Where(candidate => candidate.Judged).Select(candidate => candidate.Name))}.");
                        continue;
                    }

                    result[field.Name] = At(field.Name).Field(field.Value, Definitions.Field(definitions, field.Name, keyed: true));
                }

                return true;
            });
            return result;
        }

        public FieldRules Field(JsonElement rules, FieldDefinition field)
        {
            var result = new FieldRules();
            if (!field.Judged)
            {
                problems.Add($"{path}: '{field.Name}' is shown and never judged, so it takes no rules.");
                return result;
            }

            Members(rules, member =>
            {
                switch (member.Name)
                {
                    case "check":
                        result = result with { Check = [.. Levels(member.Value).Select(level => At($"check.{level.Name}").Check(level.Value, level.Severity, field)).OfType<CheckRule>()] };
                        return true;
                    case "versus":
                        result = result with { Versus = [.. Levels(member.Value).Select(level => At($"versus.{level.Name}").Versus(level.Value, level.Severity, field))] };
                        return true;
                    case "series":
                        result = result with { Series = At("series").Series(member.Value, field) };
                        return true;
                    case "keys" or "collection":
                        foreach (var change in Objects(member.Value))
                        {
                            var severity = Severity(change.Value);
                            result = change.Name switch
                            {
                                "added" => result with { Added = severity },
                                "removed" => result with { Removed = severity },
                                "changed" when severity is { } changed => result with { Versus = [.. result.Versus, new VersusRule(changed) { Changed = true }] },
                                _ => Unknown(change.Name, result),
                            };
                        }

                        return true;
                    case "impact":
                        result = result with { Impact = Objects(member.Value).ToDictionary(item => item.Name, item => Severity(item.Value) ?? Engine.Severity.Pass, StringComparer.Ordinal) };
                        return true;
                    case "parts":
                        result = result with { Parts = Parts(member.Value, field) };
                        return true;
                    case "when":
                        result = result with { When = Objects(member.Value).ToDictionary(tag => tag.Name, tag => (IReadOnlyDictionary<string, FieldRules>)At($"when.{tag.Name}").Parts(tag.Value, field), StringComparer.Ordinal) };
                        return true;
                    default:
                        return false;
                }
            });
            return result;
        }

        private Dictionary<string, FieldRules> Parts(JsonElement value, FieldDefinition field)
        {
            var parts = new Dictionary<string, FieldRules>(StringComparer.Ordinal);
            foreach (var part in Objects(value))
            {
                // A record states its parts; a variant's text parts, such as a reason, are not listed.
                if (field.Part(part.Name) is null && field.Kind == MeasureKind.Record && field.Parts is not null)
                {
                    problems.Add($"{path}: '{field.Name}' has no part '{part.Name}'; it has {string.Join(", ", field.Parts.Select(candidate => candidate.Name))}.");
                    continue;
                }

                parts[part.Name] = At(part.Name).Field(part.Value, field.Part(part.Name) ?? new FieldDefinition(part.Name, MeasureKind.Text));
            }

            return parts;
        }

        private CheckRule? Check(JsonElement value, Severity severity, FieldDefinition field)
        {
            var rule = new CheckRule(severity);
            Members(value, member =>
            {
                switch (member.Name)
                {
                    case "above" or "below" when field.Numeric:
                        if (Bound(member.Value, field) is { } bound)
                        {
                            if (bound.Percent)
                            {
                                problems.Add($"{path}: a value on its own is not compared with a percentage.");
                            }

                            rule = member.Name == "above" ? rule with { Above = bound.Amount } : rule with { Below = bound.Amount };
                        }

                        return true;
                    case "age" when field.Kind == MeasureKind.Datetime:
                        rule = rule with { AgeAbove = Bound(Member(member.Value, "above"), field)?.Amount };
                        return true;
                    case "is" when field.Kind == MeasureKind.Enum:
                    case "tag" when field.Kind == MeasureKind.Variant:
                        rule = rule with { Is = [.. Items(member.Value).Select(item => item.ToString())] };
                        return true;
                    default:
                        return false;
                }
            });
            return rule;
        }

        private VersusRule Versus(JsonElement value, Severity severity, FieldDefinition field)
        {
            var changes = new List<ChangeRule>();
            var rule = new VersusRule(severity);
            Members(value, member =>
            {
                switch (member.Name)
                {
                    case "increase" or "decrease" or "worse" when field.Numeric || (field.Kind == MeasureKind.Datetime && member.Name != "worse"):
                        if (Bound(Member(member.Value, "above"), field) is { } above)
                        {
                            var and = Member(member.Value, "and") is { ValueKind: JsonValueKind.Object } second ? Bound(Member(second, "above"), field) : null;
                            changes.Add(new ChangeRule(member.Name switch { "increase" => Movement.Increase, "decrease" => Movement.Decrease, _ => Movement.Worse }, above, and));
                        }

                        return true;
                    case "transition" when field.Kind is MeasureKind.Variant or MeasureKind.Enum:
                        rule = rule with { Transitions = [.. Items(member.Value).Select(Transition)] };
                        return true;
                    case "changed" when !field.Numeric:
                        rule = rule with
                        {
                            Changed = true,
                            Except = member.Value.ValueKind == JsonValueKind.Object ? [.. Items(Member(member.Value, "except")).Select(Transition)] : [],
                        };
                        return true;
                    default:
                        return false;
                }
            });
            return rule with { Changes = changes };
        }

        private SeriesRule Series(JsonElement value, FieldDefinition field)
        {
            var levels = new List<VersusRule>();
            var rule = new SeriesRule(levels);
            if (!field.Numeric)
            {
                problems.Add($"{path}: '{field.Name}' is not a number, so it has no series.");
                return rule;
            }

            Members(value, member =>
            {
                switch (member.Name)
                {
                    case "window":
                        rule = rule with
                        {
                            Commits = Whole(Member(member.Value, "commits")),
                            MaxAge = Amount(Member(member.Value, "maxAge").ToString(), new FieldDefinition("maxAge", MeasureKind.Duration))?.Amount,
                        };
                        return true;
                    case "minPoints":
                        rule = rule with { MinPoints = Whole(member.Value) };
                        return true;
                    case "reference":
                        rule = rule with { Mean = member.Value.ToString() == "mean" };
                        return true;
                    case "detect":
                        rule = rule with { ChangePoint = member.Value.ToString() == "change-point" };
                        return true;
                    case "suggest":
                        rule = rule with { Suggest = double.TryParse(Member(member.Value, "factor").ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var factor) ? factor : null };
                        return true;
                    case "warn" or "needs-review":
                        levels.Add(At(member.Name).Versus(member.Value, Severity(member.Name) ?? Engine.Severity.Warn, field));
                        return true;
                    case "fail":
                        problems.Add($"{path}: a series rule can warn or ask for review; one run of a noisy value never fails.");
                        return true;
                    default:
                        return false;
                }
            });
            return rule;
        }

        private Bound? Bound(JsonElement value, FieldDefinition field)
        {
            var text = value.ValueKind == JsonValueKind.Undefined ? string.Empty : value.ToString();
            if (Amount(text, field) is { } bound)
            {
                return bound;
            }

            var example = field.Kind switch
            {
                MeasureKind.Bytes => "such as 10KiB or 5%",
                MeasureKind.Duration => "such as 200ms or 5%",
                MeasureKind.Datetime => "such as 7d",
                MeasureKind.Ratio => "such as 0.01",
                _ => "such as 10 or 5%",
            };
            problems.Add($"{path}: '{text}' is not an amount for '{field.Name}'; write one {example}.");
            return null;
        }

        private IEnumerable<(string Name, Severity Severity, JsonElement Value)> Levels(JsonElement value)
        {
            foreach (var level in Objects(value))
            {
                if (level.Name != "pass" && Severity(level.Name) is { } severity)
                {
                    yield return (level.Name, severity, level.Value);
                }
                else
                {
                    problems.Add($"{path}: '{level.Name}' is not a level; use warn, needs-review or fail.");
                }
            }
        }

        private Severity? Severity(JsonElement value)
        {
            var severity = Severity(value.ToString());
            if (severity is null)
            {
                problems.Add($"{path}: '{value}' is not a level; use pass, warn, needs-review or fail.");
            }

            return severity;
        }

        private static Severity? Severity(string text) => text switch
        {
            "pass" => Engine.Severity.Pass,
            "warn" => Engine.Severity.Warn,
            "needs-review" => Engine.Severity.NeedsReview,
            "fail" => Engine.Severity.Fail,
            _ => null,
        };

        private static Transition Transition(JsonElement value) => new(Member(value, "from").ToString(), Member(value, "to").ToString());

        private int? Whole(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= 1)
            {
                return number;
            }

            problems.Add($"{path}: '{value}' is not a whole number of at least 1.");
            return null;
        }

        private T Unknown<T>(string name, T result)
        {
            problems.Add($"{path}: '{name}' is not a rule here.");
            return result;
        }

        private void Members(JsonElement value, Func<JsonProperty, bool> read)
        {
            foreach (var member in Objects(value).Where(member => !read(member)))
            {
                problems.Add($"{path}: '{member.Name}' does not apply here.");
            }
        }

        private List<JsonProperty> Objects(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Object)
            {
                return [.. value.EnumerateObject()];
            }

            problems.Add($"{path}: a mapping belongs here, not '{value}'.");
            return [];
        }

        private static JsonElement Member(JsonElement value, string name) =>
            value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var member) ? member : default;

        private static JsonElement.ArrayEnumerator Items(JsonElement value) =>
            value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : default;

        private Reader At(string name) => new(problems, $"{path}.{name}");
    }
}

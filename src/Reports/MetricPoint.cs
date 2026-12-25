using System.Globalization;
using Diffra.Engine;
using Diffra.Protocol;

namespace Diffra.Reports;

/// <summary>One number a monitoring system can keep.</summary>
/// <param name="Value">An exact decimal, as text.</param>
public sealed record MetricPoint(string Name, IReadOnlyList<KeyValuePair<string, string>> Labels, string Value)
{
    public double Number => double.Parse(Value, CultureInfo.InvariantCulture);

    /// <summary>The attention level, the findings by status, and each dataset's totals.</summary>
    public static IReadOnlyList<MetricPoint> Of(DiffraResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var points = new List<MetricPoint> { new("diffra_attention", [], ((int)result.Attention).ToString(CultureInfo.InvariantCulture)) };
        foreach (var status in new[] { "fail", "needs-review", "warn", "inconclusive", "changed" })
        {
            points.Add(new("diffra_findings", [new("status", status)], result.Findings.Count(finding => finding.Status == status).ToString(CultureInfo.InvariantCulture)));
        }

        foreach (var dataset in result.Datasets)
        {
            foreach (var total in dataset.Totals.Where(total => ExactDecimal.TryParse(total.After ?? string.Empty, out _)))
            {
                var labels = new List<KeyValuePair<string, string>> { new("project", dataset.Project), new("dataset", dataset.Name), new("field", total.Field) };
                if (dataset.Dimensions.Count > 0)
                {
                    labels.Add(new("dimensions", string.Join(',', dataset.Dimensions.Select(pair => $"{pair.Key}={pair.Value}"))));
                }

                points.Add(new("diffra_total", labels, total.After!));
            }
        }

        return points;
    }
}

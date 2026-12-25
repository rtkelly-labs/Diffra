using System.Globalization;
using Diffra.Protocol;

namespace Diffra.Web.Parts;

/// <summary>The arithmetic of the pictures, apart from their markup.</summary>
public static class Plot
{
    public static double Number(string? text) => ExactDecimal.TryParse(text, out var value) ? value.ToDouble() : double.NaN;

    /// <summary>A coordinate as SVG has it, whatever the reader's language.</summary>
    public static string At(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Where a value is between the lowest and the highest, from 0 to 1. Equal values are in the middle.</summary>
    public static double Share(double value, double low, double high) => high > low ? (value - low) / (high - low) : 0.5;

    public static (double X, double Y) Point(IReadOnlyList<double> values, int index, double width, double height, double margin)
    {
        ArgumentNullException.ThrowIfNull(values);
        return (values.Count == 1 ? width / 2 : index * width / (values.Count - 1), height - margin - (Share(values[index], values.Min(), values.Max()) * (height - (2 * margin))));
    }

    public static string Path(IReadOnlyList<double> values, double width, double height, double margin)
    {
        ArgumentNullException.ThrowIfNull(values);
        return "M" + string.Join('L', Enumerable.Range(0, values.Count).Select(index => Point(values, index, width, height, margin)).Select(point => $"{At(point.X)} {At(point.Y)}"));
    }
}

/// <summary>One frame of a flame graph, with everything it calls.</summary>
public sealed class Frame(string name, Frame? parent)
{
    private readonly SortedDictionary<string, Frame> children = new(StringComparer.Ordinal);

    public string Name { get; } = name;

    public Frame? Parent { get; } = parent;

    public IReadOnlyCollection<Frame> Children => children.Values;

    public double Before { get; private set; }

    public double After { get; private set; }

    /// <summary>How deep the tree below goes, counting this frame.</summary>
    public int Depth => 1 + (children.Count == 0 ? 0 : children.Values.Max(child => child.Depth));

    /// <summary>
    /// Builds the tree from stacks written root first with <c>;</c> between frames. Each side becomes a share of its
    /// own samples, because two runs never take the same number.
    /// </summary>
    public static Frame Of(IReadOnlyDictionary<string, double>? before, IReadOnlyDictionary<string, double> after)
    {
        ArgumentNullException.ThrowIfNull(after);
        var root = new Frame("all", null);
        Add(before, (frame, share) => frame.Before += share);
        Add(after, (frame, share) => frame.After += share);
        return root;

        void Add(IReadOnlyDictionary<string, double>? stacks, Action<Frame, double> count)
        {
            var total = stacks?.Values.Sum() ?? 0;
            foreach (var (stack, samples) in total > 0 ? stacks! : new Dictionary<string, double>())
            {
                var frame = root;
                count(frame, samples / total);
                foreach (var name in stack.Split(';'))
                {
                    if (!frame.children.TryGetValue(name, out var next))
                    {
                        frame.children[name] = next = new Frame(name, frame);
                    }

                    frame = next;
                    count(frame, samples / total);
                }
            }
        }
    }

    /// <summary>
    /// Where each frame is drawn: its left edge and width as shares of this one's, and its row. Frames that only the
    /// commit before had have no width; the table lists them. Those too narrow to see are left out.
    /// </summary>
    public IReadOnlyList<(Frame Frame, double Left, double Width, int Row)> Layout(double narrowest = 0.001)
    {
        var placed = new List<(Frame, double, double, int)>();
        if (After > 0)
        {
            Place(this, 0, 0);
        }

        return placed;

        void Place(Frame frame, double left, int row)
        {
            var width = frame.After / After;
            if (width < narrowest)
            {
                return;
            }

            placed.Add((frame, left, width, row));
            foreach (var child in frame.Children)
            {
                Place(child, left, row + 1);
                left += child.After / After;
            }
        }
    }
}

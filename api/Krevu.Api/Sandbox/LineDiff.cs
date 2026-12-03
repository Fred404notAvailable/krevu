using System.Text;

namespace Krevu.Api.Sandbox;

/// <summary>Line counts and a unified diff between two versions of a text file (longest common subsequence).</summary>
public static class LineDiff
{
    /// <summary>Above this many lines on both sides the counts come from a cheaper set difference.</summary>
    private const int MaxLcs = 4000;

    public static bool IsBinary(byte[] data) => Array.IndexOf(data, (byte)0, 0, Math.Min(data.Length, 8000)) >= 0;

    public static string[] Lines(string? text) =>
        string.IsNullOrEmpty(text) ? [] : text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');

    public static (int Added, int Removed) Count(string? before, string? after)
    {
        var ops = Ops(Lines(before), Lines(after));
        return (ops.Count(o => o.Kind == '+'), ops.Count(o => o.Kind == '-'));
    }

    /// <summary>A unified diff with 3 lines of context, as `git diff` shows it.</summary>
    public static string Unified(string path, string? before, string? after)
    {
        var a = Lines(before);
        var b = Lines(after);
        var ops = Ops(a, b);
        var sb = new StringBuilder();
        sb.Append("--- ").Append(before is null ? "/dev/null" : "a/" + path).Append('\n');
        sb.Append("+++ ").Append(after is null ? "/dev/null" : "b/" + path).Append('\n');
        var i = 0;
        while (i < ops.Count)
        {
            if (ops[i].Kind == ' ') { i++; continue; }
            var start = Math.Max(0, i - 3);
            var end = i;
            // Extend the hunk while changes are within 6 lines of each other.
            while (end < ops.Count)
            {
                if (ops[end].Kind != ' ') { end++; continue; }
                var next = end;
                while (next < ops.Count && ops[next].Kind == ' ') next++;
                if (next < ops.Count && next - end <= 6) { end = next; continue; }
                end = Math.Min(ops.Count, end + 3);
                break;
            }
            var hunk = ops.GetRange(start, end - start);
            var aStart = hunk.FirstOrDefault(o => o.Kind != '+').A;
            var bStart = hunk.FirstOrDefault(o => o.Kind != '-').B;
            var aLen = hunk.Count(o => o.Kind != '+');
            var bLen = hunk.Count(o => o.Kind != '-');
            sb.Append($"@@ -{(aLen == 0 ? aStart : aStart + 1)},{aLen} +{(bLen == 0 ? bStart : bStart + 1)},{bLen} @@\n");
            foreach (var o in hunk) sb.Append(o.Kind).Append(o.Text).Append('\n');
            i = end;
        }
        return sb.ToString();
    }

    private readonly record struct Op(char Kind, string Text, int A, int B);

    private static List<Op> Ops(string[] a, string[] b)
    {
        var ops = new List<Op>();
        if ((long)a.Length * b.Length > (long)MaxLcs * MaxLcs)
        {
            // Too big for the table: count by multiset difference, which is exact for pure additions and removals.
            var left = a.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
            foreach (var (line, j) in b.Select((x, j) => (x, j)))
                if (left.TryGetValue(line, out var n) && n > 0) { left[line] = n - 1; ops.Add(new(' ', line, 0, j)); }
                else ops.Add(new('+', line, 0, j));
            foreach (var (line, n) in left) for (var k = 0; k < n; k++) ops.Add(new('-', line, 0, 0));
            return ops;
        }
        var lcs = new int[a.Length + 1, b.Length + 1];
        for (var x = a.Length - 1; x >= 0; x--)
            for (var y = b.Length - 1; y >= 0; y--)
                lcs[x, y] = a[x] == b[y] ? lcs[x + 1, y + 1] + 1 : Math.Max(lcs[x + 1, y], lcs[x, y + 1]);
        int i = 0, k2 = 0;
        while (i < a.Length && k2 < b.Length)
        {
            if (a[i] == b[k2]) { ops.Add(new(' ', a[i], i, k2)); i++; k2++; }
            else if (lcs[i + 1, k2] >= lcs[i, k2 + 1]) { ops.Add(new('-', a[i], i, k2)); i++; }
            else { ops.Add(new('+', b[k2], i, k2)); k2++; }
        }
        while (i < a.Length) { ops.Add(new('-', a[i], i, k2)); i++; }
        while (k2 < b.Length) { ops.Add(new('+', b[k2], i, k2)); k2++; }
        return ops;
    }
}

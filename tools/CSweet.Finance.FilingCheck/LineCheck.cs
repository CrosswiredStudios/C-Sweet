using System.Globalization;
using System.Xml;

namespace CSweet.Finance.FilingCheck;

internal static partial class Program
{
    // Each check is pinned by the suite digest. Only simple, single-valued
    // amount paths are supported. No expressions or external rule execution.
    private sealed record LineCheck(string Total, string[] Add, string[] Subtract, bool ShouldBalance);

    private static int CheckAmounts(Stream xml, string ns, LineCheck[] checks, int example, TextWriter output)
    {
        if (checks.Length > 64) throw new InvalidDataException();
        Dictionary<string, decimal?> amounts = new(StringComparer.Ordinal);
        foreach (var check in checks)
        {
            if (check == null || check.Add.Length == 0 || check.Add.Length + check.Subtract.Length > 32)
                throw new InvalidDataException();
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (string path in check.Add.Concat(check.Subtract).Append(check.Total))
            {
                if (path == null || path.Length > 512 || !seen.Add(path)) throw new InvalidDataException();
                var parts = path.Split('/');
                if (parts.Length > 16) throw new InvalidDataException();
                foreach (var part in parts) XmlConvert.VerifyNCName(part);
                amounts.TryAdd(path, null);
            }
        }

        // Read original text, never XSD defaults. Require one explicit leaf
        // per reference in the profile namespace, including every ancestor.
        xml.Position = 0;
        using var reader = XmlReader.Create(xml, Settings());
        string?[] parents = new string[17];
        parents[0] = "";
        string? pending = null;
        while (reader.Read())
        {
            if (pending != null)
            {
                if (reader.NodeType == XmlNodeType.EndElement && amounts[pending].HasValue) pending = null;
                else if (reader.NodeType == XmlNodeType.Text && !amounts[pending].HasValue)
                    amounts[pending] = ParseAmount(reader.Value);
                else throw new InvalidDataException();
                continue;
            }
            if (reader.NodeType != XmlNodeType.Element || reader.Depth is 0 or > 16) continue;
            int depth = reader.Depth;
            string? path = parents[depth] = reader.NamespaceURI == ns && parents[depth - 1] is string parent
                ? depth == 1 ? reader.LocalName : parent + "/" + reader.LocalName
                : null;
            if (path == null || !amounts.TryGetValue(path, out var previous)) continue;
            if (previous.HasValue || reader.IsEmptyElement) throw new InvalidDataException();
            pending = path;
        }
        if (amounts.Values.Any(n => n == null)) throw new InvalidDataException();
        decimal Value(string path) => amounts[path]!.Value;
        int errors = 0;
        for (int index = 0; index < checks.Length; index++)
        {
            var check = checks[index];
            bool balanced = Value(check.Total) == check.Add.Sum(Value) - check.Subtract.Sum(Value);
            if (balanced == check.ShouldBalance) continue;
            output.WriteLine($"Unexpected amount result for case {example}, comparison {index + 1}.");
            errors++;
        }
        return errors;
    }

    private static decimal ParseAmount(string text)
    {
        if (text.Length is < 1 or > 20 || !decimal.TryParse(text, NumberStyles.AllowDecimalPoint |
            NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out decimal value) ||
            !System.Text.RegularExpressions.Regex.IsMatch(text, @"\A-?[0-9]+(?:\.[0-9]{1,2})?\z")) throw new InvalidDataException();
        return value;
    }
}

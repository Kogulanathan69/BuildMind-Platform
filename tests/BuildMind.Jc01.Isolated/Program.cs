using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

const string profile = "jc01-geometry-experiment/1";

using var document = JsonDocument.Parse(File.ReadAllText(args.Single()));
foreach (var vector in document.RootElement.EnumerateArray())
{
    var lines = new List<string>
    {
        profile,
        CanonicalUuid(vector.GetProperty("frameId")),
        vector.GetProperty("source").GetString()!,
        vector.GetProperty("calculation").GetString()!,
        string.Join(",", vector.GetProperty("anchor").EnumerateArray().Select(number =>
            Grid(number).ToString(CultureInfo.InvariantCulture))),
        CanonicalRing(vector.GetProperty("exterior"), exterior: true)
    };
    lines.AddRange(vector.GetProperty("holes").EnumerateArray()
        .Select(ring => CanonicalRing(ring, exterior: false))
        .Order(StringComparer.Ordinal));
    var bytes = Encoding.ASCII.GetBytes(string.Join("\n", lines) + "\n");
    Console.WriteLine($"{Convert.ToBase64String(bytes)} {Convert.ToHexStringLower(SHA256.HashData(bytes))}");
}

static string CanonicalUuid(JsonElement value) => Guid.ParseExact(value.GetString()!, "D").ToString("D");

static long Grid(JsonElement value)
{
    var number = decimal.Parse(value.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture);
    return checked((long)Math.Round(number * 1000, MidpointRounding.ToEven));
}

static string CanonicalRing(JsonElement ring, bool exterior)
{
    var rows = ring.EnumerateArray()
        .Select(row => (Point: (X: Grid(row[0]), Y: Grid(row[1])),
            Id: exterior ? CanonicalUuid(row[2]) : string.Empty)).ToArray();
    if (rows.Length < 3 || rows.Select(row => row.Point).Distinct().Count() != rows.Length)
        throw new FormatException("Collapsed quantized ring.");

    var area = BigInteger.Zero;
    for (var index = 0; index < rows.Length; index++)
    {
        var (x, y) = rows[index].Point;
        var (nextX, nextY) = rows[(index + 1) % rows.Length].Point;
        area += (BigInteger)x * nextY - (BigInteger)y * nextX;
    }
    if (area.IsZero)
        throw new FormatException("Zero quantized area.");

    if ((area.Sign > 0) != exterior)
    {
        Array.Reverse(rows);
        var closingId = rows[0].Id;
        for (var index = 0; index < rows.Length - 1; index++)
            rows[index].Id = rows[index + 1].Id;
        rows[^1].Id = closingId;
    }

    var first = Array.FindIndex(rows, row => row.Point == rows.MinBy(other => other.Point).Point);
    return string.Join(";", rows.Skip(first).Concat(rows.Take(first)).Select(row =>
    {
        var coords = FormattableString.Invariant($"{row.Point.X},{row.Point.Y}");
        return exterior ? $"{coords},{row.Id}" : coords;
    }));
}

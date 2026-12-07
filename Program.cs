using System.Text.Json;
try
{
    if (args is ["--help"] or ["-h"])
    {
        Console.WriteLine("Usage: SaveMigrationAudit MANIFEST [--strict-edges]");
        return 0;
    }
    if (args is not [_] and not [_, "--strict-edges"] || args[0].StartsWith("-"))
        throw new FormatException("expected MANIFEST [--strict-edges]; see --help");
    var report = Audit(Read(args[0]), args.Length == 2);
    Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true
    }));
    return report.Passed ? 0 : 1;
}
catch (Exception e) when (e is JsonException or FormatException or IOException or
    UnauthorizedAccessException or ArgumentException)
{
    Console.Error.WriteLine($"error: {e.Message}");
    return 2;
}

static Manifest Read(string path)
{
    const int limit = 2 * 1024 * 1024;
    using var stream = File.OpenRead(path);
    var bytes = new byte[limit + 1];
    var size = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
    if (size > limit) throw new FormatException("manifest exceeds 2 MiB");
    int offset = size >= 3 && bytes.AsSpan(0, 3).SequenceEqual(new byte[] { 239, 187, 191 }) ? 3 : 0;
    using var json = JsonDocument.Parse(bytes.AsMemory(offset, size - offset));
    var root = Fields(json.RootElement, "manifest", "current", "supported", "edges");
    int current = Version(root["current"]);
    var supported = Array(root["supported"], "supported").Select(Version).ToArray();
    if (supported.Length == 0 || supported.Length > 128)
        throw new FormatException("supported must list between 1 and 128 versions");
    if (supported.Distinct().Count() != supported.Length || supported.Any(v => v > current))
        throw new FormatException("supported must contain distinct versions no greater than current");
    var edges = new HashSet<Edge>();
    var versions = new HashSet<int>(supported) { current };
    foreach (var data in Array(root["edges"], "edges"))
    {
        var fields = Fields(data, "edge", "from", "to");
        var edge = new Edge(Version(fields["from"]), Version(fields["to"]));
        if (edge.From >= edge.To || edge.To > current)
            throw new FormatException($"edge {edge.From} -> {edge.To} must ascend and not exceed current");
        if (!edges.Add(edge)) throw new FormatException($"duplicate edge {edge.From} -> {edge.To}");
        versions.Add(edge.From);
        versions.Add(edge.To);
        if (edges.Count > 20000 || versions.Count > 4096)
            throw new FormatException("manifest exceeds 20,000 edges or 4,096 distinct versions");
    }
    return new(current, supported.Order().ToArray(), edges.OrderBy(e => e.From).ThenBy(e => e.To).ToArray(),
        versions.OrderDescending().ToArray());
}

static Dictionary<string, JsonElement> Fields(JsonElement value, string label, params string[] names)
{
    if (value.ValueKind != JsonValueKind.Object) throw new FormatException($"{label} must be an object");
    var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
    foreach (var p in value.EnumerateObject())
        if (!names.Contains(p.Name, StringComparer.Ordinal) || !fields.TryAdd(p.Name, p.Value))
            throw new FormatException($"{label} has an unknown or repeated property '{p.Name}'");
    if (fields.Count != names.Length) throw new FormatException($"{label} requires {string.Join(", ", names)}");
    return fields;
}
static JsonElement.ArrayEnumerator Array(JsonElement value, string label) =>
    value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : throw new FormatException($"{label} must be an array");
static int Version(JsonElement value) =>
    value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) && n >= 0 ? n :
        throw new FormatException("versions must be integers between 0 and 2147483647");

static Report Audit(Manifest manifest, bool strictEdges)
{
    var outgoing = manifest.Edges.ToLookup(e => e.From, e => e.To);
    var paths = new Dictionary<int, List<Witness>>();
    foreach (var from in manifest.DescendingVersions)
    {
        var candidates = new List<Witness>(2);
        paths.Add(from, candidates);
        if (from == manifest.Current) candidates.Add(new(from, null));
        foreach (var to in outgoing[from])
        {
            foreach (var suffix in paths[to])
            {
                if (candidates.Count == 2) break;
                candidates.Add(new(from, suffix));
            }
            if (candidates.Count == 2) break;
        }
    }
    var reached = new HashSet<int>(manifest.Supported);
    var pending = new Queue<int>(manifest.Supported);
    while (pending.TryDequeue(out int from))
        foreach (var to in outgoing[from])
            if (reached.Add(to)) pending.Enqueue(to);

    var routes = manifest.Supported.Select(v => new Route(v, paths[v].Count switch
    {
        0 => "missing", 1 => "unique", _ => "ambiguous"
    }, paths[v].Select(w => w.Materialize()).ToArray())).ToArray();
    var deadEnds = manifest.Edges.Where(e => reached.Contains(e.From) && paths[e.To].Count == 0).ToArray();
    var unused = manifest.Edges.Where(e => !reached.Contains(e.From)).ToArray();
    bool pass = routes.All(r => r.Status == "unique") && (!strictEdges || deadEnds.Length + unused.Length == 0);
    return new(manifest.Current, pass, routes, deadEnds, unused);
}

sealed record Edge(int From, int To);
sealed record Manifest(int Current, int[] Supported, Edge[] Edges, int[] DescendingVersions);
sealed record Route(int Start, string Status, int[][] Witnesses);
sealed record Report(int Current, bool Passed, Route[] Routes, Edge[] DeadEndEdges, Edge[] UnusedEdges);
sealed record Witness(int Version, Witness? Next)
{
    public int[] Materialize()
    {
        var route = new List<int>();
        for (Witness? w = this; w is not null; w = w.Next) route.Add(w.Version);
        return route.ToArray();
    }
}

namespace XsltMcpServer;

/// <summary>
/// A single entry from the XSLT spec reference collection.
/// </summary>
public sealed class SpecEntry
{
    public string Name { get; init; } = "";
    public string Category { get; init; } = "";
    public string Since { get; init; } = "";
    public string SpecUrl { get; init; } = "";
    public string FilePath { get; init; } = "";
    public string Content { get; init; } = "";  // full markdown including frontmatter
    public string Body { get; init; } = "";      // markdown without frontmatter
}

/// <summary>
/// In-memory index of all XSLT spec Markdown files, supporting lookup by name,
/// category, and full-text search.
/// </summary>
public sealed class SpecIndex
{
    private readonly Dictionary<string, SpecEntry> _byName = new(StringComparer.OrdinalIgnoreCase);
    // Names are unique only within a category: the examples reuse the instruction names
    // (xsl:iterate is both an instruction page and an example), so a lookup by name alone
    // returned whichever was loaded last.
    private readonly Dictionary<(string Category, string Name), SpecEntry> _byCategoryAndName = new(CategoryNameComparer.Instance);
    private readonly Dictionary<string, List<SpecEntry>> _byCategory = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SpecEntry> _all = [];

    /// <summary>
    /// Loads all Markdown files from <paramref name="specDir"/> and its subdirectories,
    /// parsing YAML frontmatter for metadata.
    /// </summary>
    public static SpecIndex Load(string specDir)
    {
        var index = new SpecIndex();
        var dir = new DirectoryInfo(specDir);
        if (!dir.Exists)
            return index;

        foreach (var file in dir.EnumerateFiles("*.md", SearchOption.AllDirectories))
        {
            var content = File.ReadAllText(file.FullName);
            var entry = ParseEntry(content, file.FullName);
            if (entry == null)
                continue;

            index.Add(entry);
        }

        return index;
    }

    private void Add(SpecEntry entry)
    {
        _all.Add(entry);

        // A reference page wins a plain name lookup over an example of the same name.
        if (!string.IsNullOrEmpty(entry.Name)
            && (!_byName.TryGetValue(entry.Name, out var existing)
                || string.Equals(existing.Category, "example", StringComparison.OrdinalIgnoreCase)))
            _byName[entry.Name] = entry;

        if (!string.IsNullOrEmpty(entry.Category))
        {
            if (!string.IsNullOrEmpty(entry.Name))
                _byCategoryAndName[(entry.Category, entry.Name)] = entry;
            if (!_byCategory.TryGetValue(entry.Category, out var list))
            {
                list = [];
                _byCategory[entry.Category] = list;
            }
            list.Add(entry);
        }
    }

    /// <summary>
    /// Looks up a spec entry by its <c>name</c> frontmatter field (case-insensitive, exact).
    /// When several categories use the name, a reference page is preferred over an example.
    /// </summary>
    public SpecEntry? Lookup(string name) => _byName.GetValueOrDefault(name);

    /// <summary>
    /// Looks up a spec entry by category and exact name (both case-insensitive).
    /// </summary>
    public SpecEntry? Lookup(string category, string name) =>
        _byCategoryAndName.GetValueOrDefault((category, name));

    private sealed class CategoryNameComparer : IEqualityComparer<(string Category, string Name)>
    {
        public static readonly CategoryNameComparer Instance = new();

        public bool Equals((string Category, string Name) x, (string Category, string Name) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Category, y.Category)
            && StringComparer.OrdinalIgnoreCase.Equals(x.Name, y.Name);

        public int GetHashCode((string Category, string Name) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Category),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
    }

    /// <summary>
    /// Returns all entries matching the given category.
    /// </summary>
    public IReadOnlyList<SpecEntry> GetByCategory(string category) =>
        _byCategory.GetValueOrDefault(category, []);

    /// <summary>
    /// Full-text search across entry names and body content. Returns entries where
    /// all query terms appear (case-insensitive).
    /// </summary>
    public IReadOnlyList<SpecEntry> Search(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var results = new List<(SpecEntry Entry, int Score)>();

        foreach (var entry in _all)
        {
            var searchable = $"{entry.Name} {entry.Body}";
            var allMatch = true;
            var score = 0;

            foreach (var term in terms)
            {
                if (!searchable.Contains(term, StringComparison.OrdinalIgnoreCase))
                {
                    allMatch = false;
                    break;
                }

                // Boost score for name matches
                if (entry.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
                    score += 10;
                else
                    score += 1;
            }

            if (allMatch)
                results.Add((entry, score));
        }

        return results
            .OrderByDescending(r => r.Score)
            .Select(r => r.Entry)
            .ToList();
    }

    /// <summary>
    /// Returns all loaded spec entries.
    /// </summary>
    public IReadOnlyList<SpecEntry> GetAll() => _all;

    private static readonly Lazy<SpecIndex> EmbeddedIndex = new(() => LoadFromAssembly(typeof(SpecIndex).Assembly));

    /// <summary>The corpus embedded in this assembly, loaded once.</summary>
    public static SpecIndex Embedded => EmbeddedIndex.Value;

    /// <summary>
    /// Loads spec entries from embedded assembly resources.
    /// </summary>
    public static SpecIndex LoadFromAssembly(System.Reflection.Assembly assembly)
    {
        var index = new SpecIndex();

        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            if (!resourceName.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                continue;

            using var stream = assembly.GetManifestResourceStream(resourceName)!;
            using var reader = new StreamReader(stream);
            var content = reader.ReadToEnd();
            var entry = ParseEntry(content, resourceName);
            if (entry != null)
                index.Add(entry);
        }

        return index;
    }

    /// <summary>
    /// Parses a Markdown file with YAML frontmatter into a <see cref="SpecEntry"/>.
    /// </summary>
    private static SpecEntry? ParseEntry(string content, string filePath)
    {
        var name = "";
        var category = "";
        var since = "";
        var specUrl = "";
        var body = content;

        // Parse YAML frontmatter between --- delimiters
        if (content.StartsWith("---", StringComparison.Ordinal))
        {
            var endIndex = content.IndexOf("\n---", 3, StringComparison.Ordinal);
            if (endIndex > 0)
            {
                var yaml = content[3..endIndex].Trim();
                // Body starts after the closing ---
                var bodyStart = endIndex + 4; // skip \n---
                if (bodyStart < content.Length && content[bodyStart] == '\n')
                    bodyStart++;
                body = bodyStart < content.Length ? content[bodyStart..].TrimStart() : "";

                foreach (var line in yaml.Split('\n'))
                {
                    var colonIdx = line.IndexOf(':', StringComparison.Ordinal);
                    if (colonIdx <= 0)
                        continue;

                    var key = line[..colonIdx].Trim();
                    var value = line[(colonIdx + 1)..].Trim().Trim('"');

                    switch (key)
                    {
                        case "name":
                            name = value;
                            break;
                        case "category":
                            category = value;
                            break;
                        case "since":
                            since = value;
                            break;
                        case "spec_url":
                            specUrl = value;
                            break;
                    }
                }
            }
        }

        return new SpecEntry
        {
            Name = name,
            Category = category,
            Since = since,
            SpecUrl = specUrl,
            FilePath = filePath,
            Content = content,
            Body = body
        };
    }
}

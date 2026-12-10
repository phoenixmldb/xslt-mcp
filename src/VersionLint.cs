using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace XsltMcpServer;

/// <summary>A feature newer than the declared XSLT version, and where it is used.</summary>
/// <param name="Feature">What was found, for example "xsl:iterate" or "map constructor map{...}".</param>
/// <param name="AddedIn">Where it was added, for example "XSLT 3.0" or "XPath 3.1 / XSLT 3.0".</param>
/// <param name="AddedInXslt">The XSLT version that first has it ("3.0").</param>
/// <param name="DeclaredVersion">The version in force where it was found.</param>
/// <param name="Line">The line of the first use, when known.</param>
/// <param name="Column">The column of the first use, when known.</param>
public sealed record VersionFinding(string Feature, string AddedIn, string AddedInXslt, string DeclaredVersion, int? Line, int? Column)
{
    public string Message => $"{Feature} is not in XSLT {DeclaredVersion} (added in {AddedIn})";
}

/// <summary>The outcome of a version check.</summary>
/// <param name="DeclaredVersion">The version checked against; null when none was declared.</param>
/// <param name="Source">"parameter" or "stylesheet"; null when no version was declared.</param>
/// <param name="Findings">The newer features, one per feature, at their first use.</param>
public sealed record VersionLintResult(string? DeclaredVersion, string? Source, IReadOnlyList<VersionFinding> Findings)
{
    public static readonly VersionLintResult None = new(null, null, []);
}

/// <summary>
/// Finds features that a stylesheet uses but its declared XSLT version does not have.
/// </summary>
/// <remarks>
/// <para>This is a lint, not part of the engine. XSLT 3.0 §3.9 says a processor runs a
/// stylesheet with a lower version under current rules (backwards-compatible behaviour), so the
/// engine does not refuse a version="1.0" stylesheet that uses xsl:iterate. The validate tool
/// reports such a stylesheet as wrong; the run tools run it and warn.</para>
/// <para>The declared version is the explicit <c>version</c> parameter, else the stylesheet's
/// root <c>version</c> (<c>xsl:version</c> on a simplified stylesheet). Without an explicit
/// parameter, a nested <c>[xsl:]version</c> attribute changes the version for its subtree, as in
/// XSLT. With an explicit parameter, the whole stylesheet is checked against it.</para>
/// <para>Rules, each marked with the spec version that added the feature:
/// <list type="bullet">
/// <item>XSLT-namespace elements, by local name, against the corpus <c>since</c> (plus a small
/// table for elements the corpus has no page for).</item>
/// <item>Attributes added in a version (<see cref="AttributeRules"/>), and shadow attributes.</item>
/// <item>Function calls in XPath attributes, attribute value templates and text value templates,
/// by expanded QName against the corpus.</item>
/// <item>XPath syntax markers (<see cref="SyntaxRules"/>).</item>
/// </list></para>
/// <para>Not reported: elements and attributes under forwards-compatible processing (a version
/// other than 1.0, 2.0, 3.0 or 4.0, such as DocBook's version="1.1"); anything in an element that
/// has an xsl:fallback child (its xsl:fallback is checked); and anything guarded by
/// element-available() or function-available() in an xsl:if / xsl:when test or a use-when.</para>
/// <para>Limits of the scan. Expressions are scanned with patterns, not parsed: string literals
/// and comments are removed first, but an element named like a keyword (a step called
/// <c>if</c> followed by "(") or an occurrence indicator directly followed by a name
/// (<c>xs:string?and</c>) can be read as syntax. The square array constructor is found only at
/// the start of an expression or after "(", "," or "{". Range expressions (<c>to</c>) and
/// operator mapping of general comparisons are not detected. Functions the corpus has no page for
/// are not checked. Attribute value templates are scanned in every attribute of a literal result
/// element and in XSLT attributes that contain "{".</para>
/// </remarks>
public static class VersionLint
{
    internal const string XslNamespace = "http://www.w3.org/1999/XSL/Transform";

    private static readonly Dictionary<string, string> FunctionNamespaces = new(StringComparer.Ordinal)
    {
        ["http://www.w3.org/2005/xpath-functions"] = "fn",
        ["http://www.w3.org/2005/xpath-functions/map"] = "map",
        ["http://www.w3.org/2005/xpath-functions/array"] = "array",
        ["http://www.w3.org/2005/xpath-functions/math"] = "math",
    };

    /// <summary>
    /// XSLT elements the corpus has no page for, with the XSLT version that added them.
    /// </summary>
    internal static readonly Dictionary<string, string> ExtraElements = new(StringComparer.Ordinal)
    {
        ["attribute-set"] = "1.0",      // XSLT 1.0 §7.1.4
        ["transform"] = "1.0",          // XSLT 1.0 §2.2
        ["character-map"] = "2.0",      // XSLT 2.0 §20.1
        ["output-character"] = "2.0",   // XSLT 2.0 §20.1
        ["accept"] = "3.0",             // XSLT 3.0 §3.5.3.3
        ["array"] = "4.0",              // XSLT 4.0 working draft
        ["array-member"] = "4.0",       // XSLT 4.0 working draft
        ["switch"] = "4.0",             // XSLT 4.0 working draft
        ["item-type"] = "4.0",          // XSLT 4.0 working draft
    };

    /// <summary>
    /// Attributes added after XSLT 1.0. Key: "element/attribute" for one XSLT element, or
    /// "*/attribute" for any XSLT element. Value: the XSLT version that added it.
    /// </summary>
    internal static readonly Dictionary<string, string> AttributeRules = new(StringComparer.Ordinal)
    {
        // XSLT 2.0
        ["*/as"] = "2.0",                           // §9.3 typed variables, §10.1 template result type
        ["*/xpath-default-namespace"] = "2.0",      // §5.2
        ["*/default-collation"] = "2.0",            // §3.6.1
        ["*/use-when"] = "2.0",                     // §3.12
        ["*/validation"] = "2.0",                   // §19.2
        ["*/type"] = "2.0",                         // §19.2
        ["*/use-character-maps"] = "2.0",           // §20.1
        ["*/tunnel"] = "2.0",                       // §10.1.2
        ["*/default-validation"] = "2.0",           // §3.6
        ["*/input-type-annotations"] = "2.0",       // §4.3
        ["param/required"] = "2.0",                 // §9.2
        ["value-of/separator"] = "2.0",             // §11.4.2
        ["attribute/separator"] = "2.0",            // §11.3
        ["attribute/select"] = "2.0",               // §11.3
        ["comment/select"] = "2.0",                 // §11.7
        ["processing-instruction/select"] = "2.0",  // §11.6
        ["message/select"] = "2.0",                 // §17
        ["number/select"] = "2.0",                  // §12
        ["number/ordinal"] = "2.0",                 // §12.3
        ["copy/copy-namespaces"] = "2.0",           // §11.9.1
        ["copy-of/copy-namespaces"] = "2.0",        // §11.9.2
        ["copy/inherit-namespaces"] = "2.0",        // §11.9.1
        ["element/inherit-namespaces"] = "2.0",     // §11.2
        ["sort/collation"] = "2.0",                 // §13.1.3
        ["sort/stable"] = "2.0",                    // §13.1
        ["key/collation"] = "2.0",                  // §16.3.1
        ["output/undeclare-prefixes"] = "2.0",      // §20
        ["output/include-content-type"] = "2.0",
        ["output/escape-uri-attributes"] = "2.0",
        ["output/normalization-form"] = "2.0",
        ["output/byte-order-mark"] = "2.0",
        // XSLT 3.0
        ["*/expand-text"] = "3.0",                  // §5.6.2 text value templates
        ["*/default-mode"] = "3.0",                 // §3.7.2
        ["*/streamable"] = "3.0",                   // §6.6.1, §18
        ["*/visibility"] = "3.0",                   // §3.5.3
        ["for-each-group/composite"] = "3.0",       // §14.1
        ["key/composite"] = "3.0",                  // §20.2.1
        ["function/cache"] = "3.0",                 // §10.3.10
        ["function/new-each-time"] = "3.0",         // §10.3.10
        ["function/streamability"] = "3.0",         // §10.3.9
        ["variable/static"] = "3.0",                // §9.7
        ["param/static"] = "3.0",                   // §9.7
        ["number/start-at"] = "3.0",                // §12
        ["copy/select"] = "3.0",                    // §11.9.1
        ["output/parameter-document"] = "3.0",      // §26
        ["output/build-tree"] = "3.0",
        ["output/html-version"] = "3.0",
        ["output/item-separator"] = "3.0",
        ["output/json-node-output-method"] = "3.0",
        ["output/allow-duplicate-names"] = "3.0",
        ["result-document/parameter-document"] = "3.0",
        ["result-document/build-tree"] = "3.0",
        ["result-document/html-version"] = "3.0",
        ["result-document/item-separator"] = "3.0",
        ["result-document/json-node-output-method"] = "3.0",
        ["result-document/allow-duplicate-names"] = "3.0",
    };

    /// <summary>XSLT-namespace attributes on literal result elements added after XSLT 1.0.</summary>
    internal static readonly Dictionary<string, string> LiteralResultAttributeRules = new(StringComparer.Ordinal)
    {
        ["use-when"] = "2.0",
        ["xpath-default-namespace"] = "2.0",
        ["default-collation"] = "2.0",
        ["type"] = "2.0",
        ["validation"] = "2.0",
        ["inherit-namespaces"] = "2.0",
        ["expand-text"] = "3.0",
        ["default-mode"] = "3.0",
    };

    /// <summary>Attributes of XSLT elements that hold an XPath expression or a pattern.</summary>
    private static readonly HashSet<string> ExpressionAttributes = new(StringComparer.Ordinal)
    {
        "select", "test", "use", "group-by", "group-adjacent", "value", "xpath", "context-item",
        "with-params", "namespace-context", "match", "count", "from", "group-starting-with",
        "group-ending-with", "initial-value", "for-each-item", "for-each-source",
    };

    /// <summary>
    /// XPath syntax markers. Each: a description, the XPath version that added it, the XSLT
    /// version that first has it, and the pattern (run on an expression with its string
    /// literals and comments removed).
    /// </summary>
    internal static readonly (string Feature, string XPath, string Xslt, Regex Pattern)[] SyntaxRules =
    [
        ("if expression", "2.0", "2.0", new Regex(@"(?<![\w\-.:$@/])if\s*\(", RegexOptions.CultureInvariant)),
        ("for expression", "2.0", "2.0", new Regex(@"(?<![\w\-.:$@/])for\s+\$", RegexOptions.CultureInvariant)),
        ("quantified expression (some/every)", "2.0", "2.0", new Regex(@"(?<![\w\-.:$@/])(?:some|every)\s+\$", RegexOptions.CultureInvariant)),
        ("instance of", "2.0", "2.0", new Regex(@"(?<![\w\-.:$@/])instance\s+of(?![\w\-.])", RegexOptions.CultureInvariant)),
        ("cast as / castable as", "2.0", "2.0", new Regex(@"(?<![\w\-.:$@/])cast(?:able)?\s+as(?![\w\-.])", RegexOptions.CultureInvariant)),
        ("treat as", "2.0", "2.0", new Regex(@"(?<![\w\-.:$@/])treat\s+as(?![\w\-.])", RegexOptions.CultureInvariant)),
        ("value or node comparison (eq, ne, lt, le, gt, ge, is, <<, >>)", "2.0", "2.0",
            new Regex(@"(?:\s(?:eq|ne|lt|le|gt|ge|is)\s)|<<|>>", RegexOptions.CultureInvariant)),
        ("intersect / except / idiv", "2.0", "2.0", new Regex(@"\s(?:intersect|except|idiv)\s", RegexOptions.CultureInvariant)),
        ("simple map operator !", "3.0", "3.0", new Regex(@"!(?!=)", RegexOptions.CultureInvariant)),
        ("string concatenation operator ||", "3.0", "3.0", new Regex(@"\|\|", RegexOptions.CultureInvariant)),
        ("let expression", "3.0", "3.0", new Regex(@"(?<![\w\-.:$@/])let\s+\$", RegexOptions.CultureInvariant)),
        ("inline function expression", "3.0", "3.0", new Regex(@"(?<![\w\-.:$@/])function\s*\(", RegexOptions.CultureInvariant)),
        ("named function reference (name#arity)", "3.0", "3.0", new Regex(@"[\w\-.)]#\d", RegexOptions.CultureInvariant)),
        ("arrow operator =>", "3.1", "3.0", new Regex(@"=>", RegexOptions.CultureInvariant)),
        ("map constructor map{...}", "3.1", "3.0", new Regex(@"(?<![\w\-.:$@/])map\s*\{", RegexOptions.CultureInvariant)),
        ("curly array constructor array{...}", "3.1", "3.0", new Regex(@"(?<![\w\-.:$@/])array\s*\{", RegexOptions.CultureInvariant)),
        ("square array constructor [...]", "3.1", "3.0", new Regex(@"(?:^|[(,{])\s*\[", RegexOptions.CultureInvariant)),
        ("lookup operator ?", "3.1", "3.0", new Regex(@"\?(?=[\w*(])", RegexOptions.CultureInvariant)),
    ];

    private static readonly Regex FunctionCall = new(
        @"(?<![\w\-.:$@#])(?:(?<p>[A-Za-z_][\w\-.]*):)?(?<l>[A-Za-z_][\w\-.]*)\s*\(",
        RegexOptions.CultureInvariant);

    /// <summary>Names followed by "(" that are not function calls.</summary>
    private static readonly HashSet<string> NotFunctions = new(StringComparer.Ordinal)
    {
        "node", "text", "comment", "processing-instruction", "element", "attribute", "document-node",
        "schema-element", "schema-attribute", "item", "empty-sequence", "function", "map", "array",
        "namespace-node", "if", "switch", "typeswitch", "record", "enum",
    };

    /// <summary>
    /// The declared version of a stylesheet: the explicit parameter, else the root
    /// <c>version</c> (or <c>xsl:version</c> on a simplified stylesheet), else null.
    /// </summary>
    public static (string? Version, string? Source) DeclaredVersion(XDocument doc, string? requested)
    {
        if (requested is not null && XsltVersions.TryNormalize(requested, out var v))
            return (v, "parameter");
        var root = doc.Root;
        if (root is null)
            return (null, null);
        var attr = root.Name.NamespaceName == XslNamespace
            ? root.Attribute("version")
            : root.Attribute(XName.Get("version", XslNamespace));
        var fromAttr = XsltVersions.FromAttribute(attr?.Value);
        return fromAttr is null ? (null, null) : (fromAttr, "stylesheet");
    }

    /// <summary>
    /// Checks a stylesheet. Returns <see cref="VersionLintResult.None"/> when it is not
    /// well-formed (the engine reports that) or declares no version.
    /// </summary>
    /// <param name="stylesheet">The stylesheet text.</param>
    /// <param name="requestedVersion">A version already normalized with
    /// <see cref="XsltVersions.TryNormalize"/>, or null.</param>
    /// <param name="index">The corpus that gives each instruction and function its version.</param>
    public static VersionLintResult CheckStylesheet(string stylesheet, string? requestedVersion, SpecIndex index)
    {
        XDocument doc;
        try
        {
            doc = XDocument.Parse(stylesheet, LoadOptions.SetLineInfo);
        }
        catch (XmlException)
        {
            return VersionLintResult.None;
        }

        var (declared, source) = DeclaredVersion(doc, requestedVersion);
        if (declared is null || doc.Root is null)
            return VersionLintResult.None;

        var findings = new List<VersionFinding>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var fixedVersion = source == "parameter";
        var rootVersion = doc.Root.Name.NamespaceName == XslNamespace
            ? doc.Root.Attribute("version")?.Value
            : doc.Root.Attribute(XName.Get("version", XslNamespace))?.Value;
        Walk(doc.Root, declared, fixedVersion, expandText: false,
            forwardsCompatible: !fixedVersion && XsltVersions.IsForwardsCompatible(rootVersion),
            guarded: false, index, findings, seen);
        return new VersionLintResult(declared, source, findings);
    }

    /// <summary>Checks one XPath expression against a version (for xpath_evaluate).</summary>
    public static VersionLintResult CheckXPath(string xpath, string version, SpecIndex index)
    {
        var findings = new List<VersionFinding>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // The standard prefixes, as an XSLT processor or an XPath host predeclares them.
        var scope = new XElement("scope",
            new XAttribute(XNamespace.Xmlns + "fn", "http://www.w3.org/2005/xpath-functions"),
            new XAttribute(XNamespace.Xmlns + "map", "http://www.w3.org/2005/xpath-functions/map"),
            new XAttribute(XNamespace.Xmlns + "array", "http://www.w3.org/2005/xpath-functions/array"),
            new XAttribute(XNamespace.Xmlns + "math", "http://www.w3.org/2005/xpath-functions/math"));
        CheckExpression(xpath, scope, version, null, index, findings, seen);
        return new VersionLintResult(version, "parameter", findings);
    }

    private static void Walk(XElement element, string version, bool fixedVersion, bool expandText,
        bool forwardsCompatible, bool guarded,
        SpecIndex index, List<VersionFinding> allFindings, HashSet<string> allSeen)
    {
        var isXsl = element.Name.NamespaceName == XslNamespace;

        // A nested [xsl:]version sets the version for its subtree (XSLT 3.0 §3.9). A version
        // that is not 1.0, 2.0, 3.0 or 4.0 (DocBook's version="1.1") asks for forwards-compatible
        // processing: elements and attributes the version does not have are then not errors.
        if (!fixedVersion)
        {
            var local = isXsl ? element.Attribute("version") : element.Attribute(XName.Get("version", XslNamespace));
            if (XsltVersions.FromAttribute(local?.Value) is { } nested)
            {
                version = nested;
                forwardsCompatible = XsltVersions.IsForwardsCompatible(local!.Value);
            }
        }

        // Guarded code is not an error either: an element with an xsl:fallback child, and the
        // content of an xsl:if / xsl:when test or the element of a use-when that asks
        // element-available() or function-available(). Inside xsl:fallback the outer guard holds.
        var availabilityGuard = HasAvailabilityGuard(element, isXsl);
        var guardedSelf = guarded || availabilityGuard
            || element.Elements(XName.Get("fallback", XslNamespace)).Any();
        var fallbackGuard = guarded || availabilityGuard;
        var findings = guardedSelf ? [] : allFindings;
        var seen = guardedSelf ? [] : allSeen;
        // Elements and attributes: not reported in forwards-compatible mode.
        var structFindings = forwardsCompatible ? [] : findings;
        var structSeen = forwardsCompatible ? [] : seen;

        var expandAttr = isXsl ? element.Attribute("expand-text") : element.Attribute(XName.Get("expand-text", XslNamespace));
        if (expandAttr is not null)
            expandText = expandAttr.Value.Trim() is "yes" or "true" or "1";

        if (isXsl)
        {
            var localName = element.Name.LocalName;
            var entry = index.Lookup("instruction", "xsl:" + localName);
            string? since = entry is not null ? XsltVersions.ToXslt(entry.Since) : ExtraElements.GetValueOrDefault(localName);
            if (since is not null && XsltVersions.Compare(since, version) > 0)
                Add(structFindings, structSeen, "xsl:" + localName, $"XSLT {since}", since, version, element);

            foreach (var attr in element.Attributes())
            {
                if (attr.IsNamespaceDeclaration || attr.Name.NamespaceName.Length != 0)
                    continue;
                var name = attr.Name.LocalName;
                if (name.StartsWith('_'))
                {
                    if (XsltVersions.Compare("3.0", version) > 0)
                        Add(structFindings, structSeen, $"shadow attribute {name} on xsl:{localName}", "XSLT 3.0", "3.0", version, attr);
                    if (attr.Value.Contains('{', StringComparison.Ordinal))
                        CheckAvt(attr.Value, element, version, attr, index, findings, seen);
                    continue;
                }
                var rule = AttributeRules.GetValueOrDefault(localName + "/" + name)
                    ?? AttributeRules.GetValueOrDefault("*/" + name);
                if (rule is not null && XsltVersions.Compare(rule, version) > 0)
                    Add(structFindings, structSeen, $"@{name} on xsl:{localName}", $"XSLT {rule}", rule, version, attr);

                if (ExpressionAttributes.Contains(name))
                    CheckExpression(attr.Value, element, version, attr, index, findings, seen);
                else if (name != "as" && attr.Value.Contains('{', StringComparison.Ordinal))
                    CheckAvt(attr.Value, element, version, attr, index, findings, seen);
            }
        }
        else
        {
            foreach (var attr in element.Attributes())
            {
                if (attr.IsNamespaceDeclaration)
                    continue;
                if (attr.Name.NamespaceName == XslNamespace)
                {
                    var name = attr.Name.LocalName;
                    var rule = name.StartsWith('_') ? "3.0" : LiteralResultAttributeRules.GetValueOrDefault(name);
                    if (rule is not null && XsltVersions.Compare(rule, version) > 0)
                        Add(structFindings, structSeen, name.StartsWith('_') ? $"shadow attribute xsl:{name}" : $"@xsl:{name} on a literal result element",
                            $"XSLT {rule}", rule, version, attr);
                    continue;
                }
                if (attr.Value.Contains('{', StringComparison.Ordinal))
                    CheckAvt(attr.Value, element, version, attr, index, findings, seen);
            }
        }

        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XElement child:
                    var isFallback = child.Name == XName.Get("fallback", XslNamespace);
                    Walk(child, version, fixedVersion, expandText, forwardsCompatible,
                        isFallback ? fallbackGuard : guardedSelf, index, allFindings, allSeen);
                    break;
                case XText text when expandText && text.Value.Contains('{', StringComparison.Ordinal):
                    CheckAvt(text.Value, element, version, text, index, findings, seen);
                    break;
            }
        }
    }

    private static bool HasAvailabilityGuard(XElement element, bool isXsl)
    {
        static bool Asks(string? expr) => expr is not null
            && (expr.Contains("element-available", StringComparison.Ordinal)
                || expr.Contains("function-available", StringComparison.Ordinal));

        var useWhen = isXsl ? element.Attribute("use-when") : element.Attribute(XName.Get("use-when", XslNamespace));
        if (Asks(useWhen?.Value))
            return true;
        return isXsl && element.Name.LocalName is "if" or "when" && Asks(element.Attribute("test")?.Value);
    }

    /// <summary>Checks the expressions inside an attribute or text value template.</summary>
    private static void CheckAvt(string value, XElement scope, string version, XObject at,
        SpecIndex index, List<VersionFinding> findings, HashSet<string> seen)
    {
        foreach (var expr in AvtExpressions(value))
            CheckExpression(expr, scope, version, at, index, findings, seen);
    }

    /// <summary>The expressions between unescaped braces in a value template.</summary>
    internal static IEnumerable<string> AvtExpressions(string value)
    {
        var i = 0;
        while (i < value.Length)
        {
            var c = value[i];
            if (c == '{' && i + 1 < value.Length && value[i + 1] == '{') { i += 2; continue; }
            if (c == '}' && i + 1 < value.Length && value[i + 1] == '}') { i += 2; continue; }
            if (c != '{') { i++; continue; }

            var start = ++i;
            var depth = 1;
            char quote = '\0';
            while (i < value.Length && depth > 0)
            {
                var d = value[i];
                if (quote != '\0') { if (d == quote) quote = '\0'; }
                else if (d is '"' or '\'') quote = d;
                else if (d == '{') depth++;
                else if (d == '}') depth--;
                i++;
            }
            if (depth == 0)
                yield return value[start..(i - 1)];
        }
    }

    private static void CheckExpression(string expression, XElement scope, string version, XObject? at,
        SpecIndex index, List<VersionFinding> findings, HashSet<string> seen)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return;

        var hadComment = expression.Contains("(:", StringComparison.Ordinal);
        var text = StripLiteralsAndComments(expression);

        if (hadComment && XsltVersions.Compare("2.0", version) > 0)
            Add(findings, seen, "XPath comment (: ... :)", "XPath 2.0 / XSLT 2.0", "2.0", version, at);

        foreach (var (feature, xpath, xslt, pattern) in SyntaxRules)
        {
            if (XsltVersions.Compare(xslt, version) > 0 && pattern.IsMatch(text))
                Add(findings, seen, feature, $"XPath {xpath} / XSLT {xslt}", xslt, version, at);
        }

        foreach (Match m in FunctionCall.Matches(text))
        {
            var prefix = m.Groups["p"].Success ? m.Groups["p"].Value : null;
            var local = m.Groups["l"].Value;
            if (prefix is null && NotFunctions.Contains(local))
                continue;

            string? ns = prefix is null
                ? "http://www.w3.org/2005/xpath-functions"
                : scope.GetNamespaceOfPrefix(prefix)?.NamespaceName;
            if (ns is null || !FunctionNamespaces.TryGetValue(ns, out var corpusPrefix))
                continue;

            var entry = index.Lookup("function", corpusPrefix + ":" + local);
            if (entry is null || !XsltVersions.IsNewerThan(entry, version))
                continue;
            Add(findings, seen, entry.Name + "()", XsltVersions.SinceLabel(entry)!,
                XsltVersions.ToXslt(entry.Since)!, version, at);
        }
    }

    /// <summary>
    /// The expression with string literals emptied (quotes kept) and comments removed, so
    /// patterns do not match inside them.
    /// </summary>
    internal static string StripLiteralsAndComments(string expression)
    {
        var sb = new StringBuilder(expression.Length);
        var i = 0;
        while (i < expression.Length)
        {
            var c = expression[i];
            if (c is '"' or '\'')
            {
                sb.Append(c).Append(c);
                i++;
                while (i < expression.Length)
                {
                    if (expression[i] == c)
                    {
                        if (i + 1 < expression.Length && expression[i + 1] == c) { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                continue;
            }
            if (c == '(' && i + 1 < expression.Length && expression[i + 1] == ':')
            {
                var depth = 1;
                i += 2;
                while (i < expression.Length && depth > 0)
                {
                    if (expression[i] == '(' && i + 1 < expression.Length && expression[i + 1] == ':') { depth++; i += 2; }
                    else if (expression[i] == ':' && i + 1 < expression.Length && expression[i + 1] == ')') { depth--; i += 2; }
                    else i++;
                }
                sb.Append(' ');
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private static void Add(List<VersionFinding> findings, HashSet<string> seen, string feature, string addedIn,
        string addedInXslt, string declared, XObject? at)
    {
        // One finding per feature: the first place it is used.
        if (!seen.Add(feature + "|" + declared))
            return;
        var li = at as IXmlLineInfo;
        findings.Add(new VersionFinding(feature, addedIn, addedInXslt, declared,
            li?.HasLineInfo() == true ? li.LineNumber : null,
            li?.HasLineInfo() == true ? li.LinePosition : null));
    }
}

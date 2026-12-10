# xslt-mcp

An MCP server for XSLT — spec reference lookup, stylesheet validation, and XSLT/XPath execution powered by the [PhoenixmlDb](https://github.com/phoenixmldb) engine.

<!-- mcp-name: io.github.phoenixmldb/xslt-mcp -->

## Install

### Option 1: Self-contained binary (no .NET required)

Download the latest release for your platform from [GitHub Releases](https://github.com/phoenixmldb/xslt-mcp/releases):

| Platform | Download |
|----------|----------|
| Linux x64 | `xslt-mcp-linux-x64` |
| Linux ARM64 | `xslt-mcp-linux-arm64` |
| macOS x64 | `xslt-mcp-osx-x64` |
| macOS ARM64 | `xslt-mcp-osx-arm64` |
| Windows x64 | `xslt-mcp-win-x64.exe` |

```bash
# Linux/macOS
chmod +x xslt-mcp-linux-x64
./xslt-mcp-linux-x64
```

### Option 2: .NET tool (requires .NET 10 SDK)

```bash
dotnet tool install -g xslt-mcp
```

## Configure

Add to your MCP client configuration:

**Claude Code** (`.mcp.json`):
```json
{
  "mcpServers": {
    "xslt": {
      "command": "xslt-mcp"
    }
  }
}
```

**Claude Desktop** (`claude_desktop_config.json`):
```json
{
  "mcpServers": {
    "xslt": {
      "command": "xslt-mcp",
      "args": []
    }
  }
}
```

### Streamable HTTP

The server speaks MCP over stdio by default. `--http` serves Streamable HTTP instead:

```bash
xslt-mcp --http                                   # http://127.0.0.1:3002/
xslt-mcp --http --urls http://127.0.0.1:9000      # another loopback port
xslt-mcp --http --urls http://0.0.0.0:3002 --allowed-host mcp.example.net
                                                  # all interfaces: explicit --urls, and the
                                                  # names clients use, with --allowed-host
```

One endpoint serves both protocol eras. A client on the 2026-07-28 revision (`server/discover`,
per-request metadata) is served statelessly and gets no `Mcp-Session-Id`. A client that starts
with `initialize` gets a session, as before. The server listens on loopback unless `--urls`
names another address; `ASPNETCORE_URLS` and appsettings cannot widen it.

The server checks `Host` and `Origin` on every request, against DNS rebinding. The allowed hosts
are `localhost`, `127.0.0.1`, `[::1]`, the host names written in `--urls`, and each
`--allowed-host`. A wildcard address in `--urls` (`0.0.0.0`, `[::]`, `*`, `+`) adds no name, so a
server on all interfaces answers only to the names it was given.

- `Host` must name an allowed host.
- A request without `Origin` (a non-browser client) is accepted. With one, the `Origin` must be
  exactly the request's scheme, an allowed host, and this server's port. A page served from
  another port of the same machine is refused.
- Anything else gets `403 Forbidden`.

On a non-loopback address the server prints a warning to stderr at start.

**Claude Code** (`.mcp.json`), HTTP:
```json
{
  "mcpServers": {
    "xslt": { "type": "http", "url": "http://127.0.0.1:3002/" }
  }
}
```

### Options

| Option | Effect |
|--------|--------|
| `--http` | Serve Streamable HTTP instead of stdio. |
| `--urls <url[;url]>` | HTTP listen addresses. Default `http://127.0.0.1:3002`. A non-loopback address must be given here. |
| `--allowed-host <name>` | A host name HTTP requests may use, besides loopback and the hosts in `--urls` (repeatable). Needed for remote use. |
| `--allow-root <dir>` | Let the run tools read files below `<dir>` (repeatable). |
| `--allow-network` | Let the run tools read over `http` and `https`. |
| `--timeout <seconds>` | Time limit for each run, compile and validate call. Default 30. |
| `--corpus <dir>` | Load the spec corpus from `<dir>` instead of the embedded copy. `--spec-path` and the `XSLT_SPEC_PATH` environment variable do the same. |
| `--version` | Print the server and engine versions. |
| `--help` | Print the options. |

An unknown option is ignored with a line on stderr (`xslt-mcp: unknown option <option> ignored`).
A bad value for a known option, such as `--timeout x`, stops the server with exit code 2.

## Access by the run tools

`xslt_transform`, `xslt_apply`, `xslt_test` and `xpath_evaluate` read nothing outside their
inputs by default. A stylesheet cannot read a file or a URL with `document()`, `doc()`,
`xsl:source-document`, `unparsed-text()`, `unparsed-text-lines()`, `collection()`, or include
or import one with `xsl:include`, `xsl:import`, `xsl:use-package` or a schema import by location.
`xslt_compile` and `xslt_validate` use the same rules for the modules they load.

- Pass secondary documents and included modules in the `documents` argument, a JSON object of
  name → content: `{"lookup.xml": "<lookup/>", "common.xsl": "<xsl:stylesheet …/>"}`. Relative
  names in the stylesheet resolve to these entries. They are always readable.
- Start the server with `--allow-root <dir>` to allow file reads and imports below a directory
  (symbolic links are resolved before the check), and with `--allow-network` to allow `http` and
  `https`. With either option on, these tools report `openWorldHint: true`.
- No run writes files: `xsl:result-document` to a file location is refused in every configuration.

A refused read is an error result with the engine's own code (`XTSE0165`, `FODC0002`,
`FOUT1170` …), or `XMCP0007` when the policy refuses before the engine reports it. When the
resource policy is what refused the read, the message also names these options. The same rules
cover serialization parameter documents (`xsl:output/@parameter-document`,
`xsl:result-document/@parameter-document`).

Every run stops after `--timeout` seconds (error `XMCP0004`) and stops when the client cancels
the request. The engine cannot stop the static part of a compile (`use-when`, static parameters)
once it has started, so a compile that times out runs on to its end. The server runs at most one
compile per processor at a time: a runaway compile holds its slot until it ends. Up to four
callers per slot wait for a slot within their own timeout; a caller that gets none, and any
caller beyond that queue, gets `XMCP0008` ("server busy: all compile slots are in use; try
again") at once.

Errors are always results, never a failed tool call. An error the stylesheet raises keeps its
code: `fn:error` gives its QName (`Q{urn:x}E1`, or the bare name for a standard code), and
`xsl:message terminate="yes"` gives `XTMM9000` or its `error-code`. An unexpected failure is
`XMCP0009`. The access hint is added only when the resource policy refused a read in that call,
never because of the text of a message.

## XSLT versions

XSLT 3.0 says a processor runs a stylesheet with a lower `version` under current rules, so the
engine runs a `version="1.0"` stylesheet that uses `xsl:iterate`. The server adds a version check
on top of the engine:

- The declared version is the `version` argument (`"1.0"`, `"2.0"`, `"3.0"` or `"4.0"`), else the
  stylesheet's root `version` attribute (`xsl:version` on a simplified stylesheet). Without the
  argument, a nested `[xsl:]version` attribute sets the version for its subtree.
- A `version` other than 1.0, 2.0, 3.0 or 4.0 (DocBook's `version="1.1"`, for example) asks for
  forwards-compatible processing: elements and attributes that the version does not have are
  not reported.
- Guarded code is not reported: an element with an `xsl:fallback` child (the fallback is
  checked), and code under an `xsl:if` / `xsl:when` test or a `use-when` that calls
  `element-available()` or `function-available()`.
- `xslt_validate` rejects a stylesheet that uses a feature newer than its declared version. Each
  finding is error `XMCP0005`, for example `xsl:iterate is not in XSLT 1.0 (added in XSLT 3.0)`.
- `xslt_transform`, `xslt_apply` and `xslt_test` still run such a stylesheet and return the
  findings in `warnings`.
- `xpath_evaluate` checks the expression against the requested version, runs it as XPath 3.1 in
  an XSLT 3.0 stylesheet, and says so in `warnings`.
- With `version`, the lookup tools answer `<name> is not in XSLT <v> (added in <since>)` for a
  newer entry, and the list, search and example tools leave newer entries out. Every lookup
  starts with the version that added the entry.

The check looks at XSLT elements, attributes added in later versions (such as `@as`,
`@expand-text`, `@streamable`) and shadow attributes, function calls in XPath expressions,
attribute value templates and text value templates (by expanded name, against the corpus), and
XPath syntax (`if`, `for`, `some`/`every`, `instance of`, value comparisons for 2.0; `!`, `||`,
`let`, inline functions for 3.0; `=>`, maps, arrays and `?` lookups for 3.1). Expressions are
scanned with patterns, not parsed, so a step named like a keyword can be read as syntax, and
range expressions (`to`) are not detected.

## Tools

Every tool carries MCP annotations (title, read-only, destructive, idempotent, open-world).
`tools/list` is sorted by name. For 2026-07-28 clients, `tools/list`, `prompts/list`,
`resources/list`, `resources/templates/list` and `resources/read` results carry a one-hour
public cache lifetime: the corpus and the tool set do not change while the server runs.

Compile handles belong to the server process, not to a session. The cache keeps the 256 most
recently compiled stylesheets and removes the oldest first. An expired or unknown handle makes
`xslt_apply` fail with the tool error `unknown or expired handle; call xslt_compile again`.

### Spec Reference
| Tool | Description |
|------|-------------|
| `xslt_lookup_instruction` | Look up any XSLT instruction — attributes, content model, examples |
| `xslt_lookup_function` | Look up XPath/XSLT functions — signature, parameters, return type |
| `xslt_lookup_output_method` | Look up output methods (xml, html, json, text, etc.) |
| `xslt_lookup_error_code` | Look up error codes with descriptions and fix suggestions |
| `xslt_search` | Full-text search across all spec entries |
| `xslt_list_instructions` | List all XSLT instructions |
| `xslt_list_functions` | List all functions by category |
| `xslt_compare_versions` | Report which spec version introduced an instruction or function |
| `xslt_find_examples` | Find curated working examples by topic (xsl:merge, streaming, fn:transform, …) |

### Execution
| Tool | Description |
|------|-------------|
| `xslt_transform` | Run an XSLT transformation — returns structured JSON with errors and source locations |
| `xslt_validate` | Compile a stylesheet without executing and check it against its declared XSLT version — returns structured JSON errors |
| `xpath_evaluate` | Evaluate an XPath expression against XML — returns structured JSON |
| `xslt_explain_error` | Explain an error code with causes and fixes |
| `xslt_compile` | Compile a stylesheet once and get a SHA256 handle for reuse |
| `xslt_apply` | Apply a compiled handle to source XML — skips re-compilation; parameters apply to the one call |
| `xslt_test` | Assertion runner — apply a stylesheet and compare output to expected XML |

### Spec-Aware Analysis
| Tool | Description |
|------|-------------|
| `xslt_explain_streamability` | Analyze each `xsl:mode` and `xsl:template` for streamability |
| `xslt_suggest_fix` | Given an error code, return a spec-grounded actionable suggestion |
| `server_capabilities` | Report engine version, spec coverage, and the complete tool list |

### Utilities
| Tool | Description |
|------|-------------|
| `xml_validate_schema` | Validate XML against an XSD schema |
| `xml_format` | Pretty-print XML |

## How It Works

The MCP server is built from two things: **spec reference files** and the **PhoenixmlDb XSLT engine**.

### Spec Files

The `spec/` directory contains Markdown files with YAML frontmatter covering XSLT 3.0/4.0, XPath 3.1, and Functions & Operators. Each file documents one instruction, function, error code, or concept:

```
spec/
  instructions/     # 74 files — xsl:template, xsl:for-each-group, xsl:stream, ...
  xpath/
    functions/      # 160+ files — fn:tokenize, map:merge, math:sqrt, ...
    axes/           # 13 files — child, descendant, following-sibling, ...
  concepts/         # 15 files — streaming-rules, patterns, serialization, ...
  error-codes/      # 23 files — XTSE0010, XTDE0640, FODC0002, ...
  output-methods/   # 7 files — xml, html, json, text, xhtml, csv, adaptive
```

Every file has this structure:

```markdown
---
name: xsl:for-each-group
category: instruction
since: "2.0"
spec_url: https://www.w3.org/TR/xslt-30/#for-each-group
---

# xsl:for-each-group

Groups items in a sequence and processes each group.

## Attributes
...
```

At startup, the server loads all Markdown files, parses the YAML frontmatter, and builds an in-memory index. The lookup tools search this index by name, category, or full-text keywords. The content is returned directly to the AI agent as Markdown.

### Execution Engine

The execution tools (`xslt_transform`, `xslt_validate`, `xpath_evaluate`) delegate to the [PhoenixmlDb.Xslt](https://www.nuget.org/packages/PhoenixmlDb.Xslt) engine — a .NET implementation of XSLT 3.0/4.0. This means the MCP server can not only look up how a feature *should* work, but also run it and show you the actual output.

### Embedded Resources

The spec files are embedded as assembly resources, and the server always uses that copy unless a
corpus directory is named explicitly. For local development:

```bash
xslt-mcp --corpus /path/to/spec
# or
XSLT_SPEC_PATH=/path/to/spec xslt-mcp
```

## Spec Coverage and Contributing

The spec reference files were AI-generated from the W3C XSLT 3.0, XPath 3.1, and Functions & Operators specifications. They are interpretive summaries derived from the published standards — useful as reference for AI agents, but not a verbatim reproduction of the spec text. Every entry includes a `spec_url` linking to the authoritative W3C source.

**We're actively filling gaps and improving accuracy.** The initial release was generated from an LLM's training data without systematically checking against the spec's table of contents, which means coverage skewed toward frequently-discussed features and missed advanced/niche areas. We've since audited against the full spec and filled the major gaps (streaming, merge, accumulators, 100+ functions), but there's always room to improve.

### Areas where we'd welcome help

- **Streaming rules** — The streamability categories (grounded, striding, climbing, etc.) are complex. Our `streaming-rules.md` covers the fundamentals but the full spec has nuances we may have simplified.
- **Output serialization parameters** — The interaction between `xsl:output`, `xsl:result-document`, and character maps across all output methods has many edge cases.
- **Schema-aware processing** — Type annotations, `xsl:import-schema`, and validation interactions are lightly covered.
- **Error code completeness** — The XSLT 3.0 spec defines 100+ error codes. We have 23. Each one matters when you're debugging.
- **XSLT 4.0 additions** — xsl:map, xsl:map-entry, and other 4.0 features need coverage as the spec stabilizes.

### How to contribute

1. Fork this repo
2. Add or edit files in `spec/` — follow the existing YAML frontmatter + Markdown format
3. Submit a PR

`since` is the version that added the entry: the XPath / F&O version for functions and axes
(`"3.1"` for `map:get`), and the XSLT version for everything else. The version check uses it, so
check it against the W3C change lists. The only requirements are: the `name`, `category`, and `since` frontmatter fields must be present, and the content should be accurate to the W3C spec. If you're unsure about a detail, include a note and link to the relevant spec section — an incomplete-but-honest entry is better than a confident-but-wrong one.

## License

Apache-2.0

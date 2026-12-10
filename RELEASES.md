# xslt-mcp release notes

## 3.3.2

A server-only release on the 3.3.0 engines (PhoenixmlDb.Xslt 3.3.0). MCP SDK 2.4.1.

There was no 3.3.1 release of xslt-mcp. 3.3.2 includes everything listed under 3.3.1 below.

- Listed in the MCP Registry as `io.github.phoenixmldb/xslt-mcp`; NuGet MCP server package type.
  The package carries the registry entry at `.mcp/server.json`, so NuGet.org shows it as an MCP
  server, with a client configuration that starts it with `dnx xslt-mcp`.

## 3.3.1 (not released; included in 3.3.2)

A server-only release on the 3.3.0 engines (PhoenixmlDb.Xslt 3.3.0). MCP SDK 2.4.1.

### Changes you can see

- **File and network reads are off by default.** `xslt_transform`, `xslt_apply`, `xslt_test`
  and `xpath_evaluate` read no files and no URLs: `document()`, `doc()`, `xsl:source-document`,
  `unparsed-text*()`, `collection()`, and `xsl:include`, `xsl:import`, `xsl:use-package` or
  schema imports by location are refused, and so are serialization parameter documents
  (`xsl:output` and `xsl:result-document` `parameter-document`). `xslt_compile`, `xslt_validate` and
  `xslt_explain_streamability` load modules under the same rules. Start the server with
  `--allow-root <dir>` (repeatable) to allow files below a directory, and with
  `--allow-network` to allow http and https. Content passed in `documents` is always readable,
  and can also hold modules for `xsl:include` and `xsl:import`. A refused read is an error
  with the engine's own code (such as `XTSE0165`, `FODC0002`, `FOUT1170`), or `XMCP0007`; when
  the resource policy refused it, the message names these options. `xsl:result-document` never writes a file.
- **Time limit.** Each run, compile and validate call stops after `--timeout` seconds (default
  30) with error `XMCP0004`, and stops when the client cancels the request. At most one compile
  per processor runs at a time; a compile whose static part (`use-when`, static parameters)
  runs past the timeout keeps its slot until it ends. A call that gets no slot, or finds the
  waiting queue (four callers per slot) full, gets `XMCP0008` "server busy".
- **Errors are results.** Every tool returns errors as results. `fn:error` keeps its QName as
  the code (`Q{urn:x}E1`), `xsl:message terminate="yes"` gives `XTMM9000` or its `error-code`,
  and an unexpected failure is `XMCP0009`.
- **`xslt_apply` parameters apply to that call only.** A parameter set in one call is not
  in effect in the next call with the same handle.
- **Compile handles** belong to the server process, not to a session. The cache keeps 256
  stylesheets and removes the oldest first. An unknown or expired handle is a tool error
  (`isError`): "unknown or expired handle; call xslt_compile again".
- **`xml_validate_schema` does not load external schemas.** `xs:include` and `xs:import`
  locations are not fetched, and DTDs in the instance document are refused. Put everything in
  the one schema text.
- **`xpath_evaluate` escapes the expression fully.** `<`, `&` and quotes in an expression are
  passed to the engine as written, so an expression with `<` or `&` works.
- **New `warnings` field.** Run results can carry `warnings`, a list in the same shape as
  `errors` (code, message, line, column). The run itself succeeded.
- **Version checks in `xslt_validate`.** A stylesheet that uses a feature newer than its
  declared XSLT version (the `version` argument, else its `version` attribute) is reported
  invalid with error `XMCP0005`, for example `xsl:iterate is not in XSLT 1.0 (added in XSLT
  3.0)`. Forwards-compatible stylesheets (a version other than 1.0, 2.0, 3.0 or 4.0, such as
  `version="1.1"`) and code guarded by `xsl:fallback`, `element-available()` or
  `function-available()` are not reported. The run tools still run such a stylesheet and put the findings in `warnings`.
  `xpath_evaluate` with `version` checks the expression against that version and warns
  (`XMCP0012`) that it runs as XPath 3.1. A `version` value other than 1.0, 2.0, 3.0 or 4.0 is
  error `XMCP0006`.
- **Versions in lookups.** Every lookup starts with the version that added the entry. With
  `version`, a newer entry is reported as not in that version, and the list, search and example
  tools leave newer entries out. `xslt_compare_versions` adds `sinceXslt`.
- **Exact lookups.** Lookups match the exact name in the right category first: an instruction
  lookup returns the instruction page even when an example has the same name. `xslt_explain_error` labels a
  partial match "Fuzzy match".
- **HTTP mode.** `--http` serves MCP over Streamable HTTP on `http://127.0.0.1:3002`; a
  non-loopback address must be given with `--urls`, and the names remote clients use with
  `--allowed-host`. One endpoint serves 2026-07-28 clients without sessions and `initialize`
  clients with sessions. A request whose `Host` is not loopback, a host from `--urls` or an
  `--allowed-host`, or whose `Origin` is not exactly such a host at this server's scheme and
  port, gets 403. A wildcard address adds no names. stdio stays the default.
- **Protocol details.** `tools/list` is sorted by name. For 2026-07-28 clients, list results and
  `resources/read` carry a one-hour public cache lifetime. Every tool has annotations (title,
  read-only, destructive, idempotent, open-world); the run, compile and validate tools report
  open-world when an `--allow-*` option is on.
- **Spec corpus.** The server uses its embedded corpus unless `--corpus <dir>` (or
  `--spec-path`, or `XSLT_SPEC_PATH`) names a directory; Markdown files near the binary are not
  read. Corrected versions: `fn:true`, `fn:false` and `fn:format-number` are 1.0, `fn:doc` is
  2.0, `fn:apply` is 3.1. The `xsl:stream` page says it is the draft name for
  `xsl:source-document`.
- **Command line.** `--help` prints the options. An unknown option is ignored, with the line
  `xslt-mcp: unknown option <option> ignored` on stderr, so existing client configurations keep
  working. A bad value for a known option (for example `--timeout x`) stops the server with exit
  code 2 and the usage text.

## 1.5.0 - 2026-08-30

### The bundled engine is current

Brings the embedded XSLT engine to 1.6.12. The previous pin was 1.6.4, itself a recent resync
after the server had drifted a long way behind. Among what 1.6.12 adds over 1.6.4:

- Deferred global-variable initialization, so a stylesheet that imports a module declaring a
  context-dependent global no longer fails before doing any work
- The `xslt` tool no longer blocks on standard input when invoked with a named template
- Typed-template copy and construction fixes reported from the field

No changes to the server's own tools, transport, or output shapes. If you were using 1.4.0, the
interface is identical and only the engine underneath moved.

### The server now says which engine it carries

`xslt-mcp --version` reports both the server version and the bundled engine, and the same line
goes to stderr on every startup, which is where an MCP client keeps its logs:

    [xslt-mcp] 1.5.0, bundling PhoenixmlDb.Xslt 1.6.12

A version identifies the package, not what it carries. This server spent months behind the
engine with nothing anywhere saying so, and the same gap once had someone inferring a stale
engine from a repro that kept failing against a version that supposedly contained the fix.

We are deliberately not putting the two packages in lockstep. That would oblige a release of this
server on every engine patch, and it would make this version number meaningless for the server's
own interface. Reporting what is bundled gives the same visibility without either cost.

### Why it drifted, and what changes

Nothing forced a look. The engine repo released, and this repo had no reason to notice. The pin
is now checked against every engine release automatically, with a build and a test run, so a gap
shows up immediately rather than after months.

## 1.4.0 — 2026-05-23

Major release combining four shippable phases of work. Consumers upgrading from 1.0.1 will see all of these features at once.

### Structured execution returns (was Phase A)
- All execution tools now return JSON `TransformResult` envelopes instead of plain strings.
- Shape: `{ ok, value?, outputMethod?, elapsedMs?, errors? }` with errors carrying `{ code, message, line, column, sourceSnippet }`.
- Runtime exception handling narrowed to `XsltException`, `XQueryParseException`, `XmlException` — no more silently swallowed OOM/cancellation.
- Affected tools: `xslt_transform`, `xslt_validate`, `xpath_evaluate`.
- Fix: invalid XPath in `xpath_evaluate` previously leaked `XQueryParseException` because the engine uses the XQuery parser internally; now produces a structured error.

### Compile handles, parameters, multi-input (was Phase B)
- New `xslt_compile` returns a SHA256-keyed handle for a compiled stylesheet.
- New `xslt_apply` applies a handle to source XML, skipping re-compilation. Each Apply call is serialized per-handle via a `SemaphoreSlim` to prevent racing on cached transformer state.
- `xslt_transform` and `xslt_apply` accept a JSON `parameters` arg to bind `xsl:param` declarations: strings as `xs:string`, numbers as `xs:double`, booleans as `xs:boolean`.
- `xslt_transform` and `xslt_apply` accept a JSON `documents` arg mapping URIs → XML so `doc()`/`document()` calls resolve to in-memory XML without filesystem access. Both relative and absolute URIs work — the engine sets a synthetic base URI (`http://xslt-mcp.internal/`) at load time.
- Error codes: `XMCP0001` for unknown handle, `XMCP0002` for invalid parameters JSON, `XMCP0003` for invalid documents JSON.

### Spec-aware tooling (was Phase C)
- `xslt_explain_streamability` — analyzes each `xsl:mode` and `xsl:template` and reports streamability with reasons. Uses the engine's XTSE3430 detection (conservative — does not implement full XSLT 3.0 §19 posture/sweep analysis); false negatives are possible. Use as early warning, not final validation.
- `xslt_compare_versions` — for any instruction or function, returns when the spec introduced it.
- `xslt_find_examples` — returns curated working examples by topic. Ships with 8 hand-authored examples: streaming-mode, xsl:merge, xsl:fork, xsl:accumulator, xsl:iterate, xsl:package, fn:transform, xsl:evaluate.
- `xslt_suggest_fix` — given an error code, returns a spec-grounded actionable suggestion. Top-10 rules cover XTSE0010, XTSE0090, XTSE0265, XTSE0530, XTSE0610, XTSE3430, XTDE0030, XTDE0040, XTDE1280, XTTE0505.
- `xslt_test` — assertion runner. Apply a stylesheet to source and compare the output to an expected XML document via `XDocument.DeepEquals` (canonical, whitespace-insensitive); returns pass/fail with a diff.

### MCP discoverability (was Phase D)
- `server_capabilities` — reports engine type and version, spec coverage stats, feature flags, and the complete tool list. Call once at session start to know what you can rely on. Verified at build time to match the assembly's registered tools.
- 4 MCP prompts: `xslt-write-streaming-transform`, `xslt-migrate-2-to-3`, `xslt-debug-transform`, `xslt-write-test` — surfaced as slash commands in MCP clients.
- MCP resources: browse the spec corpus via `xslt://index` and `xslt://instructions/{name}` URIs without explicit tool calls.

### Notes / known limitations
- `xslt_explain_streamability` does N+1 stylesheet compiles per call (one full load + one per template). For a 50-template stylesheet expect a multi-second response.
- `xslt_compile`'s handle cache is process-lifetime with no eviction. Acceptable for the single-user MCP server model.

## 1.0.1 — earlier

Bumps PhoenixmlDb.Xslt 1.1.0.10 → 1.3.21. Picks up 20+ versions of engine fixes including streaming xsl:merge runtime, streaming xsl:fork, full source-location coverage for LSP, Phase 2.5 perf, Martin Honnen bug fixes (fn:transform raw delivery / cross-store nodes / source-location URI / streamable identity / load-xquery-module HTTPS), and the JSON serializer conformance work picked up via the XQuery dependency. No MCP API changes.

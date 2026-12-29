namespace KanbanTasker.Api.Mcp.Consent;

internal static class McpPageTheme
{
    // Keep these standalone, nonce-protected pages usable independent of the optional React bundle.
    internal const string Brand = """
        <div class="brand">Kanban Tasker</div>
        """;

    internal const string Styles = """
        :root {
          color-scheme: light dark; font: 16px/1.5 "Segoe UI", system-ui, sans-serif;
          --page: #f5f7fb; --panel: #fff; --soft: #eff3f9; --line: #d7e0ec; --ink: #1b2940;
          --muted: #52627a; --accent: #245dcc; --good: #146348; --good-bg: #e2f4ea; --danger: #a32637;
        }
        @media (prefers-color-scheme: dark) {
          :root { --page: #16191f; --panel: #24282e; --soft: #2c313a; --line: #454d5b; --ink: #e8eef8;
            --muted: #b2bdce; --accent: #a6c7ff; --good: #a2e5c9; --good-bg: #233e36; --danger: #ffb5bc; }
        }
        * { box-sizing: border-box; }
        body { margin: 0; background: var(--page); color: var(--ink); overflow-wrap: anywhere; }
        main { max-width: 50rem; margin: auto; padding: clamp(1.25rem,4vw,3rem) 1.25rem 4rem; }
        .brand { display: flex; align-items: center; gap: .55rem; font-size: .94rem; font-weight: 650; }
        h1 { margin: 1.7rem 0 .5rem; font-size: clamp(1.75rem,4vw,2.35rem); line-height: 1.17; letter-spacing: -.035em; }
        h2, legend { font-weight: 650; font-size: 1.04rem; }
        p { margin: .5rem 0; }
        .muted, .intro { color: var(--muted); }
        .panel { background: var(--panel); border: 1px solid var(--line); border-radius: .9rem; margin-top: 1rem; }
        .padded { padding: clamp(1rem,3vw,1.5rem); }
        button { min-height: 2.75rem; padding: .55rem 1rem; border-radius: .55rem; font: inherit; font-weight: 600;
          cursor: pointer; background: var(--panel); color: var(--ink); border: 1px solid var(--line); }
        button:hover:not(:disabled), summary:hover { background-color: var(--soft); }
        button:disabled { opacity: .55; cursor: default; }
        :focus-visible { outline: 3px solid var(--accent); outline-offset: 3px; }
        .primary { color: white; background: #245dcc; border-color: #245dcc; }
        .primary:hover:not(:disabled) { background: #194db8; }
        .danger { color: var(--danger); }
        .actions { display: flex; gap: .65rem; flex-wrap: wrap; }
        summary { cursor: pointer; }
        .notice:not(:empty) { border-inline-start: 3px solid var(--accent); padding: .6rem 1rem; margin-top: 1rem; }
        [hidden] { display: none !important; }
        @media (forced-colors: active) { .chip { border: 1px solid ButtonText; } }
        """;
}

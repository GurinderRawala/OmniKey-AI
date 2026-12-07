using System.Text.Json;

namespace OmniKey.Windows.Diffs;

/// <summary>Native-host enhancements to the script-free shared diff document.</summary>
internal static class DiffViewerScript
{
    internal const string CaptureState = """
        (() => ({x:scrollX,y:scrollY,files:Array.from(document.querySelectorAll('details.file')).map(d => ({
            key:d.dataset.fileKey || d.querySelector('summary')?.textContent,open:d.open,
            scroll:Array.from(d.querySelectorAll('.diffs-host')).flatMap(h => Array.from(h.shadowRoot?.querySelectorAll('[data-overflow="scroll"],pre,[data-code]') || []).map(p => p.scrollLeft))
        }))}))();
        """;

    // State was produced by our fixed capture script, but validate/serialize it as data, never executable code.
    internal static string RestoreState(string json) => "(() => { const state = " +
        JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(json)) + ";" + """
        if (!state || !Array.isArray(state.files)) return;
        const files = new Map(state.files.map(f => [f.key,f]));
        document.querySelectorAll('details.file').forEach(d => {
            const saved = files.get(d.dataset.fileKey || d.querySelector('summary')?.textContent);
            if (!saved) return;
            d.open = saved.open;
            const ports = Array.from(d.querySelectorAll('.diffs-host')).flatMap(h => Array.from(h.shadowRoot?.querySelectorAll('[data-overflow="scroll"],pre,[data-code]') || []));
            ports.forEach((p,i) => p.scrollLeft = saved.scroll?.[i] || 0);
        });
        window.scrollTo(state.x || 0,state.y || 0);
        })();
        """;

    // JSON encoding is required: filenames/search strings are data, never script.
    internal static string Filter(string query) => "(() => { const query = " + JsonSerializer.Serialize(query) + ";" + """
        // Author display:block rules override the browser's default [hidden].
        // Scope the stronger rule to native-filtered elements, including the
        // empty-state paragraph; do not alter the renderer's other disclosures.
        let visibilityStyle = document.getElementById('native-filter-style');
        if (!visibilityStyle) {
            visibilityStyle = document.createElement('style');
            visibilityStyle.id = 'native-filter-style';
            visibilityStyle.textContent = 'details.file[hidden],section.repo[hidden],#native-filter-empty[hidden]{display:none!important}';
            document.head.appendChild(visibilityStyle);
        }
        let matches = 0;
        const needle = query.trim().toLocaleLowerCase();
        document.querySelectorAll('details.file').forEach(file => {
            const path = file.querySelector('.file-path')?.textContent || file.querySelector('summary')?.textContent || '';
            file.hidden = !path.toLocaleLowerCase().includes(needle);
            if (!file.hidden) matches++;
        });
        document.querySelectorAll('section.repo').forEach(repo => {
            repo.hidden = !Array.from(repo.querySelectorAll('details.file')).some(file => !file.hidden);
        });
        let empty = document.getElementById('native-filter-empty');
        if (!empty) {
            empty = document.createElement('p'); empty.id = 'native-filter-empty';
            empty.className = 'note'; empty.setAttribute('role', 'status');
            empty.textContent = 'No matching files'; document.body.appendChild(empty);
        }
        empty.hidden = !needle || matches > 0;
        })();
        """;

    internal static string SetAllFilesExpanded(bool expanded) =>
        "document.querySelectorAll('details.file').forEach(file => file.open = " + (expanded ? "true" : "false") + ");";

    // A mixed list can be collapsed in one click, even when the renderer starts with some files closed.
    internal const string FileExpansionState = "(() => document.querySelector('details.file[open]') ? true : document.querySelector('details.file') ? false : null)();";

    internal const string ToggleAllFiles = "(() => { const files = document.querySelectorAll('details.file'); if (!files.length) return null; const expand = !document.querySelector('details.file[open]'); files.forEach(file => file.open = expand); return expand; })();";

    // Pierre's declarative shadow DOM needs its own rules. Outer-page styles
    // cannot fix unified code scrollports inside that boundary. Apply to each
    // newly rendered document so older installed backends also benefit.
    internal const string EnhanceScrolling = """
        (() => {
            document.querySelectorAll('.diffs-host').forEach(host => {
                const root = host.shadowRoot;
                if (!root || root.getElementById('native-scroll-style')) return;
                const style = document.createElement('style'); style.id = 'native-scroll-style';
                style.textContent = `
                    [data-diff]{min-width:0;max-width:100%;box-sizing:border-box}
                    [data-dehydrated][data-diff-type="unified"][data-overflow="scroll"]{
                        display:grid;grid-template-columns:max-content minmax(max-content,1fr);
                        width:100%;max-width:100%;overflow-x:auto;overflow-y:hidden;
                        overscroll-behavior-x:contain
                    }
                    [data-dehydrated][data-diff-type="unified"] [data-content]{min-width:max-content}
                    [data-overflow="scroll"], [data-code]{scrollbar-width:auto;scrollbar-color:#748094 transparent}
                    [data-overflow="scroll"]::-webkit-scrollbar,[data-code]::-webkit-scrollbar{height:12px}
                    [data-overflow="scroll"]::-webkit-scrollbar-thumb,[data-code]::-webkit-scrollbar-thumb{
                        background:#748094;border-radius:6px;border:2px solid transparent;background-clip:padding-box
                    }
                `;
                root.appendChild(style);
                root.querySelectorAll('[data-overflow="scroll"],[data-code]').forEach(port => {
                    if (port.scrollWidth <= port.clientWidth) return;
                    port.tabIndex = 0;
                    port.setAttribute('aria-label', 'Scrollable file diff');
                });
            });
        })();
        """;
}

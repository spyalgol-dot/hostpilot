"""Turns docs/HOW-IT-WORKS.md into one self-contained HTML page (headings, lists, tables, code). No packages needed."""
import html, re, sys

def inline(t):
    t = html.escape(t, quote=False)
    t = re.sub(r"`([^`]+)`", r"<code>\1</code>", t)
    t = re.sub(r"\*\*(.+?)\*\*", r"<b>\1</b>", t)
    return t.replace("\\*", "*")

def convert(md):
    out, lines, i = [], md.splitlines(), 0
    while i < len(lines):
        line = lines[i]
        if line.startswith("```"):
            j = lines.index("```", i + 1)
            out.append("<pre>" + html.escape("\n".join(lines[i + 1:j])) + "</pre>")
            i = j + 1
        elif line.startswith("#"):
            n = len(line) - len(line.lstrip("#"))
            out.append(f"<h{n}>{inline(line[n:].strip())}</h{n}>")
            i += 1
        elif line.strip() == "---":
            out.append("<hr>")
            i += 1
        elif line.startswith("|"):
            rows = []
            while i < len(lines) and lines[i].startswith("|"):
                if not re.match(r"^\|[-| ]+\|$", lines[i]):
                    rows.append([c.strip() for c in lines[i].strip("|").split("|")])
                i += 1
            head, *body = rows
            out.append("<table><tr>" + "".join(f"<th>{inline(c)}</th>" for c in head) + "</tr>"
                       + "".join("<tr>" + "".join(f"<td>{inline(c)}</td>" for c in r) + "</tr>" for r in body) + "</table>")
        elif line.startswith("- "):
            items = []
            while i < len(lines) and lines[i].startswith("- "):
                items.append(f"<li>{inline(lines[i][2:])}</li>")
                i += 1
            out.append("<ul>" + "".join(items) + "</ul>")
        elif line.strip():
            para = []
            while i < len(lines) and lines[i].strip() and not lines[i].startswith(("#", "- ", "|", "```", "---")):
                para.append(lines[i])
                i += 1
            out.append(f"<p>{inline(' '.join(para))}</p>")
        else:
            i += 1
    return "\n".join(out)

STYLE = """
:root { --bg:#0f1218; --card:#171c25; --text:#e6e9ef; --muted:#9aa4b2; --line:#283041; --accent:#3ddc84; --code:#1e2430; }
@media (prefers-color-scheme: light) { :root { --bg:#f6f7f9; --card:#fff; --text:#1b2027; --muted:#5b6573; --line:#dde2e8; --accent:#14945a; --code:#eef1f4; } }
* { box-sizing: border-box; }
body { margin: 0; background: var(--bg); color: var(--text); font: 16px/1.6 "Segoe UI", system-ui, sans-serif; }
main { max-width: 860px; margin: 0 auto; padding: 40px 20px 80px; }
h1 { font-size: 32px; margin: 0 0 16px; } h2 { margin: 40px 0 12px; padding-top: 16px; border-top: 1px solid var(--line); }
h1, h2 { line-height: 1.25; } h2 { color: var(--accent); }
p, li { color: var(--text); } li { margin: 4px 0; } ul { padding-left: 22px; }
hr { border: 0; border-top: 1px solid var(--line); margin: 28px 0; }
code { background: var(--code); padding: 1px 6px; border-radius: 5px; font: 14px Consolas, monospace; }
pre { background: var(--card); border: 1px solid var(--line); border-radius: 10px; padding: 16px; overflow-x: auto; font: 13px/1.45 Consolas, monospace; }
table { width: 100%; border-collapse: collapse; margin: 12px 0; } th, td { text-align: left; padding: 8px 10px; border-bottom: 1px solid var(--line); }
th { color: var(--muted); font-weight: 600; }
"""

if __name__ == "__main__":
    src, dst = sys.argv[1], sys.argv[2]
    body = convert(open(src, encoding="utf-8").read())
    title = "HostPilot + Scarlett"
    page = f'<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>{title}</title><style>{STYLE}</style></head><body><main>{body}</main></body></html>'
    open(dst, "w", encoding="utf-8").write(page)
    print("wrote", dst)

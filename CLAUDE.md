# RAG workspace

`D:\poc\llm\RAG` is the git repository root (remote `https://github.com/navingp/LocalRagPoc.git`, branch `main`). Run git commands from here.

| Path | What it is |
| :--- | :--- |
| `src/LocalRagPocHybrid/` | The LocalRagPoc hybrid RAG app (.NET 8 Minimal API + Ollama + Qdrant dense search + SQLite FTS5/BM25, fused with RRF). Backend is all in `Program.cs`, UI in `wwwroot/index.html`. Also holds `pii-guard-edge/`, a browser extension. |
| `src/WordPressPostTextExporter/` | Console tool that turns a WordPress WXR/XML export into one `.txt` per published post (writes to `blog-text-files/` by default). This is where the RAG app's `data/blogs/*.txt` corpus comes from. |
| `src/LocalRagPoc.slnx` | Solution file that includes both projects. |

## What is not in git

The root `.gitignore` keeps these local only:
- the blog corpus: `src/LocalRagPocHybrid/data/blogs/*` and `src/WordPressPostTextExporter/blog-text-files/*` (each folder is kept by a `.gitkeep`)
- the raw WordPress export (`*.WordPress.xml`)
- the search index `data/hybrid-index.db`, build output, `.vs/`, `*.zip`, `.claude/settings.local.json`

A fresh clone therefore has no blogs. Copy or export them into `data/blogs` and re-ingest before searching.

## Working on the RAG app

The full operating guide (run, health check, ingest, coverage checks, search diagnosis, safe changes, GitHub sync workflow) is the `local-rag-poc` skill at `.claude/skills/local-rag-poc/SKILL.md`. Its app paths (`Program.cs`, `appsettings.json`, `data/blogs`, `data/hybrid-index.db`) are relative to `src/LocalRagPocHybrid`, so run `dotnet run` and the Python coverage check from that folder. Git commands run from the repo root.

## Refreshing the blog corpus

1. Export from WordPress, then run the exporter from `src/WordPressPostTextExporter`: `dotnet run -- "<export.xml>" "<out-folder>"`.
2. Copy the new `.txt` files into `src/LocalRagPocHybrid/data/blogs`.
3. Re-ingest via `POST /api/ingest` (long-running; see the skill) and run the coverage check. Renamed files leave orphan chunks.

Shell is Windows; prefer PowerShell syntax.

---
name: local-rag-poc
description: Run, operate, debug, extend, and sync via GitHub the LocalRagPoc hybrid RAG app in this repo (.NET 8 Minimal API + Ollama + Qdrant dense search + SQLite FTS5/BM25 keyword search fused with Reciprocal Rank Fusion). Use this skill whenever the user wants to start the app, check Ollama/Qdrant, ingest or re-index the blogs in data/blogs, run or tune a search, generate an article, investigate poor or missing results, change the embedding/chat model, chunking, fusion or prompt, modify Program.cs or wwwroot/index.html, or pull, commit, and push changes to GitHub — even if they just say "the RAG app", "the search", "re-index", "why isn't X showing up", or "sync/push to GitHub".
allowed-tools: Bash, PowerShell, Read, Write
---

> Repo root is `D:/poc/llm/RAG`: run git commands there. App paths below (`Program.cs`, `appsettings.json`, `data/...`, `wwwroot/...`) are relative to `src/LocalRagPocHybrid`; run `dotnet run` and the coverage check from that folder.

# GitHub Pull & Push Workflow

Follow these steps in order whenever pulling, syncing, committing, or pushing local work in this repository to GitHub (using PowerShell syntax):

## 1. Pre-flight Check
- Run `git status --short` and `git branch --show-current` to verify the repository state and active branch.
- Ensure you are not pushing directly to `main` or `master` unless the user explicitly confirms.

## 2. Pull Remote Changes First
- Fetch remote updates: `git fetch origin`
- If uncommitted local changes exist, stash them before pulling: `git stash push -m "Auto-stash before sync"`
- Pull the latest changes using rebase to keep history clean: `git pull --rebase origin <current-branch>`
- If changes were stashed, restore them: `git stash pop`
- **Stop immediately** if merge conflicts occur. List conflicted files (`git diff --name-only --diff-filter=U`) and help the user resolve them before proceeding.

## 3. Verify Build, Commit & Push Local Changes
- **Build Gate:** Run `dotnet build src/LocalRagPoc.slnx` from the repo root to verify both projects compile cleanly. **Stop immediately** and report any build errors if `dotnet build` fails—do not commit or push broken code.
- Run `git status` and `git diff` to review all modified and untracked files. Ensure no secrets (`.env`, API keys) or local data (`data/hybrid-index.db`, blog `.txt` files, `*.WordPress.xml`) is staged; these are gitignored and must stay out of the repo.
- Stage changes (`git add -A`) and write a concise, conventional commit message (`feat:`, `fix:`, `docs:`, `chore:`).
- Push to GitHub: `git push -u origin <current-branch>`

## 4. Verify & Report
- Run `git log -n 3 --oneline` and confirm the working tree is clean (`git status`).
- Share the commit hash, branch name, and remote push confirmation with the user.

---

# LocalRagPoc (hybrid search)

A local-only RAG proof of concept. Everything lives in two source files:

- `Program.cs` — the whole backend: config, helpers, and four endpoints.
- `wwwroot/index.html` — a single static page that calls those endpoints.

Config is in `appsettings.json` (`Ollama:*`, `Qdrant:*`). Source docs are `data/blogs/*.txt`; the keyword index is `data/hybrid-index.db`.

## Architecture in one picture

```text
data/blogs/*.txt ──Chunk(1200 chars, 180 overlap)──┬─► Ollama /api/embed ("search_document: ") ─► Qdrant collection (cosine, 768d)
                                                   └─► SQLite chunks + chunks_fts (FTS5, unicode61)
query ─┬─► embed ("search_query: ") ─► Qdrant /points/query  ─┐
       └─► FTS5 MATCH (terms quoted, OR-joined) ORDER BY bm25 ─┴─► RRF: Σ 1/(60+rank) ─► top N
/api/article = hybrid search → prompt with [Source: file, chunk i] blocks → Ollama /api/generate
```

Both stores share one chunk id: `StableId(source, chunkIndex)` (the first 16 bytes of SHA-256, formatted as a GUID). RRF merges hits from the two stores by this id, so anything that changes how ids are built, or that writes to only one store, breaks the fusion without any error.

## Endpoints

| Method | Path | Body | Notes |
| :--- | :--- | :--- | :--- |
| `GET` | `/api/health` | – | Ollama `/api/tags`, Qdrant `/`, index file exists |
| `POST` | `/api/ingest` | `{}` | Re-indexes every file; deletes each source from both stores first |
| `POST` | `/api/search` | `{"query": "...", "limit": 5}` | `limit` clamped 1–20; returns fusion score, dense/keyword ranks, bm25 |
| `POST` | `/api/article` | `{"topic": "...", "limit": 8}` | Retrieval + generation with `llama3.2:3b` |

## Running it

Prerequisites: .NET 8 SDK, Docker Desktop, Ollama. The shell is Windows; use PowerShell syntax with the PowerShell tool.

```powershell
ollama pull nomic-embed-text; ollama pull llama3.2:3b
docker start local-qdrant  # or the `docker run ... qdrant/qdrant` line from README.md the first time
dotnet run --urls http://localhost:5080
```

The README uses port `5080`. `Properties/launchSettings.json` uses `52257`/`52258` (the Visual Studio profile). Pass `--urls` so you know which port is live. Start the server in the background (or via the preview tooling), not as a blocking foreground command.

Check health before doing anything else:

```powershell
Invoke-RestMethod http://localhost:5080/api/health
```

If the health call itself returns a 500, Ollama or Qdrant is probably not reachable at all. The handler doesn't catch connection errors, so it throws instead of reporting "unavailable". Check `ollama list` and `docker ps` directly.

## Ingesting

- Ingest runs synchronously in one HTTP request. It does one embedding call, one Qdrant upsert and one SQLite connection per chunk. With ~1,600 files that takes a long time, and a client or proxy timeout or a cancel stops it partway. Call it with a long timeout, e.g. `Invoke-RestMethod -Method Post http://localhost:5080/api/ingest -TimeoutSec 7200`, and run it in the background.
- To check coverage after an ingest, compare the indexed sources against the files on disk:
  ```powershell
  python -c "import sqlite3,os;c=sqlite3.connect('file:data/hybrid-index.db?mode=ro',uri=True);s={r[0] for r in c.execute('select distinct source from chunks')};f=set(os.listdir('data/blogs'));print('indexed',len(s),'files',len(f),'missing',len(f-s),'orphans',len(s-f))"
  ```
- For the Qdrant side, use `GET http://localhost:6333/collections/blogs_hybrid` → `result.points_count`. It should equal `select count(*) from chunks`. If the two differ, a run failed partway, and the fix is to re-ingest.
- Renamed or deleted files leave orphan chunks (the `orphans` count above). Ingest never deletes them. Remove them by source from both stores, or reset both (delete the collection and `data/hybrid-index.db`) and re-ingest.
- Ingest re-embeds unchanged files every time.

## Diagnosing search quality

Start from the per-hit fields `/api/search` returns:

- `denseRank` set, `keywordRank` null → only the vector search found it. That's normal for paraphrased questions.
- `keywordRank` set, `denseRank` null → only the keyword search found it. Typical for exact names or terms such as `"Cashfree webhook"`.
- Neither search finds an expected document → it's probably not indexed. Run the coverage check above.
- Many weak keyword hits → the FTS query joins every term with `OR` and keeps stopwords, so question-style queries match almost everything. Try a shorter, keyword-focused query, or improve `KeywordSearch` (stopword filter, `AND` for short queries, prefix matching).

Each side fetches `clamp(limit*4, 20, 100)` candidates before fusion.

## Changing things safely

- **Embedding model:** `EmbeddingDimensions` must match the model's output, or `Embed` throws. Use a new `Qdrant:Collection` name (or delete the old collection) and re-ingest; Qdrant can't hold vectors of two different sizes in one collection. The `search_document: ` / `search_query: ` prefixes are specific to nomic, so remove or replace them for other models.
- **Chunking (`Chunk` size and overlap):** chunk ids depend on chunk position, so re-ingest after any change. Old chunks with higher indexes are only cleaned up because ingest deletes each source before re-adding it.
- **Fusion:** the RRF constant `60` appears in three places in `HybridSearch`. Pull it into one variable before tuning it or adding weights.
- **Article generation:** no `options.num_ctx` is passed, so Ollama's default context window applies. With 8 chunks the prompt is roughly 3k+ tokens and can get truncated without warning. If articles ignore the instructions or the sources, add `options = new { num_ctx = 8192 }` to the `/api/generate` request, and keep `limit` modest for the 3B model.
- **SQLite schema:** `EnsureLexicalIndex` only runs `CREATE ... IF NOT EXISTS`, so schema changes need a migration or a fresh `data/hybrid-index.db`.
- **Writes to the stores:** keep every write going to both Qdrant and SQLite with the same id. Batch writes where you can. Ollama `/api/embed` accepts an input array, and Qdrant upserts accept many points.
- **Code style:** Match the existing code style: top-level statements, local functions, `JsonObject` for loosely typed JSON, records at the bottom of `Program.cs`, and no extra projects or layers unless the user asks.

## Verifying a change

- `dotnet build` must be clean.
- Start the app, then call `/api/health`.
- If the change touches indexing, ingest a small set first. Temporarily point at a folder with a few files, or test with the three sample files (`rag-basics.txt`, `ai-customer-service.txt`, `content-marketing.txt`) before running on the full corpus.
- Run one semantic query (`How can AI help customer service agents?`) and one exact-term query, and check that both ranks appear where you expect.
- For prompt or generation changes, generate an article and check that its `"Sources Used"` list matches the retrieved sources.

## Data quirks to expect

Some file names contain HTML entities (`&amp;`) or broken characters (`�`), and a few articles are duplicated under different numbers. They still index, but the source names look odd and duplicate content can take more than one result slot.

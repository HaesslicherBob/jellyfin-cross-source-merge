# How Cross-Source Merge works

This is the detailed description of what a run does, step by step, and why the
pieces are built the way they are. If you only want to install and click, the
[README](../README.md) is enough. This text is for anyone who wants to know
exactly what happens to their files - or who wants to change the code.

The short version: **the sources are never touched, the target tree is always
derived from them, and one run is fully repeatable.** Everything else follows
from those three rules.

```mermaid
flowchart TD
    A[Read configuration] --> B[Load state]
    B --> C[Check sources]
    C --> D[Scan sources per kind and category]
    D --> E[Group the findings into titles]
    E --> F[Resolve ids: manual mapping, TMDB cache, TMDB query]
    F --> G[Choose the display name per title]
    G --> H[Build the plan: folders and entries]
    H --> I[Write the plan: symlinks, .strm, placeholders, NFO]
    I --> J[Clean up leftover folders, if enabled]
    J --> K[Write state, inventory and run report]
```

---

## 1. The model behind it

| Concept | Meaning |
| --- | --- |
| **Source** | A directory that holds files. Read-only as far as the plugin is concerned. Every source has a *rank* (1 = original, higher = lower priority) and a short *name* (`Lokal`, `Stream`, `NAS`). |
| **Kind** | `film` or `serie`. The same title can exist as both - a film that is really a series - and the plugin then follows the category, not the source folder. |
| **Category** | A named target root (`/media/emby/merged-filme`). Each category is its own library in Jellyfin, and it carries the kind. |
| **Title (Werk)** | Everything that belongs together - all sources that hold the same film or series. A title has a *key*, a *display name*, and one *entry per source*. |
| **Entry (Beitrag)** | One file in the target tree, pointing at one file in one source. |
| **Placeholder (Schatten)** | An entry whose source file is gone. It stays visible in the tree (and in Jellyfin), so a missing mount or a failed download shows up as "missing" instead of silently vanishing. |

The target tree is a **view**, not a copy. Nothing is copied, nothing is
transcoded. An entry is a symbolic link, or - when the target filesystem cannot
do links (some SMB shares) - a small `.strm` file naming the source path.

---

## 2. What a run does, stage by stage

A run is started by the timer task (`IntervallMinuten`), at startup
(`BeimStart`), by the button on the configuration page, or by the API. Only one
run can be active: a static lock guards the whole pipeline, a second attempt
gets "a run is already in progress" and does nothing.

### Stage 1 - Configuration and sources

1. `Kategorien.Auffuellen` fills missing entries in the category list from the
   legacy `ZielFilme` / `ZielSerien` fields. If there is no category at all the
   run stops with a clear message.
2. `Schatten.ToteWurzeln` checks every source root and every category root.
   A root that cannot be listed - unmounted, no route to host, permission
   denied - counts as **dead**. The list of dead roots is remembered for the
   whole run and changes three things further down: scanning skips it, cleanup
   is suspended (see stage 8), and nothing under it is ever deleted.

### Stage 2 - Load the past

`Zustand.Laden` reads `crosssource-zustand.json` (see §6). The state is what
makes a run stable between two runs:

* manual mappings, keyed by source path,
* the display name chosen once per title,
* the size/duration profile per title,
* categories chosen per title,
* aliases (two spellings that mean the same title),
* the ignore list and the target folders belonging to it.

If the file is missing or broken, the run starts with an empty state. Nothing
is lost - the state is rebuilt from the sources - but names may change once.

### Stage 3 - Scan

For each kind and each category, `Scannen` walks the source roots. Per folder
it collects candidate files (video extensions only, sample files and trailers
are skipped as far as the filters recognise them) and picks **one** file per
source: the largest one, ties broken by path so the choice is identical on the
next run.

Two things happen before a folder becomes a candidate at all:

* **Ignore list.** If the folder path is on the ignore list, it is skipped and
  logged (`Ignore list: "..." skipped`). It does not contribute entries, it
  cannot keep a target folder alive, and it does not show up in the inventory
  as open work.
* **Manual mapping.** `Zustand.Hand` resolves the mapping for a folder in a
  fixed order: exact path, bare folder name, then a search over all mappings
  by trailing folder name. That order exists because older states store bare
  folder names while the API stores full paths; both must resolve to the same
  mapping, otherwise the same folder would look mapped to the merge and
  unmapped to the inventory.

### Stage 4 - Group into titles

The key of a title is `tmdb:<id>` when an id is known, otherwise
`Norm(name)` - a normalised title string (case, umlauts, release tags and
punctuation removed, one year kept). Two folders therefore land in the same
title if they carry the same TMDB id, or if their normalised names match.

The display name of a title is taken from the source with the **lowest rank**
that holds it. The original source wins the name; a stream folder with a wrong
year cannot rename a title that the local library knows.

### Stage 5 - Resolve ids

Ids are resolved in this order, cheapest first:

1. **Manual mapping** from the state (exact path, then name).
2. **TMDB cache** (`crosssource-tmdb.json`) - every lookup is remembered, so a
   repeated run does not touch the network for known titles.
3. **TMDB search**, but only when the title has no id yet. Settings:
   `TmdbSchluessel`, `TmdbSprache`; `OmdbSchluessel` is used as a fallback for
   year/title corrections.

The rule for automatic ids is deliberately strict: an id is only stored when
the search returns **exactly one** plausible result. Ambiguous titles (several
results, wrong years, remake pairs) stay unmapped and show up in the inventory
as *without id* - they are work for a human, not for a guess. A wrong id is
worse than no id: it silently relabels a title.

Foreign tags such as `tvdb:407966` are supported. They cannot be looked up at
TMDB, so the title and year come from the manual mapping and the tag stays
visible in the target name.

### Stage 6 - Naming

The target folder of a film is

```
<Title> (<Year>) [tmdbid-<id>]
<Title> (<Year>) [tvdbid-<id>]
<Title> (<Year>)                    -- no id known
```

Details that matter in practice:

* The year is only added when the title does not already carry one - a saved
  name like `Affection (2026) NEU` does not turn into `Affection (2026) NEU (2026)`.
* When the numeric id has **four digits**, the year moves behind the bracket
  group. Jellyfin reads four trailing digits as a year; `[tmdbid-1234] (1999)`
  would break parsing, `(1999) [tmdbid-1234]` would not.
* The name is stored in the state the first time a title is seen and reused
  afterwards, so a later TMDB rename does not move folders around. Rename
  deliberately with the mapping dialog if you want a different name.
* Series are named `Title (Year) [tmdbid-id]`, their files live in
  `Season 01/Title - S01E01 - 1 Lokal.mkv`.

### Stage 7 - Plan and write

`Planen` turns titles into entries:

* Films: one folder per title, one entry per source,
  `<Title>/<Title> - <n> <Source>.mkv` - the number and the source name only
  appear when a source holds more than one version. With one version per
  source the file is simply `<Title>.mkv`.
* Series: `<Title>/Season 01/<Title> - S01E01 - <n> <Source>.mkv`. A film that
  is really a series gets one episode per file, in order.

`Anwenden.Schreiben` then executes the plan:

| Situation | What happens |
| --- | --- |
| Entry missing, source present | Symlink is created (`.strm` fallback if links are not supported). |
| Entry present, same source | Nothing - size and target are compared, the entry is counted as *unchanged*. |
| Source unreachable (NAS off, mount gone, or its root folder empty), entry present | The link is swapped for a placeholder at the same path, counted as *shadow*. Jellyfin drops an entry behind a dead link on its next scan; the placeholder keeps the item (same path, the title's recorded resolution and codecs). Only the link is read, the dead mount is not touched. Without ffmpeg the link stays and the run reports it. When the source is back, the next run puts the link in again. Non-video links (subtitles) stay as they are. |
| Source missing, nothing there yet | A small placeholder is written (2 s, black image), so the title stays visible and Jellyfin still reports it as missing. |
| Link whose target is gone | A source that is there is trusted: the file was really removed, not a mount that is down. The link is rebuilt from another source, else replaced by a placeholder; a stale `.strm` is deleted. Jellyfin cannot open a file behind a dead link and drops the episode, so such an entry is what makes a season look missing although its name is in the tree. Dead roots (unreachable sources) are never touched. |
| Planned only (`NurPlanen`) | Nothing is written; the report says what *would* happen. |

`NfoSchreiben` writes minimal NFO files (film: `movie.nfo`; series:
`tvshow.nfo` plus episode NFO per file) with title, year, id and the source
name as the version. `NfoJahrKorrigieren` fixes a year that the source folder
name gets wrong. NFOs are only written when the content would change.

Before writing, the log says how many entries have a source and how many of
them are already present - that line (`Inventory before writing: ...`) is the
fastest way to see whether a run is about to do real work or only idling.

### Stage 8 - Clean up leftovers

Target folders that no title claims any more are moved - never deleted - into
`<category>-alt/<name>`, together with their loose files into `-alt/dateien`.
The manual **Cleanup** tab uses a dated layout instead
(`<category>-alt/aufraeumen/<date>/...`), so every hand-triggered cleanup stays
attributable; putting something back is one `mv` in both cases.

What protects you:

* **Nothing happens at all** unless *clean up orphaned folders* is on. The
  switch is off by default.
* **Age limit.** A folder is only moved when it is older than `AufraeumenTage`
  (default 30) days.
* **Mass-move guard.** If the run wants to move more than
  `max(20, 10% of the tree)`, it moves nothing and logs a warning. A broken
  source must not be able to empty the library.
* **Dead roots.** While a source is unreachable the plan is incomplete, so
  cleanup is suspended for the whole run and says so in the log.

The one deliberate exception is the **ignore list**: a folder the user put on
the ignore list himself leaves the tree on the next run, without waiting for
the age limit and without the cleanup switch. That is not automatic cleanup but
an explicit decision, so it runs in its own mode (`nurSofort`): only the
ignored folders move, nothing else, and the mass-move guard still applies.
This keeps working while a different source is down, because only those exact
folders are touched.

### Stage 9 - Report

Each run writes `crosssource-status.json` (phase, progress, counters, last
start/end) and the full target plan `crosssource-soll.json`, which the cleanup
stage reads. Backups of the state are kept as
`backups/<time>-state.json`, `SicherungenBehalten` of them (default 20).

The run report counts *titles*, *planned entries*, *set* (created links),
*unchanged*, *shadow*, *left alone* (source missing, entry kept) and *failed*.
A run never deletes a working entry: what is no longer planned simply is not
written any more, and the target folder it lived in becomes a leftover that stage
8 or the **Cleanup** tab can move aside. The exception is an entry whose link
target is gone - it is invisible to Jellyfin and is rebuilt or removed.

---

## 3. The inventory and the mapping page

The inventory is the same data the run sees, shown as a table and served by the
API. One row per source folder:

| Column | Meaning |
| --- | --- |
| Folder | The source folder name as it appears in the tree. |
| Source | Which source the row belongs to. |
| Status | `zugeordnet` (has an id), `ohne-kennung` (no id - open work), or `ignoriert`. |
| Id | TMDB/TVDB tag, if any. |
| Target | The target folder the row would live in. |
| Ignored | Whether the row is on the ignore list. |

Rows can be filtered by status (`all`, `mapped`, `open`, `ignored`),
searched, sorted and paged. `ignored` is not a separate state but the same two
states plus the flag - so you can filter the ignored rows, look at them again,
correct the mapping and take them off the list.

### The ignore list

Purpose: titles that are not needed (or cannot be mapped at all) should not
produce entries in the merged tree, and should not keep showing up as open
work.

* Selecting rows (checkboxes) and pressing **Ignore selected** posts the paths
  to `POST /Plugins/CrossSourceMerge/Bestand/Ignorieren` with the target folder
  each row currently maps to, so the plugin knows what to remove.
  **Un-ignore selected** is the same call with `ignorieren: false`.
* Ignoring has three effects: the scan skips the folder, the inventory row is
  marked and dimmed, and the target folder is moved to `<category>-alt` on the
  next run (see stage 8).
* Un-ignoring reverses all three: the next scan picks the folder up again and
  the target tree is rebuilt. Nothing has to be typed by hand, and no file is
  ever deleted.

State-wise the list is two fields: `Ignoriert` (paths) and `IgnoriertZiel`
(path → target folder name). The second one exists because the path alone does
not tell the cleanup which folder to move - and because the mapping may be
changed while the row is ignored.

---

## 4. Settings that change the behaviour

| Setting | Field | Default | Effect |
| --- | --- | --- | --- |
| Target roots | `Kategorien` (`ZielFilme`, `ZielSerien`) | - | One library per category. |
| Sources | `Quellen` | - | Path, rank, name, kind. |
| Dry run | `NurPlanen` | `true` | Plan only, write nothing. Turn off for real runs. |
| Run at start | `BeimStart` | `false` | One run after Jellyfin has started. |
| Interval | `IntervallMinuten` | `0` (off) | Full run every N minutes. |
| Check interval | `PruefIntervallMinuten` | `5` | Cheap check: sources reachable, plan changed? |
| Clean up | `Aufraeumen` | `false` | Move orphaned target folders to `-alt`. |
| Clean up after | `AufraeumenTage` | `30` | Age a folder needs before it is moved. |
| TMDB | `TmdbSchluessel`, `TmdbSprache` | - | Ids, names, years. |
| OMDb | `OmdbSchluessel` | - | Fallback for corrections. |
| NFO | `NfoSchreiben`, `NfoJahrKorrigieren` | `true` | Metadata files, year fix. |
| Foreign processes | `FremdeProzesseBeenden` | `false` | Stop a second merge process (old guard scripts). |
| Backups | `SicherungenBehalten` | `20` | How many state backups are kept. |

---

## 5. Safety invariants

These hold in every run, and any change to the code must keep them:

1. **Sources are read-only.** No write, no move, no delete under a source root.
2. **The target is derived.** Deleting the whole target tree and running once
   rebuilds it - minus what the sources no longer hold.
3. **Nothing is deleted.** Leftover folders go to `-alt`. Placeholders are
   overwritten, not removed.
4. **A missing source never empties the library.** Dead roots suspend cleanup,
   missing files keep their entries.
5. **Ids come only from unambiguous results.** One result, or a human decision.
6. **Names are stable.** The first chosen name is kept in the state, so runs do
   not reshuffle folders.
7. **One run at a time.** The lock covers the whole pipeline, including the
   inventory API's write calls.

---

## 6. Files the plugin keeps

All of them next to the plugin configuration
(`/var/lib/jellyfin/plugins/configurations/`):

| File | Content |
| --- | --- |
| `Cross-Source Merge.xml` | The configuration. |
| `crosssource-zustand.json` | State: `Manifest` (size/duration per title), `Namen` (display name per title), `Zuordnungen` (manual mappings by path), `Kategorien` (per title), `Aliasse`, `Ignoriert`, `IgnoriertZiel`. |
| `crosssource-tmdb.json` | Cache of TMDB lookups (id, title, year). |
| `crosssource-soll.json` | The current target plan; input for the cleanup stage. |
| `crosssource-status.json` | Status of the last run. |
| `backups/` | State backups, `SicherungenBehalten` kept. |

The state file is plain JSON on purpose: readable, diffable, and repairable by
hand if a mapping has to be fixed outside the UI.

---

## 7. What the run does *not* do

* It does not download or copy media. Sources must be mounted.
* It does not transcode or remux, and it does not touch Jellyfin's database.
* It does not rename or move anything inside a source.
* It does not guess ids. Ambiguous titles stay open - that is the mapping page's
  job.
* It does not delete. Cleanup moves to `-alt`, and only ever with the switch on
  (or for folders you ignored yourself).

# World Monitor Channel (v1.27.0)

World events / headlines slide channel fed by
[koala73/worldmonitor](https://github.com/koala73/worldmonitor)
(AGPL-3.0; this plugin only calls its HTTP API — no WorldMonitor code is
copied or bundled).

## Channel

- Default number **904** (900 Weather, 901 FreshRSS, 902 SUB/WAVE,
  903 Morning Briefing), configurable in plugin settings.
- **Default OFF, no URL configured.** Upgrading changes nothing on the
  guide until the channel is explicitly enabled.
- Slide rotation (default 15 s each, same generic slide-deck engine as
  Morning Briefing / Weather Station):
  1. Title + narration script
  2. Top stories (alert-flagged first, then importance)
  3. Per-category headline slides (up to 4 categories)
  4. World map image (only when a map image URL is configured)
  5. Source/status (host, headline/alert counts, last update)
- Unconfigured or down feed = honest "not configured / unavailable"
  slides; the channel never fails to stream because of it.
- EPG text is guide-safe: cached top headline only, no fetch during
  guide refresh. `GET /DirectCastTV/worldmonitor` previews the deck as
  JSON and requires Jellyfin auth.

## Feed API

The plugin calls the feed-digest endpoint on the configured base URL:

```
GET {base}/api/news/v1/list-feed-digest?variant=full&lang=en
X-WorldMonitor-Key: <key>        (only when a key is configured)
```

- **Self-hosted (preferred, free):** run the WorldMonitor Docker stack
  (see its `SELF_HOSTING.md`: four required secrets in `.env`,
  `docker compose pull && docker compose up -d`, seeders via
  `./scripts/run-seeders.sh` or the `seeders` Compose profile) and set
  the URL to `http://<host>:3000`. The same stack serves the REST API
  on that origin. Premium/operator routes may need a key from your own
  `WORLDMONITOR_VALID_KEYS` allowlist; paste it into the API key field.
- **Hosted:** `https://www.worldmonitor.app` (or
  `https://api.worldmonitor.app`) with a `wm_...` API key from
  worldmonitor.app/pro. Server-to-server callers must use the
  `X-WorldMonitor-Key` header (Bearer is for OAuth/JWT). Note the
  hosted API is plan-gated; self-hosting avoids that.
- `variant`: `full` (default), `tech`, `finance`, `happy`,
  `commodity`, `energy`. `lang`: ISO 639-1 code.
- `categories`: optional comma list (e.g. `politics, economy`). Each
  named category is fetched as one small bucket
  (`&category=politics`) instead of the whole digest. Blank fetches the
  whole digest and shows preferred categories first. Unknown category
  names return no bucket and are skipped; if named categories yield
  nothing, the plugin falls back to the whole digest once.
- Response handling is tolerant of shape drift (`categories` map of
  `{items:[...]}`, bare arrays, envelopes), bounded (20 s timeout,
  4 MB cap, 300 items), deduped, alert/importance sorted.
- Feed cache: default 15 minutes (5–240), stale-on-error.

Headline text is untrusted third-party data. It is rendered as slide
text only, and quoted inside the bounded narration fact block with a
system prompt that tells the model to ignore instruction-like text in
headlines.

## Map slide / screenshots

WorldMonitor has no screenshot or static-map API, and its dashboard is
a WebGL globe/flat map. Embedding a headless browser in the plugin is
out of scope (heavy, fragile). Options, in order:

1. Leave the map image URL blank — headline/category slides only.
2. Point it at any static world-map image URL; it renders through the
   same cached image-slide path as the weather maps (10-min cache).
3. Run a small screenshot service next to a self-hosted WorldMonitor
   (e.g. a headless-Chromium container that periodically renders
   `http://<host>:3000` to a PNG and serves it), and point the map
   image URL at that PNG. This keeps the browser out of Jellyfin.

## Hermes narration (optional)

Same route as weather narration: LiteLLM with Hermes' free model
(`gemini-flash-lite-latest` default), endpoint/key reused from the
narration/AI settings, bounded facts (top 8 headlines, hard-capped),
`max_tokens=180`, output validation (URLs/meta talk rejected).
Memory + disk cache (`directcasttv-narration/worldmonitor-narration.json`
in temp), TTL from Narration Cache Minutes, stale served while a
background refresh runs, deterministic fallback text (headline count,
alert count, top story) when the model is off/down/invalid, 15-minute
retry suppression. Toggle per channel with **Hermes Narration**;
also gated by the global narration switch.

## Deploy checklist (after merge — separate from the v1.26.0 hold)

Do not deploy/restart Jellyfin until Karl says so; v1.26.0 (903) is
merged but not deployed, and the restart hold applies to this too.

1. Build: `./build.sh` (dotnet publish, Release).
2. Back up plugin config XML; keep the previous plugin folder for
   rollback.
3. Install DLL as `DirectCastTV_1.27.0.0`, restart Jellyfin when nobody
   is watching, refresh the Live TV guide.
4. In settings, enable World Monitor, set the URL (self-hosted first),
   key if needed, save, refresh guide, verify 904 on a real TV.
5. Check `GET /DirectCastTV/worldmonitor` for the deck JSON.

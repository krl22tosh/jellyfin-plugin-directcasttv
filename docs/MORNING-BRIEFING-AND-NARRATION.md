# Morning Briefing Channel + Weather Narration (v1.26.0)

## Morning Briefing (default channel 903)

Channel numbers on the reference guide: 900 Weather Station, 901 FreshRSS
Briefing, 902 SUB/WAVE Radio, so Morning Briefing defaults to **903**
(configurable in plugin settings). It is enabled by default and appears on
upgrade; disable it in settings if unwanted.

Slide rotation (default 12 s each, same slide engine as Weather Station):

1. Greeting + date/time + weather narration script
2. Calendar — today
3. Calendar — tomorrow
4. Weather conditions, narration, NWS alerts
5. House status (Home Assistant)
6. FreshRSS headlines (only when FreshRSS is enabled and has items)
7. First two weather-map images (radar/satellite) with narration footer

Every source is optional and failure-isolated. An unconfigured or down
source shows an honest "not configured / unavailable" slide; the channel
never fails to stream because of it.

### Calendar

Paste a secret iCal (ICS) URL into **Briefing Calendar Secret iCal URL**
(e.g. Google Calendar → Settings → your calendar → "Secret address in iCal
format"). Treat it like a password: plugin settings only, never commit it.
Timed, all-day, `TZID`, UTC, and simple recurring events
(`FREQ=DAILY/WEEKLY`, `INTERVAL`, `COUNT`, `UNTIL`, `BYDAY`, `EXDATE`) are
expanded for today + tomorrow. Cached 15 minutes, stale-on-error.

### House status

Set **Home Assistant URL** (e.g. `http://192.168.1.224:8123`) and a
**long-lived access token** (HA → profile → Security). Optional entity list
(comma-separated `entity_id`s); blank auto-summarizes people, weather,
climate, alarm, sun, lights-on and unavailable counts. Cached 2 minutes.
Calendar titles and house status are **not** put in the EPG guide text;
the JSON preview endpoint below requires Jellyfin auth.

## Weather narration scripts

Hermes' free model writes a short hyper-local script (2–3 sentences,
≤55 words) from a bounded fact block (location, time, condition, temp,
humidity, wind, pressure, precip, active alerts — hard-capped, facts only,
"never invent" system prompt, `max_tokens=180`). It is shown on the Weather
Station conditions card, as a footer line on map slides, and on the
Morning Briefing title/weather slides.

- Endpoint/key blank = reuse the AI Assistant endpoint/key (LiteLLM).
  Default model `gemini-flash-lite-latest` (Hermes' default free model).
  If the Hermes API server is reachable from the Jellyfin host, the
  endpoint can instead point at `http://<workernode>:8642/v1`.
- Cache: memory + disk (`directcasttv-narration/narration.json` in temp),
  default TTL 180 minutes. Stale cache is served immediately while a
  background refresh runs; streams never wait on the model.
- Fallback: deterministic template text from the live reading when the
  model is down, disabled, or returns invalid output (URLs/meta talk are
  rejected). A failed attempt suppresses retries for 15 minutes.
- Free tier only: one small completion per cache TTL.

### Keeping the cache warm (cron)

```cron
# Every 3 hours, offset from the top of the hour
17 */3 * * * /path/to/scripts/directcast-narration-refresh.sh http://127.0.0.1:8096
```

The script GETs `/DirectCastTV/narration` (weather text only, anonymous
like `/DirectCastTV/status`), which refreshes only when the cache is stale.
Set `JELLYFIN_API_KEY` in the environment to force a refresh instead
(`POST /DirectCastTV/narration/refresh`, authorized).

### Endpoints

| Endpoint | Auth | Purpose |
|---|---|---|
| `GET /DirectCastTV/narration` | anonymous | Current narration script + source (`hermes`/`cache`/`stale`/`fallback`) |
| `POST /DirectCastTV/narration/refresh` | Jellyfin | Force regeneration |
| `GET /DirectCastTV/briefing` | Jellyfin | Morning Briefing deck as JSON (preview/debug) |
| `GET /DirectCastTV/stream/morning_briefing` | anonymous | Channel stream (same as other info channels) |

## Deploy checklist (after merge)

1. Build: `./build.sh` (dotnet publish, Release).
2. Back up plugin config XML; keep the previous
   `DirectCastTV_<old-version>` plugin folder for rollback.
3. Install DLL as `DirectCastTV_1.26.0.0`, restart Jellyfin when nobody
   is watching, refresh the Live TV guide.
4. Verify channel 903 in the guide (renumber in settings if it collides),
   tune it, and check `GET /DirectCastTV/narration` returns
   `source: "hermes"` (or `"fallback"` with the model route fixed next).
5. In plugin settings, add the calendar ICS URL and HA URL/token, save,
   and re-check the briefing slides on a real TV.

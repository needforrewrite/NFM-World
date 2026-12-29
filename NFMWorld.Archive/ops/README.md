# Running the archive

Single ASP.NET Core process, SQLite in WAL mode, uploaded files on disk. One node is the
intended deployment for the expected user count; everything below assumes that.

## Deploying the Compose stack

The **Publish server images** GitHub Actions workflow builds Linux amd64 images for the
archive, thumbnail browser, game master and lobby on pushes to `master`, and can also be
started manually. It publishes `ghcr.io/needforrewrite/nfm-world/<service>:sha-<full commit SHA>`;
master builds also update `latest`. Wait for all four jobs to succeed before deploying:
individual images may finish at different times. Log in
on the server with a token allowed to read all four packages (`docker login ghcr.io`).

On the server, update the checkout's `docker-compose.yml`, retain its `.env` and volume,
then select a successful build's full commit SHA in `.env`:

```sh
SERVER_IMAGE_TAG=sha-<full-commit-sha>
docker compose pull
docker compose up -d --no-build
```

`latest` is the default, but a SHA keeps the four services on the same build and permits
rollback by selecting an earlier successful SHA. Deploy compatible lobby and game-master
images together; protocol changes can also require matching clients. `SERVER_IMAGE_BASE`
overrides the image namespace for forks. Local development can still use
`docker compose up --build`; it builds and tags those same image names locally.

### Stable images and the anti-cheat

A stable release (`vX.Y.Z` tag) also publishes all four images as `vX.Y.Z` and `stable`. They contain the
anti-cheat server module and admit only clients from the same release: each release has its own key.
Production uses `SERVER_IMAGE_TAG=stable` and is updated together with every game release; until then players
who already updated cannot join races or submit ranked times. `latest` and `sha-` images have no module and
admit every build.

These images contain the release's key. **Keep the GHCR packages private** and log in on the server with a
token that can read them.

`NFMW_ANTICHEAT=disabled` in `.env` makes a stable image admit every build. Use it on the dev stack only. A
stable image whose module is missing refuses to start unless this is set.

The release needs three repository secrets: `NFMW_ANTICHEAT_DEPLOY_KEY` (the private half of a
read-only deploy key on the private `nfmw-anticheat` repository), `NFMW_ANTICHEAT_SEED` (at least 32 random characters; per-release keys are
derived from it) and `NFMW_REPLAY_KEY`. Never change `NFMW_REPLAY_KEY`: recordings players saved on disk
are encrypted with it.

`ARCHIVE_ENCRYPT_ASSETS=true` in `.env` encrypts uploaded radpacks, including the existing ones at the next
start. Turn it on only after a stable release with encryption support is out, and back up the volume first:
setting it back to `false` does not decrypt anything.

To test a release without publishing one, run **Build and Release** by hand with `dry_run` on. It builds the desktop
packages, images and web page with throwaway keys and checks that each server refuses to run without its module.

## Website styling

The Razor site uses [Blades CSS](https://github.com/anyblades/blades) 3.1.1, vendored under
`wwwroot/lib/blades/` with its MIT license. It is served locally, not from a CDN; no npm install
or frontend build is required. `wwwroot/css/archive.css` contains the small site-specific layout rules.
To update Blades, replace the stylesheet and license together from a pinned `@anyblades/blades` release.

## Configuration

Set through the `Archive__*` environment variables (double underscore nests).

| Variable                                                                  | Purpose                                                                           |
|---------------------------------------------------------------------------|-----------------------------------------------------------------------------------|
| `Archive__Database`                                                       | SQLite connection string, e.g. `Data Source=/data/archive.db`                     |
| `Archive__StorageRoot`                                                    | Directory for uploaded files                                                      |
| `Archive__PublicBaseUrl`                                                  | Origin clients use; must be a **separate origin** from the website                |
| `Archive__GamePreviewUrl`                                                 | Where the asset-preview build is deployed, e.g. `https://play.nfmw.net/preview` (the browser build's `/preview/`, a cut-down build that only shows radpacks; the full game at the site root takes the same query); the asset and browse pages link each upload into its `index.html?hash=…` preview. Empty hides the preview links |
| `Archive__ThumbnailBrowserEndpoint`                                     | Loopback DevTools endpoint for the Compose thumbnail browser |
| `Archive__ThumbnailBrowserPath`                                         | Chromium or Edge executable for thumbnail generation on a bare host |
| `Archive__TrustedServerKeys`                                              | `id=base64secret` list the lobby signs results with                               |
| `Archive__ValidatorPath`                                                  | Path to `NFMWorld.Archive.Validator`; uploads and time-trial validation are refused without it |
| `Archive__ValidatorWorkingDirectory`                                      | Directory holding the game `data/` tree the validator needs (defaults to the executable's folder) |
| `Archive__NavigationWorkers`                                              | How many stages have their bot navigation baked at once after a start (default half the processors, `0` disables baking entirely). Newly published stages are baked one at a time beside that. Each is a low-priority validator process; results are kept in `navigation/` under the storage root and only missing or outdated ones are baked again |
| `Archive__NavigationTimeout`                                              | Time limit for baking one stage, default `00:15:00`                                |
| `Archive__DiscordClientId` / `DiscordClientSecret` / `DiscordRedirectUri` | Discord sign-in. The game's Rich Presence uses the same application: its name is what Discord shows as the game |
| `Archive__DiscordWebhookUrl`                                              | Channel webhook that receives one message when an upload is first listed; empty disables it. Treat the URL as a secret |
| `Archive__DiscordTimeTrialWebhookUrl`                                     | Channel webhook that receives one message when a new time trial is recorded (a faster replacement counts, a slower retry that keeps the old time does not); empty disables it. Set it to the `Archive__DiscordWebhookUrl` value to post both to one channel |
| `Archive__PublicSiteUrl`                                                  | Origin the website pages are served from, used for the announcement's link; defaults to `Archive__PublicBaseUrl` |
| `Archive__KofiVerificationToken`                                          | Verification token from Ko-fi's webhook settings; empty disables `POST /kofi`. Treat it as a secret |
| `Archive__CampaignCooldown`                                               | Minimum gap per account between rewarded completions of one campaign (default `01:00:00`) |
| `Archive__DropChance` / `DropCooldown` / `DropDailyLimit`                 | Match drops: chance per eligible win (default `0.5`), minimum gap per account (`00:30:00`), most per 24 hours (`5`) |
| `Archive__ReadOnly`                                                       | Disables registration and uploads                                                 |
| `Archive__DeletionGracePeriod`                                           | Grace between a deletion request and the sweep, `DD.HH:MM:SS` or days (default 30 days) |
| `Archive__CloudflareZoneId` / `Archive__CloudflareApiToken`              | Optional edge purge when an asset is hidden, replaced or deleted (see [Cloudflare caching](#cloudflare-caching)) |
| `Archive__CorsOrigins`                                                    | Comma-separated origins allowed to read `/assets/{hash}` and `/assets/meta/{hash}`; default `*` (the browser's standalone preview page reads them cross-origin) |

A stage's announcement waits until the author or an administrator saves a custom thumbnail on
`/asset/{id}/thumbnail`, because Discord keeps the embed's image once the message is posted.
Cars, stage pieces and wheels announce once the thumbnail worker has saved an image. If automatic
thumbnail generation is disabled, they announce at listing using the share icon when no image is
available. Without `Archive__GamePreviewUrl`, stages also announce at listing.

Relative validator paths are resolved against the content root. In **Development** only, leaving
`Archive__ValidatorPath` unset makes the archive use `NFMWorld.Archive.Validator` built beside this
project (`NFMWorld.Archive.Validator/bin/<Configuration>/net11.0/`), so `dotnet build` that project
and restart the archive. A deployed archive must set the variable; otherwise startup logs that
uploads and time trials will be refused.

Stage soundtrack previews use FFmpeg with libopenmpt and libmp3lame. The Archive image includes it.
On other hosts install it on the executable search path or set `Archive__SoundtrackFfmpegPath`.

The thumbnail worker reuses the configured browser preview host and reads public assets through
`Archive__PublicBaseUrl`. It backfills listed models and stages in the background, one at a time,
and stores 480 × 270 WebP images beside the uploads in the persistent storage volume. Browse
serves those images directly. Compose runs Chromium in the `thumbnail-browser` service without
mounting the Archive data volume. For an Archive-only rollout, start both services with
`docker compose up -d --build archive thumbnail-browser`. On bare hosts, set the browser executable
path to enable generation.

### Human verification and registration limits

Turnstile remains the default. To use self-hosted ALTCHA proof-of-work instead, set
`HUMAN_VERIFICATION=altcha` and `ALTCHA_SECRET` to a long, random secret (at least 32 bytes
of entropy, generated independently of other keys). Keep it stable across restarts and out of
source control. Missing `ALTCHA_SECRET` fails closed; `TURNSTILE_SECRET` and
`TURNSTILE_HOSTNAMES` are not needed in this mode. The widget JavaScript is loaded from
jsDelivr; the signed challenges and verification are handled by the archive. The widget
requires JavaScript and Web Workers. Challenges expire after ten minutes, are action-bound and
single-use; replay protection is in memory and resets on restart.

The JSON `POST /auth/register` accepts the widget's `altcha` field in this mode. Obtain a
challenge from `/altcha/challenge?action=register` and solve it using the ALTCHA v2 protocol.
The web sign-in, registration and Discord start forms use their respective action automatically.
Native password sign-in remains unchanged.

Account creation is limited to five successful creations per IP per rolling hour, shared by password
registration on the website and API, and new Discord accounts. Failed registrations and Discord
sign-in for an existing account do not consume a slot. Exceeding the limit returns
HTTP 429 with `Retry-After`. The limit is per process and resets on restart; clients behind a
shared public IP share a quota. Deploy behind a trusted proxy as described below.

### Turnstile

When using the default Turnstile provider in Production or Staging, set `TURNSTILE_SECRET` to the secret for the existing widget with public sitekey
`0x4AAAAAAF8y76GGmumUX1_K`, and `TURNSTILE_HOSTNAMES` to a comma-separated allowlist
of archive website hostnames (no schemes, ports, paths or wildcards). Obtain the secret from
Cloudflare yourself and supply it through deployment secrets; never commit it or expose it to clients.
Configure the same production hostnames on the existing widget. Do not add localhost to the production
widget or allowlist; loopback hostnames are refused outside ASP.NET Core Development.

**A listed hostname covers its subdomains**, matching Cloudflare's own rule — adding `nfmw.net` to the
widget authorizes `dev.nfmw.net` too, and this check accepts it for the same reason. The two lists must
still agree in scope: a hostname the widget authorizes but `TURNSTILE_HOSTNAMES` does not cover produces a
solved challenge that is then refused, which the visitor sees as "human verification failed" even though
the widget passed. Subdomains of a listed name are covered; a sibling domain (`nfmw.dev` next to
`nfmw.net`) is not, and needs its own entry in both places.

Without either variable outside Development, registration and web sign-in fail closed. Every registration path, including
`POST /auth/register` (JSON field `cf-turnstile-response`, action `register`) and Discord account creation,
requires a verified challenge. `/account/login?flow=signin|register|discord` renders only the selected form
and one widget, with the corresponding action. Switching flows loads a fresh page and challenge.
Discord must start through the challenged web form; the old GET link only redirects there.
Native `POST /auth/login` remains password-based and throttled, without a Turnstile requirement.
Siteverify has a 10-second timeout; errors, expired/replayed tokens, unexpected actions and hostnames
all reject the attempt. The login page requires Cloudflare's JavaScript and iframe to load.

Every refusal is logged as a warning naming the reason — the Siteverify `error-codes` entry, the
action the token was solved for, or the hostname it was solved on together with
`TURNSTILE_HOSTNAMES` — and a failure on our side (timeout, non-2xx, unparseable body, missing
setting) is logged as an error and shown to the visitor as "unavailable right now" rather than
"failed, please try again". Startup also warns when the challenge is misconfigured, because that
otherwise looks exactly like a failed challenge from the outside.

For local development, `dotnet run --project NFMWorld.Archive/NFMWorld.Archive.csproj` uses the checked-in
launch profile (`Development`, `http://localhost:5288`). That environment uses Cloudflare's always-pass test
sitekey and secret automatically; no `TURNSTILE_*` settings are needed. Verification still calls Siteverify
and rejects missing tokens and network/errors, but skips hostname/action matching because dummy responses
report `example.com` without an action. A custom IDE run configuration must also select `Development`.
Never run a public deployment with `ASPNETCORE_ENVIRONMENT=Development` or `DOTNET_ENVIRONMENT=Development`;
production must use the selected provider's real secret and, for Turnstile, hostname/action checks.

### Generating keys

There are two independent keys in the system. Generate each with the same tool:

```sh
dotnet run --project NFMWorld.GenerateHmacKey            # key id defaults to "primary"
dotnet run --project NFMWorld.GenerateHmacKey archive    # a named key
```

It prints a random 256-bit secret, base64-encoded, and the environment lines for every server
that needs it. Run it twice: one key for the **archive** trust level and one for the **game
master** trust level. They are not interchangeable — the archive key lets its holder write
ratings, and only the lobby should have it.

**Archive ↔ lobby** (the key that signs `POST /results/match`):

| Where   | Variable                                                                               |
|---------|----------------------------------------------------------------------------------------|
| Lobby   | `ARCHIVE_URL` (also enables token checks on join), `HMAC_KEY_ID`, `ARCHIVE_SECRET_KEY` |
| Archive | `Archive__TrustedServerKeys=<keyId>=<secret>`                                          |

**Lobby ↔ game master** (the key that signs `/create-race` and `/race-ended`):

| Where       | Variable                         |
|-------------|----------------------------------|
| Lobby       | `HMAC_KEY_ID`, `HMAC_SECRET_KEY` |
| Game master | `GM_HMAC_KEYS=<keyId>=<secret>`  |

The same `HMAC_KEY_ID`/`HMAC_SECRET_KEY` pair may be reused for both trust levels if you keep it
to one deployment, but never hand the archive key to a game master: the game master runs on
machines you do not control, and that key can write ratings directly.

`Archive__TrustedServerKeys` and `GM_HMAC_KEYS` both take a comma-separated list
(`primary=secret,primary-v2=newsecret`), which is what a rotation relies on: add the new key
everywhere, switch the lobby's `HMAC_KEY_ID`/`HMAC_SECRET_KEY` to it, then drop the old one once
no request signed with it can still be in flight.

## Why uploads are on another origin

Served from this app's own origin, an uploaded SVG or HTML document would run as script with the
viewer's session cookie attached. `Archive__PublicBaseUrl` should point at a host that serves the
storage directory with `Content-Disposition: attachment` and `X-Content-Type-Options: nosniff`;
the in-app `/assets/{hash}` endpoint is a development convenience.

## Cloudflare caching

`GET /assets/<sha256>` is the hot public download: content-addressed, no cookies, no `Vary`, and it
answers with

```
Cache-Control: public, max-age=31536000, immutable
CDN-Cache-Control: max-age=31536000
```

so an edge may keep it for a year. **The path has no file extension, and Cloudflare's Standard cache
level only caches by extension — without a Cache Rule Cloudflare never caches these downloads.**
The rules below are what turn the origin into a one-time fetch per asset.

### Cache Rules (Caching → Cache Rules), in order

The first matching rule wins, so keep this order. `matches` (regex) needs a Business or Enterprise
plan, so the download rule uses `starts_with` plus a length check; `/assets/` is 8 characters and the
hash is 64, so a real download is exactly 72 characters.

|#|When|Settings|
|---|---|---|
|1|`http.request.method eq "GET" and starts_with(http.request.uri.path, "/assets/") and len(http.request.uri.path) eq 72`|Cache eligibility **Eligible for cache** · Edge TTL **Respect origin TTL** · Browser TTL **Respect origin TTL** · Cache key: query string **Ignore** · Cache Deception Armor **On**|
|2|`starts_with(http.request.uri.path, "/assets/")`|Cache eligibility **Bypass cache** — search, `/meta/<hash>` and `/mine` must stay live; the metadata check is what sees a takedown|
|3|`starts_with(http.request.uri.path, "/auth/") or starts_with(http.request.uri.path, "/account") or starts_with(http.request.uri.path, "/moderation") or starts_with(http.request.uri.path, "/results") or http.request.uri.path eq "/logout" or http.request.uri.path eq "/health"`|Cache eligibility **Bypass cache**; these carry or check a session|

The length test accepts any 64 characters after `/assets/`, not only hex; nothing links or requests
such a path, and the origin answers `400` without a cacheable body. If you add an `/assets/` endpoint
whose path is exactly 72 characters, move it above rule 1 with its own bypass rule.

Do not add a "Cache Everything" page rule: the HTML and JSON are per-viewer (session cookie,
antiforgery token, moderation state).

### Zone settings

- Caching → Configuration → **Cache Level: Standard**; the rules above override it per path.
- **Browser Cache TTL: Respect Existing Headers** — the origin already sends a year.
- **Origin Cache Control: On**; harmless here because the rule pins the edge TTL.
- **Tiered Cache: On** — a cold PoP asks the upper tier instead of the origin, so an asset costs one
  origin fetch for the whole network rather than one per PoP.
- **Cache Reserve** (paid) if cold assets must survive eviction for the full year. The current asset
  sizes keep the hot set resident without it.
- **WAF**: skip bot-fight/challenge rules for `GET /assets/*`. The native client has no JavaScript
  and sends no cookies, so a challenged download fails for every player.

### Purging when an asset changes

A year-long TTL is only safe because the archive purges. Set `Archive__CloudflareZoneId` and
`Archive__CloudflareApiToken` (`ARCHIVE_CLOUDFLARE_ZONE_ID`/`ARCHIVE_CLOUDFLARE_API_TOKEN` in the
compose stack); both empty means no outbound request at all. The token needs only
**Zone → Cache Purge → Purge** on that zone, and `Archive__PublicBaseUrl` must be the `https://`
hostname players download from, because purge URLs are built from it.

Purges are per URL (`<origin>/assets/<hash>`), batched at Cloudflare's 30-URL limit, and run after
the database write for:

- `DELETE /assets/{id}` and the website's delete — the asset's hash;
- `PUT /assets/{id}/content` and the website's replace — the **previous** hash;
- `PATCH /assets/{id}` (name, description, `isPublic`, `isTakedown`) and the edit page's save — the
  hash, because the download's `Content-Disposition` carries the name and a taken-down row must stop
  answering (an unlisted one, `isPublic: false`, keeps answering by hash);
- moderation takedown/restore and the bulk `unlist`/`relist` — every hash the account owns.

A purge failure is logged (`[Cache] Cloudflare refused …`) and never fails the action.

A purge affects the edge only. It cannot recall bytes a player already has: the game's content cache
is hash-addressed and never revalidates, and a browser that downloaded the file keeps it for a year.

### What the numbers mean

`DownloadCount` is incremented at the origin, so after this it counts **cache misses**, not
downloads. Use Cloudflare's cache analytics for request volume; the archive's number becomes "first
fetch, and re-fetch after a purge". Verify with `curl -sI https://<archive>/assets/<hash>`:
`cf-cache-status: MISS` on the first request, `HIT` afterwards.

`/tt/replay/{id}` is immutable per id but has no purge hook, so cache it with a short edge TTL
(a day) or leave it uncached; replays are small and far less hot than assets.

## Cosmetics and donations

Default items are added at startup when missing; edits made at `/admin/cosmetics` are kept, so disable
an item rather than expect it to be removed. Uploaded wheels cannot be used until an administrator
approves one there by creating an item for it.

For donator items, set the webhook URL in Ko-fi to `https://<site>/kofi` and copy its verification
token into `Archive__KofiVerificationToken`. A donation is matched by the supporter code in its
message (shown in the player's inventory), otherwise by the donor's linked Discord account.
Anything else is listed under unmatched donations for an administrator to link.

## Backup and restore

Files are the source of truth and are content-addressed; the database only indexes them.

```sh
sqlite3 /data/archive.db ".backup '/backups/archive-$(date +%F).db'"
rsync -a /data/storage/ /backups/storage/
```

Restore is: stop the service, put the database and `storage/` back, start. Practise this before
it matters — a single node with a single disk is the whole failure domain.

## Migration

The app runs `Database.Migrate()` at startup. That is fine for one instance; with more than one,
migrate out of band so two processes do not race the migration lock.

## Validation isolation

Time-trial simulation is synchronous and cannot be cancelled, so it runs in a separate process
with a wall clock (`Archive__ValidationTimeout`). Radpack and legacy-model uploads use the same
process. The archive refuses both when the validator is not configured rather than trusting the
client's claimed time or file contents. The Docker image publishes the validator to `/validator`
and sets `Archive__ValidatorPath`, so the compose stack needs no extra configuration; deployments
outside the image must point the variable at the built executable. A missing validator (or a
missing file at the configured path) is logged at startup.

## Moderation

Two roles exist, `User`, `Moderator` and `Admin`, stored as an integer in the `Users.Role`
column. A moderator may kick, ban, mute, unlist and relist another account's content; an admin may
also rename an account, set its password, change its role and erase it. A moderator cannot act on
an admin, and nobody can act on their own account.

**Bootstrapping the first admin** — run against the same archive volume, before or while the stack
is up:

```sh
docker compose run --rm archive --set-role alice admin
docker compose run --rm archive --list-roles
```

The command migrates the database first, so it works on a fresh volume before the server has ever
started. `--set-role <user> <role>` accepts `admin`, `Admin` or `2`; `--list-roles` prints every
account. An unparseable role prints the accepted names and exits 2.

### Chat commands

A lobby chat message starting with `/` is a staff-only command; a non-staff sender gets
"Unknown command." and the text is never relayed. Verbs: `kick`, `ban`, `mute` (a duration such as
`30m`, `7d`, `12h` selects the temporary form), `unban`, `unmute`, `unlist`, `relist`, `rename`,
`deleterequest`, `deletecancel`. `setpassword`, `setrole` and `deleteerase` are deliberately not
chat verbs: those changes belong on the website. A kick purges the target's recent chat and
disconnects their live connection.

### Ban and deletion semantics

A ban blocks the lobby, race admission and uploads but not website sign-in. A banned account's
`/auth/verify` reports `banned: true`, so the lobby refuses admission; the website's login and
security pages do not check `BannedUntil`. A `tempkick` (`KickedUntil`) blocks lobby admission for
a cooldown without blocking sign-in or uploads.

Account deletion is a grace-period sweep: `/account/deletion` requests it, `Archive__DeletionGracePeriod`
(default 30 days) elapses, and the hosted sweeper erases the account. Erasure removes the identity —
name, password, Discord link, sessions, ratings and time-trial replays — while published uploads
stay online under an anonymous `deleted-<id>` owner, so a stage or car another player saved keeps
working. The `User` row survives as a tombstone; no password, role, ban, mute or session remains.

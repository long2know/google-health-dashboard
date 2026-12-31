# Google Health Dashboard

A self-hosted, read-only dashboard for the [Google Health API](https://developers.google.com/health/). View 7, 30 or 90 days of steps, distance, active zone minutes, sleep, resting heart rate and heart rate variability. Missing readings stay blank. **Preview sample data** works before Google is configured and uses fictional data in the browser.

One Linux/amd64 container runs ASP.NET Core 11 and serves a TypeScript/React client built with Fluent UI. SQLite lives under `/data`. There is no separate database server, JavaScript runtime, Authentik dependency or AI provider. This is an independent project, not a Google product.

## Run with Docker Compose

1. Copy `docker-compose.yml` and `.env.example` to the server. Copy `.env.example` to `.env`, restrict it to the operator and set `DOCKER_DATA` to an absolute path.
2. Create the bind directory, writable by the configured UID and GID. With the sample defaults:

   ```sh
   sudo install -d -m 0700 -o 1000 -g 1000 /srv/docker/google-health-dashboard/data
   ```

3. Configure Google below, or leave the credentials blank to preview. Run:

   ```sh
   docker compose pull
   docker compose up -d --wait
   ```

The default image is `ghcr.io/long2know/google-health-dashboard:latest`. To pin a build, set `GOOGLE_HEALTH_DASHBOARD_PRODUCTION_IMAGE` to the image with `:sha-<full-commit-sha>` or `@sha256:<digest>`. The application listens on `3000` inside the container. Compose publishes `127.0.0.1:8940` by default; change `GOOGLE_HEALTH_DASHBOARD_HOST_PORT` or `GOOGLE_HEALTH_DASHBOARD_BIND_ADDRESS` as needed. `GET <mount>/api/version` reports the running version.

### Reverse proxy

The default address is **https://apps.long2know.com/google-health-dashboard/**. Include `deploy/nginx/google-health-dashboard.conf` inside the existing HTTPS `server` block. Preserve the mount in `proxy_pass` and do not put a second login in front of the app or its callback. For nginx running in another container, join both containers to a private network and use `http://google-health-dashboard:3000` instead of loopback.

`GOOGLE_HEALTH_DASHBOARD_BASE_URL` is the only public URL setting. A path such as `/google-health-dashboard` or `/` uses `https://apps.long2know.com` as its origin. For a different server, provide the complete external address, for example `https://example.org/apps/health` or `https://health.example.org/`. An HTTP URL is accepted only on loopback. Paths and OAuth redirects are resolved at startup, not during the client build. Recreate the container and update the authorized redirect URI after moving the app.

### Google sign-in

One **Continue with Google** flow signs in and requests read-only access. Users need a [personal Google account linked to Google Health](https://developers.google.com/health/about#account-support), not separate dashboard credentials. One Google Cloud project serves the installation.

1. [Enable Google Health API](https://console.cloud.google.com/apis/library/health.googleapis.com) and [configure the Google OAuth consent screen](https://developers.google.com/health/setup). Choose **External**. In Testing, add each permitted personal account as a test user. Configure `openid`, `email` and the three [Health read scopes](https://developers.google.com/health/scopes):

   ```text
   https://www.googleapis.com/auth/googlehealth.activity_and_fitness.readonly
   https://www.googleapis.com/auth/googlehealth.sleep.readonly
   https://www.googleapis.com/auth/googlehealth.health_metrics_and_measurements.readonly
   ```

2. In [Google Auth Platform → Clients](https://console.cloud.google.com/auth/clients), create or select a **Web application** client. Under **Authorized redirect URIs**, click **Add URI** and enter the exact public callback, including the mount and no trailing slash:

   ```text
   https://apps.long2know.com/google-health-dashboard/oauth/google/callback
   ```

   A client can list multiple exact callback URLs, not wildcards. For independent apps, consider separate Google Cloud projects: [revoking access](https://developers.google.com/identity/protocols/oauth2/web-server#tokenrevoke) on disconnect affects that user's grants across all clients in the project.

3. Set `GOOGLE_HEALTH_DASHBOARD_GOOGLE_CLIENT_ID` and `GOOGLE_HEALTH_DASHBOARD_GOOGLE_CLIENT_SECRET` in `.env`. For a new installation, run `openssl rand -hex 32` once and assign the 64-character output to `GOOGLE_HEALTH_DASHBOARD_ENCRYPTION_KEY`. Base64 keys from `openssl rand -base64 32` are also supported. Keep an existing key unchanged across upgrades and back it up separately from the database.
4. Set `GOOGLE_HEALTH_DASHBOARD_ALLOWED_EMAILS=alice@example.org,bob@example.org` for an exact, case-insensitive list of verified addresses, or `GOOGLE_HEALTH_DASHBOARD_ALLOWED_EMAILS=*` for **any eligible Google account**. Blank disables sign-in. An asterisk does not bypass Google's test-user limits or let users view each other's data.
5. Run `docker compose up -d --wait`. Open the public URL and authorize at least one category. Use **Reconnect Google Health** to change permissions or renew expired access.

Google's [Testing status expires Health refresh tokens after seven days](https://developers.google.com/identity/protocols/oauth2#expiration). Plan for reconnection during testing. For public distribution, follow Google's [launch and verification guidance](https://developers.google.com/health/developer-checklist), including the requirements for restricted scopes and your deployment's privacy policy.

## Sync and data handling

The server requests Google Health v4 daily rolls for activity and reconciled sleep and heart measurements. Sleep includes naps and is assigned to the day the session ends. The browser's time zone at sign-in determines today's date. A manual sync refreshes up to 90 days; the scheduled sync normally revisits the most recent seven days to catch corrections. Set `GOOGLE_HEALTH_DASHBOARD_SYNC_MINUTES` to 15–1440 (default `60`) or `0` for manual only. Failed reads leave the last successful charts visible with a status message.

The service stores each user's email, Google tokens, time zone, sync status and daily chart values in an encrypted record in `/data/google-health-dashboard.sqlite`. The record is bound to a hash of Google's stable account identifier. The key comes from the environment, not the SQLite database. `/data/keys` stores ASP.NET session-protection keys. Protect the volume and backups, and keep operator secrets out of source control. No Google token is sent to the React client.

**Sign out** ends the dashboard session, not the user's Google session or background sync. **Disconnect and delete data** removes the local record and requests revocation of Google's grant. It never modifies the source health history. If revocation fails, remove the dashboard from [Google Account connections](https://myaccount.google.com/connections). Removing someone from the allowlist stops access and sync but does not erase their record. Disconnect before removing an account if deletion is desired.

Use of data received from Google Health adheres to the [Google Health API Developer and User Data Policy](https://developers.google.com/health/policies/health-api-developer-user-data-policy), including its Limited Use requirements.

## Build locally

With .NET 11 SDK and Node 24 or newer:

```sh
(cd client && npm ci && npm run lint && npm test && npm run build)
dotnet restore --locked-mode
dotnet test -c Release --no-restore
GoogleHealthDashboard__BaseUrl=http://localhost:3000/google-health-dashboard \
  dotnet run --project GoogleHealthDashboard.Service -c Release --no-launch-profile
```

Open `http://localhost:3000/google-health-dashboard/`. Direct .NET runs use the `GoogleHealthDashboard__...` keys in the Compose service rather than reading `.env`. For local Google sign-in use the corresponding localhost callback in a development Google project. The test suite uses simulated Google responses, not real accounts.

To build and run the image locally without pulling from GHCR:

```sh
docker build --platform linux/amd64 -t google-health-dashboard:local .
GOOGLE_HEALTH_DASHBOARD_PRODUCTION_IMAGE=google-health-dashboard:local \
  GOOGLE_HEALTH_DASHBOARD_PULL_POLICY=never docker compose up -d --wait
```

The [publish workflow](.github/workflows/publish.yml) builds and tests on pull requests and `main`. On `main` it pushes the tested image to GHCR with commit and `latest` tags and checks anonymous pull access. GitHub initializes new container packages as private independently of source repository visibility. The package owner can change this once under [Package settings](https://github.com/users/long2know/packages/container/google-health-dashboard/settings) → **Change visibility** → **Public**.

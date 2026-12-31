# Google Health Dashboard

A self-hosted, read-only dashboard for the [Google Health API](https://developers.google.com/health/). View 7, 30 or 90 days of steps, distance, active zone minutes, sleep, resting heart rate and heart rate variability. Missing readings stay blank. **Preview sample data** works before Google is configured and uses fictional data in the browser.

One Linux/amd64 container runs ASP.NET Core 11 and serves a TypeScript/React client built with Fluent UI. SQLite lives under `/data`. There is no separate database server, JavaScript runtime, Authentik dependency or AI provider. This is an independent project, not a Google product.

**Already signed in but seeing “Google denied a read”?** Select the project that owns your OAuth client and [enable Google Health API](https://console.cloud.google.com/apis/library/health.googleapis.com). Granting all the permissions on the sign-in screen does **not** enable the API in Google Cloud. Wait a few minutes, then choose **Sync now**. There is no need to disconnect, delete data or replace the key.

## Run with Docker Compose

1. Copy `docker-compose.yml` and `.env.example` to the server. Copy `.env.example` to `.env`, restrict it to the operator and set `DOCKER_DATA` to an absolute path.
2. Create the bind directory, writable by the configured UID and GID. With the sample defaults:

   ```sh
   sudo install -d -m 0700 -o 1000 -g 1000 /srv/docker/google-health-dashboard/data
   ```

3. Follow [Google sign-in](#google-sign-in) below, or leave credentials blank to preview the app. Run these commands from the Compose directory:

   ```sh
   docker compose up -d --pull always --wait google-health-dashboard
   ```

The default image is `ghcr.io/long2know/google-health-dashboard:latest`. To pin a build, set `GOOGLE_HEALTH_DASHBOARD_PRODUCTION_IMAGE` to the image with `:sha-<full-commit-sha>` or `@sha256:<digest>`. The application listens on `3000` inside the container. Compose publishes `127.0.0.1:8940` by default; change `GOOGLE_HEALTH_DASHBOARD_HOST_PORT` or `GOOGLE_HEALTH_DASHBOARD_BIND_ADDRESS` as needed. `GET <mount>/api/version` reports the running version.

To upgrade or apply changes to `.env`, keep the existing `/data` bind mount and encryption key. Recreate just this service; a restart alone does not load changed environment variables:

```sh
docker compose up -d --pull always --force-recreate --wait google-health-dashboard
```

### Reverse proxy

The default address is **https://apps.long2know.com/google-health-dashboard/**. Include `deploy/nginx/google-health-dashboard.conf` inside the existing HTTPS `server` block. Preserve the mount in `proxy_pass` and do not put a second login in front of the app or its callback. For nginx running in another container, join both containers to a private network and use `http://google-health-dashboard:3000` instead of loopback.

For a shared Compose stack using `8932:3000`, set `GOOGLE_HEALTH_DASHBOARD_HOST_PORT=8932` if needed and use `proxy_pass http://127.0.0.1:8932;` in host nginx. Do **not** add `:8932` or `:3000` to the public redirect URI. Validate the configuration with `nginx -t` before reloading nginx.

`GOOGLE_HEALTH_DASHBOARD_BASE_URL` is the only public URL setting. A path such as `/google-health-dashboard` or `/` uses `https://apps.long2know.com` as its origin. For a different server, provide the complete external address, for example `https://example.org/apps/health` or `https://health.example.org/`. An HTTP URL is accepted only on loopback. Paths and OAuth redirects are resolved at startup, not during the client build. Recreate the container and update the authorized redirect URI after moving the app.

### Google sign-in

**Continue with Google** signs in and requests read-only access in one flow. The operator configures Google Cloud once for the installation. Each user needs to [sign in to the Google Health mobile app](https://developers.google.com/health/setup#link-google-health) with the same personal Google account first. Complete the Fitbit migration if prompted. Workspace accounts can manage the project, but cannot authorize personal Health data.

1. [Create or select a Google Cloud project](https://console.cloud.google.com/projectcreate). Keep the **same project** selected throughout the following steps.
2. In **APIs & Services → Library**, open [Google Health API](https://console.cloud.google.com/apis/library/health.googleapis.com) (`health.googleapis.com`) and click **Enable**. Confirm that it now shows **Manage** or appears in [Enabled APIs & services](https://console.cloud.google.com/apis/dashboard). This is not Google Fit or Cloud Healthcare API.
3. In [Google Auth Platform → Branding](https://console.cloud.google.com/auth/branding), click **Get Started** if prompted. Enter an app name, support email and contact email. Choose **External**. While publishing status is **Testing**, open [Audience → Test users](https://console.cloud.google.com/auth/audience), click **Add users** and add each personal Google account that will sign in.
4. In [Data Access](https://console.cloud.google.com/auth/scopes), choose **Add or remove scopes**. Select `openid`, `userinfo.email` (requested as `email`) and the following [Google Health read scopes](https://developers.google.com/health/scopes). Click **Update**, then **Save**. No write, location or Cloud Platform permission is required.

   ```text
   https://www.googleapis.com/auth/googlehealth.activity_and_fitness.readonly
   https://www.googleapis.com/auth/googlehealth.sleep.readonly
   https://www.googleapis.com/auth/googlehealth.health_metrics_and_measurements.readonly
   ```

5. In [Clients](https://console.cloud.google.com/auth/clients), select **Create client → Web application**, or edit an existing web client. Leave **Authorized JavaScript origins** blank for this app and leave the AI-powered agent option off. Under **Authorized redirect URIs**, click **Add URI** and enter the exact public callback, including the mount and no trailing slash:

   ```text
   https://apps.long2know.com/google-health-dashboard/oauth/google/callback
   ```

   A client can list multiple exact callback URLs, not wildcards. For independent apps, consider separate Google Cloud projects: [revoking access](https://developers.google.com/identity/protocols/oauth2/web-server#tokenrevoke) on disconnect affects that user's grants across all clients in the project.

6. Click **Create** or **Save**. Copy the **Client ID** and **Client secret** when shown. These identify the web app, not a personal Google password or API key. For a new installation only, generate a separate encryption key **on your server** with `openssl rand -hex 32`. Paste the output, not the command, into `.env`. Existing 32-byte Base64 keys from `openssl rand -base64 32` work too. Keep your original key and back it up separately from the database.
7. Set these five dashboard entries in `.env` next to your Compose file. Replace the examples with your values. Compose maps them to the `GoogleHealthDashboard__...` settings; no extra origin or proxy authentication variable is necessary.

   ```dotenv
   GOOGLE_HEALTH_DASHBOARD_BASE_URL=/google-health-dashboard
   GOOGLE_HEALTH_DASHBOARD_GOOGLE_CLIENT_ID=replace-with-web-client-id.apps.googleusercontent.com
   GOOGLE_HEALTH_DASHBOARD_GOOGLE_CLIENT_SECRET=replace-with-google-client-secret
   GOOGLE_HEALTH_DASHBOARD_ALLOWED_EMAILS=alice@example.org,bob@example.org
   GOOGLE_HEALTH_DASHBOARD_ENCRYPTION_KEY=replace-with-the-64-hex-characters
   ```

   `GOOGLE_HEALTH_DASHBOARD_ALLOWED_EMAILS` accepts a comma-separated, case-insensitive list of verified addresses or `*` for **any eligible Google account**. Blank disables sign-in. `*` does not bypass Google's test-user list or allow users to see one another's data.

8. Recreate the service as shown above. Open the **public** address, click **Continue with Google**, and grant at least one category. The first sync starts automatically. Use **Sync now** to retry, or **Reconnect Google Health** in the account menu to change permissions or renew expired access.

Google's [Testing status expires Health refresh tokens after seven days](https://developers.google.com/identity/protocols/oauth2#expiration). Plan for reconnection during testing. For public distribution, follow Google's [launch and verification guidance](https://developers.google.com/health/developer-checklist), including the requirements for restricted scopes and your deployment's privacy policy.

## Using the dashboard

Choose **System**, **Light** or **Dark** in the header. System follows live changes to the device theme. Light and Dark are remembered in this browser when local storage is available. On small screens the three choices use monitor, sun and moon icons. Cards reflow as the window changes size; select one to see its trend, choose a date range, and explore individual days with touch, the pointer or arrow keys.

The server requests Google Health v4 daily rollups for activity and reconciled sleep and heart measurements. Sleep includes naps and is assigned to the day the session ends. The browser's time zone at sign-in determines today's date. An on-demand sync refreshes up to 90 days. A scheduled sync normally revisits the most recent seven days to catch corrections. Set `GOOGLE_HEALTH_DASHBOARD_SYNC_MINUTES` to 15–1440 (default `60`) or `0` to disable scheduled sync.

## Sync history and troubleshooting

Open **Sync history** beside **Sync now** to see your last 20 attempts, newest first. It shows when each attempt started, whether it was on demand (including after sign-in) or scheduled, elapsed time, and counts of successes, partial syncs and failures. Select **Issues only** to find failures even after a successful retry. Each issue lists the operation, HTTP status if available and a safe reason code. History starts with the first sync on version 0.2.0 or later.

If Google denies an individual metric, the dashboard keeps its previous values and updates permitted metrics. A partial sync does not move the last full sync time. A project-wide failure keeps the last successful charts. Fix the cause, then choose **Sync now**.

| Symptom | What to do |
| --- | --- |
| Sign-in works but reads fail with `403 SERVICE_DISABLED` or “Google denied a read” | In the **OAuth client's project**, [enable Google Health API](https://console.cloud.google.com/apis/library/health.googleapis.com). OAuth consent and API enablement are separate. Wait a few minutes and sync again. |
| `MISSING_OAUTH_SCOPE` or `ACCESS_TOKEN_SCOPE_INSUFFICIENT` | Check [Data Access](https://console.cloud.google.com/auth/scopes), then use **Reconnect Google Health** to approve the affected categories. |
| `ACCOUNT_NOT_LINKED` | Sign into the Google Health mobile app with the same personal Google account. Complete setup or [migrate Fitbit](https://support.google.com/fitbit/answer/14237024), then sync again. |
| `redirect_uri_mismatch` | Check the exact external scheme, host, mount and `/oauth/google/callback` path in the web client. Do not include the Docker port or a trailing slash. |
| Sign-in unavailable or account denied | Check all four credential/access settings, the dashboard email allowlist, and Google's **Audience → Test users**. Recreate the container after an `.env` change. |
| Container exits with an `EncryptionKey` error | Use a 32-byte key (64 hex characters or Base64). Hex requires 0.1.1 or newer. Use the original key for an existing database. |
| `RECONNECT_REQUIRED`, `RATE_LIMIT_EXCEEDED` or `TIMEOUT` | Reconnect for expired access. For a rate limit or timeout, wait and retry rather than repeatedly signing in. |

For the operator, sign-in failures and failed sync operations also produce warnings in the container logs:

```sh
docker compose logs --since 1h --timestamps google-health-dashboard
```

Sync warnings identify the trigger, outcome, operation, status, reason and duration without email addresses, tokens, readings or Google's raw response. There is no public diagnostics endpoint or external analytics service. The container health probe checks that the web service responds, not that a user's Google permissions are working.

## Sync and data handling

The service stores each user's email, Google tokens, time zone, recent sync history and daily chart values in an encrypted record in `/data/google-health-dashboard.sqlite`. The record is bound to a hash of Google's stable account identifier. The key comes from the environment, not the SQLite database. `/data/keys` stores ASP.NET session-protection keys. Protect the volume and backups, and keep operator secrets out of source control. No Google token is sent to the React client.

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

The [publish workflow](.github/workflows/publish.yml) builds and tests on pull requests and `main`. On `main` it pushes the tested image to GHCR with commit and `latest` tags and checks anonymous pull access. The [dashboard package](https://github.com/long2know/google-health-dashboard/pkgs/container/google-health-dashboard) is public; pulling it does not require a registry login.

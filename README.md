# Health Dashboard

A self-hosted dashboard for [Google Health](https://developers.google.com/health/), with optional [Withings measurements](#connect-withings), [Endurain workouts](#connect-endurain) or [Strava imports](#strava-imports), and a [private step leaderboard](#step-leaderboard). Explore **Today**, **Fitness**, **Sleep** and **Health** with customizable cards, [workouts and route maps](#workouts-and-route-maps), and 7-, 30-, 90- and 365-day trends. The dashboard reads your data without modifying it. Save goals, layouts and optional manual readings on your server. **Preview sample data** uses fictional data in the browser and saves nothing to the server.

One Linux/amd64 container runs ASP.NET Core 11 and serves a TypeScript/React client built with Fluent UI. SQLite lives under `/data`. There is no separate database server, JavaScript runtime, Authentik dependency or AI provider. This is an independent project, not a Google product.

**Already signed in but seeing “Google denied a read”?** Select the project that owns your OAuth client and [enable Google Health API](https://console.cloud.google.com/apis/library/health.googleapis.com). Granting all the permissions on the sign-in screen does **not** enable the API in Google Cloud. Wait a few minutes, then choose **Sync now**. There is no need to disconnect, delete data or replace the key.

## Upgrade from google-health-dashboard

Version 0.7.0 renames the service, image and default URL. **Do not disconnect or generate a new encryption key.** Leave the existing database, session keys and any SQLite sidecar files together.

1. In [Google Auth Platform → Clients](https://console.cloud.google.com/auth/clients), open the existing **Web application** client. Under **Authorized redirect URIs**, select **Add URI**, enter `https://apps.long2know.com/health-dashboard/oauth/google/callback` and save. Keep the old URI until the new one works. To rename the consent screen, change **App name** under [Branding](https://console.cloud.google.com/auth/branding). Do not create a second Google client.
2. Stop the old service using its original Compose file: `docker compose stop google-health-dashboard`. Back up its `/data` directory. Replace just that service with the new `health-dashboard` definition from `docker-compose.yml`, including the updated health probe `HealthDashboard.Service.dll`. Use `ghcr.io/long2know/health-dashboard:latest`. Do not run the two containers against the same database.
3. Keep the exact existing bind mount and encryption key. With the supplied Compose file and the previous default directory, set these in the same `.env` as `DOCKER_DATA`:

   ```dotenv
   HEALTH_DASHBOARD_BASE_URL=/health-dashboard
   HEALTH_DASHBOARD_DATA_DIR=${DOCKER_DATA}/google-health-dashboard/data
   ```

   A custom stack can keep its current `…:/data` line. The service opens `google-health-dashboard.sqlite` in place when `health-dashboard.sqlite` doesn't exist. Its first write separates the old encrypted account into metadata and encrypted daily records in a single transaction. Restore the backup before downgrading. New installations use `health-dashboard.sqlite`.

   The new Compose variables start with `HEALTH_DASHBOARD_`. Existing `GOOGLE_HEALTH_DASHBOARD_` credentials, allowlist, key, timeouts, port, bind address, UID, GID and Endurain settings also work. In custom Compose files change `GoogleHealthDashboard__BaseUrl` to `HealthDashboard__BaseUrl: /health-dashboard`; other `GoogleHealthDashboard__...` keys are still accepted. Leave provider-specific `Google` sections in place.
4. Update the nginx location to `/health-dashboard/` using `deploy/nginx/health-dashboard.conf`, keeping your existing upstream port. Check and reload nginx. Run `docker compose up -d --pull always --wait health-dashboard`. Open **https://apps.long2know.com/health-dashboard/**. Sign in on the new path with the same account; existing provider grants can be reused. Check your saved widgets and **Sync history**, then [import older history](#import-older-history) or [connect Withings](#connect-withings).

## Run with Docker Compose

1. Copy `docker-compose.yml` and `.env.example` to the server. Copy `.env.example` to `.env`, restrict it to the operator and set `DOCKER_DATA` to an absolute path.
2. Create the bind directory, writable by the configured UID and GID. With the sample defaults:

   ```sh
   sudo install -d -m 0700 -o 1000 -g 1000 /srv/docker/health-dashboard/data
   ```

3. Follow [Google sign-in](#google-sign-in) below, or leave credentials blank to preview the app. Run these commands from the Compose directory:

   ```sh
   docker compose up -d --pull always --wait health-dashboard
   ```

The default image is `ghcr.io/long2know/health-dashboard:latest`. To pin a build, set `HEALTH_DASHBOARD_PRODUCTION_IMAGE` to the image with `:sha-<full-commit-sha>` or `@sha256:<digest>`. The application listens on `3000` inside the container. Compose publishes `127.0.0.1:8940` by default; change `HEALTH_DASHBOARD_HOST_PORT` or `HEALTH_DASHBOARD_BIND_ADDRESS` as needed. `GET <mount>/api/version` reports the running version.

To upgrade or apply changes to `.env`, keep the existing `/data` bind mount and encryption key. Recreate just this service; a restart alone does not load changed environment variables:

```sh
docker compose up -d --pull always --force-recreate --wait health-dashboard
```

### Reverse proxy

The default address is **https://apps.long2know.com/health-dashboard/**. Include `deploy/nginx/health-dashboard.conf` inside the existing HTTPS `server` block. Preserve the mount in `proxy_pass` and do not put a second login in front of the app or its callback. For nginx running in another container, join both containers to a private network and use `http://health-dashboard:3000` instead of loopback.

For a shared Compose stack using `8932:3000`, set `HEALTH_DASHBOARD_HOST_PORT=8932` if needed and use `proxy_pass http://127.0.0.1:8932;` in host nginx. Do **not** add `:8932` or `:3000` to the public redirect URI. Validate the configuration with `nginx -t` before reloading nginx.

`HEALTH_DASHBOARD_BASE_URL` is the only public URL setting. A path such as `/health-dashboard` or `/` uses `https://apps.long2know.com` as its origin. For a different server, provide the complete external address, for example `https://example.org/apps/health` or `https://health.example.org/`. An HTTP URL is accepted only on loopback. Paths and OAuth redirects are resolved at startup, not during the client build. Recreate the container and update the authorized redirect URI after moving the app.

### Google sign-in

**Continue with Google** signs in and requests read-only access in one flow. The operator configures Google Cloud once for the installation. Each user needs to [sign in to the Google Health mobile app](https://developers.google.com/health/setup#link-google-health) with the same personal Google account first. Complete the Fitbit migration if prompted. Workspace accounts can manage the project, but cannot authorize personal Health data.

1. [Create or select a Google Cloud project](https://console.cloud.google.com/projectcreate). Keep the **same project** selected throughout the following steps.
2. In **APIs & Services → Library**, open [Google Health API](https://console.cloud.google.com/apis/library/health.googleapis.com) (`health.googleapis.com`) and click **Enable**. Confirm that it now shows **Manage** or appears in [Enabled APIs & services](https://console.cloud.google.com/apis/dashboard). This is not Google Fit or Cloud Healthcare API.
3. In [Google Auth Platform → Branding](https://console.cloud.google.com/auth/branding), click **Get Started** if prompted. Enter an app name, support email and contact email. Choose **External**. While publishing status is **Testing**, open [Audience → Test users](https://console.cloud.google.com/auth/audience), click **Add users** and add each personal Google account that will sign in.
4. In [Data Access](https://console.cloud.google.com/auth/scopes), choose **Add or remove scopes**. Select `openid`, `userinfo.email` (requested as `email`) and the following [Google Health read scopes](https://developers.google.com/health/scopes). Click **Update**, then **Save**. No write or Cloud Platform permission is required. Location is optional and only used for [workout maps](#workouts-and-route-maps).

   ```text
   https://www.googleapis.com/auth/googlehealth.activity_and_fitness.readonly
   https://www.googleapis.com/auth/googlehealth.sleep.readonly
   https://www.googleapis.com/auth/googlehealth.health_metrics_and_measurements.readonly
   ```

5. In [Clients](https://console.cloud.google.com/auth/clients), select **Create client → Web application**, or edit an existing web client. Leave **Authorized JavaScript origins** blank for this app and leave the AI-powered agent option off. Under **Authorized redirect URIs**, click **Add URI** and enter the exact public callback, including the mount and no trailing slash:

   ```text
   https://apps.long2know.com/health-dashboard/oauth/google/callback
   ```

   A client can list multiple exact callback URLs, not wildcards. For independent apps, consider separate Google Cloud projects: [revoking access](https://developers.google.com/identity/protocols/oauth2/web-server#tokenrevoke) on disconnect affects that user's grants across all clients in the project.

6. Click **Create** or **Save**. Copy the **Client ID** and **Client secret** when shown. These identify the web app, not a personal Google password or API key. For a new installation only, generate a separate encryption key **on your server** with `openssl rand -hex 32`. Paste the output, not the command, into `.env`. Existing 32-byte Base64 keys from `openssl rand -base64 32` work too. Keep your original key and back it up separately from the database.
7. Set these five dashboard entries in `.env` next to your Compose file. Replace the examples with your values. Compose maps them to the `HealthDashboard__...` settings; no extra origin or proxy authentication variable is necessary.

   ```dotenv
   HEALTH_DASHBOARD_BASE_URL=/health-dashboard
   HEALTH_DASHBOARD_GOOGLE_CLIENT_ID=replace-with-web-client-id.apps.googleusercontent.com
   HEALTH_DASHBOARD_GOOGLE_CLIENT_SECRET=replace-with-google-client-secret
   HEALTH_DASHBOARD_ALLOWED_EMAILS=alice@example.org,bob@example.org
   HEALTH_DASHBOARD_ENCRYPTION_KEY=replace-with-the-64-hex-characters
   ```

   `HEALTH_DASHBOARD_ALLOWED_EMAILS` accepts a comma-separated, case-insensitive list of verified addresses or `*` for **any eligible Google account**. Blank disables sign-in. `*` does not bypass Google's test-user list or allow users to see one another's data.

8. Recreate the service as shown above. Open the **public** address, click **Continue with Google**, and grant at least one category. The first sync starts automatically. Signing in to the same account in another browser uses the existing server connection, time zone and import progress without starting another sync. Use **Sync now** to refresh, or **Reconnect Google Health** in the account menu to change permissions or renew expired access.

Google's [Testing status expires Health refresh tokens after seven days](https://developers.google.com/health/setup#token-behavior-during-testing). For an eligible [limited personal deployment](https://developers.google.com/identity/protocols/oauth2/production-readiness/restricted-scope-verification#exceptions), use an explicit email allowlist, set the project's Audience to **In production**, and reconnect once for a new grant. The dashboard renews access automatically; revocation or expiration can still require consent. Publishing the repository or Docker image does not change your OAuth audience. For public distribution, follow Google's [launch and verification guidance](https://developers.google.com/health/app-verification), including the requirements for restricted scopes and your deployment's privacy policy.

### Optional Google data

The original three permissions still cover activity, workout summaries, sleep, heart rate, vitals, weight, body measurements and [automatic estimates](#automatic-estimates). Longer Google history requires no extra Google scope. Withings is separate and optional.

For additional widgets, the operator first adds the desired scopes in **Data Access** in the same project. Open **Account → Profile → Google Health** to see which permissions are shared. Select the additional categories you want to request or keep, then choose **Reconnect Google Health** and approve Google's prompt. Changing a checkbox alone does not change your Google permissions. If Google rejects an optional scope in your project, leave that category unchecked. Existing Google grants can be revoked under [Google Account connections](https://myaccount.google.com/connections).

| Optional category | Scope under `https://www.googleapis.com/auth/` | What is read |
| --- | --- | --- |
| Workout routes | `googlehealth.location.readonly` | Restricted. Recorded GPS and exercise samples when you open a workout or choose map previews. Also requires Activity. |
| Food & water | `googlehealth.nutrition.readonly` | Daily and meal-category energy, carbohydrate, protein, fat, fiber and water totals. No food names or notes. Availability varies by Google project and account. |
| Mindfulness | `googlehealth.mindfulness.readonly` | Recorded sessions and pauses. This stream alone uses [v4beta](https://developers.google.com/health/data-types/mindfulness); its availability and format may change. |
| ECG | `googlehealth.ecg.readonly` | Recording dates for counts, not waveforms or interpretations. |
| Irregular rhythm | `googlehealth.irn.readonly` | Notification dates for counts, not alert windows or medical device details. |

## Using the dashboard

**Bookmark a view:** Today, Fitness, Sleep, Health, the full workout log and Profile have their own paths (`/today`, `/fitness`, `/sleep`, `/health`, `/fitness/workouts`, `/profile`) under the configured mount. For example, `/health-dashboard/sleep?date=2026-12-29&metric=mainSleepMinutes&range=30` opens a 30-day sleep trend ending on that date. Leave out `date` to follow today. A link opens only data available to the signed-in account.

Back, Forward and refresh restore the selected view, chart range and source, workout calendar, filters, page and details. Old `?panel=profile` links open the Profile page. You can also bookmark panels such as **Customize** and **Sync history**. Browser Back closes a panel you opened in the dashboard. Sign-in returns to the selected view when tab storage is available. Form drafts, provider credentials and leaderboard invite codes are never part of dashboard links.

Choose **System**, **Light** or **Dark** in the header. System follows live changes to the device theme. Light and Dark are remembered in this browser when local storage is available. On small screens the three choices use monitor, sun and moon icons. Cards reflow as the window changes size; select one to see its trend, choose a date range, and explore individual days with touch, the pointer or arrow keys.

**Live updates** is on by default. A visible, signed-in dashboard checks the server for changes every 15 seconds when idle and on returning to the tab. It reloads saved readings when a sync changes or the account's local date rolls over. **Refresh** reads the latest dashboard from this server immediately. Neither starts a provider sync. The switch is remembered in this browser; turning it off does not stop the server schedule or progress updates for an active sync or an open **Sync history** panel.

Use the arrows or calendar to select a day. Each tab uses that date, including its trailing charts. On phones, switch tabs in the bottom bar. **All metrics** searches the complete catalog and opens a trend without changing the pinned cards. **Customize** adds, removes and reorders cards independently for each tab. Existing selections stay in place. **Restore default metrics** loads the new defaults for that tab; then choose **Save dashboard**.

On **Today**, your first three cards appear beside the progress ring. Switch rings with the dots underneath: estimated weekly cardio when a target and data are available, your primary goal, or seven-day Active Zone Minutes. To set a weekly goal, expand **Customize → Primary goal, activity hours & measurements**. Otherwise the cardio ring uses the four-week baseline. **Log** opens manual readings, **Workouts** opens your activity history and **Data** searches the catalog. **This week’s best days** ranks only your own recorded days since Monday, never other users.

Choose **Customize → Measurement units** for metric (km, m, kg) or imperial (mi, ft, lb). The **km / mi** switch on workouts changes the same account preference. This also updates pace, speed, elevation, distance goals, charts, individual weigh-ins and manual mass inputs. Stored kilograms and meters, BMI and clinical units such as mmHg and m/s for pulse wave velocity don't change.

**Body trends:** Select weight, fat, muscle, bone, water, lean mass, BMI, waist or visceral fat index. Gray shows daily readings; blue shows a trailing average, not a forecast. Choose **Smoothing → 7 days** (default), **14 days**, **30 days** or **Off**. The setting applies to body charts and their 90-day cards and is saved per account. The chart range controls the visible dates, not the averaging window. The selected source is applied first; the period average, count and card headline still use the daily values.

Each moving average needs at least two recorded dates in the window ending on that day, including the day itself. Earlier history can contribute to the first displayed average. Missing days aren't zero or new measurements. The trend connects readings at most a week apart and breaks when their windows no longer overlap. When the latest connected stretch spans at least a week, the rate is the difference between its last and first averages divided by elapsed days and multiplied by seven. Percentage metrics use **percentage points per week**.

The **Sleep** tab opens with tracked sleep, the score or local index, goal progress and the stage timeline. Google’s short awakenings appear on a separate amber lane when recorded; they can overlap stages and do not increase the awake total. Restlessness is shown only when explicitly reported. **Fitness** and **Health** include comparison charts; a local personal range is the min–max of at least seven readings from the prior 30 days, excluding the selected day. It is not a clinical range or Google's own baseline.

### Step leaderboard

**Today → Step leaderboard** starts with just you. Google's [Friends & family leaderboard](https://support.google.com/googlehealth/answer/14237026) is a feature of its app, not part of the [Google Health API permissions](https://developers.google.com/health/scopes). Reconnecting does not import friends or their totals. Create a board, choose a nickname, confirm sharing and send the invite code privately. Each friend must be allowed on this server, sign in with Google Activity access and choose **Join board**. Anyone with access to this dashboard and the code can join. Use **Leave board** to stop sharing.

Members see nicknames, totals from Google daily steps, recorded day counts and ranks for this week (since Monday), last week and the past seven days. Emails, individual dates' readings, workouts and other measurements aren't shared. Missing days don't count as zeros; equal totals tie. The date windows follow the viewer's dashboard calendar.

### Import older history

Open **Sync history** (or **Fitness → Manage history**). The first Google import starts 90 days back. Choose a **Google Health import start** between January 1, 1970 and today, then **Apply date and sync**. The start stays fixed as new days arrive. Withings and Endurain follow Google by default. For an independent date, uncheck **Use Google Health start date** on that source, pick a date and sync it.

**Import dates are not retention limits.** The dashboard keeps imported readings, manual entries, workouts and links as they age. Moving the start forward doesn't erase older records; the dashboard calendar still reaches them. Provider corrections and deletions still apply when those dates are checked. Removing access, replacing a source or explicitly disconnecting can remove its local data. Upgrading preserves saved checkpoints. If a previous version removed older records, choose an earlier start to fetch what the provider still has.

Google checks recent dates first. It works backwards through missing history, prioritizing 14-day workout batches, then importing other metrics in batches of up to 28 days. The [Google Health API](https://developers.google.com/health/endpoints#query-historical-data) permits history before the app was connected. Limits of 14 and 90 days apply to individual aggregation requests, not the lifetime of your account. Exercise and sleep can return multiple pages of up to 25 sessions.

**Sync now** and scheduled runs recheck today plus the previous **7 calendar days** by default, then fill missing history. A Friday refresh includes last Friday (eight dates total). The recent check never starts before a source's import start. The server uses the account's time zone and Google's civil dates for daily summaries.

Use **Sync history → Regular sync lookback** to set 0–30 prior days for Google, Withings and active Endurain connections. `0` checks today only, `2` restores the previous Google and Withings overlap. **Use server default** removes your override. Saving changes the next regular sync without changing import dates, clearing history or starting a new job. Strava receives files or deliveries instead of polling.

With the included Compose file, `HEALTH_DASHBOARD_SYNC_LOOKBACK_DAYS` sets the server default (`7`); custom stacks use `HealthDashboard__SyncLookbackDays`. This is independent of `HEALTH_DASHBOARD_SYNC_MINUTES` (15–1440, default `60`, or `0` for manual sync only). Recreate the container after environment changes.

**Recent imports** shows the source, requested dates, start/end times and result of each run. A Google check covers one metric on one date, even if there was no reading. Expand the metric count to see the days checked per metric. **Complete** means the selected range is checked, not just that a single pass succeeded. Adding earlier dates or more permissions increases the total number of checks and can lower the percentage.

- **Stop** cancels only that source's active job, keeps committed batches and pauses its automatic sync until the next manual sync. Closing the browser does not stop a job.
- **Resume** continues missing checks or the saved activity cursor. A server interruption leaves checkpoints available. Google imports continue across time-bounded passes while making progress. Rate limits, access errors and a pass that can't advance can stop continuation.
- **Re-sync** checks the saved range again for one source. Existing readings remain available until successful replacements arrive. Repeating an import updates existing days and activities rather than appending duplicates. **Recheck workouts** refreshes older workouts without resetting the other Google metrics.

In **Fitness → All workouts**, use year, month and activity filters or page through the log. The coverage dates describe successful reads, not how many days included sessions. If a workout was corrected or added to Google outside the configured lookback, use **Recheck workouts**. This requests older exercise summaries again, not a reset of other history. Routes and chart samples are still loaded on demand.

### Choose data sources

Open **Account → Profile**. **Google Health** is currently the only available primary health provider and Google sign-in is still required. Withings is independent. Under **Additional workouts**, choose **None**, **Endurain** or **Strava imports**, then **Save sources**. This is an account setting, not a browser preference.

Existing Endurain connections stay selected on upgrade. Only one extra workout source contributes to your calendar and totals at a time. Switching pauses the previous source and hides its workouts without deleting them. Switching away from Strava revokes its delivery key. Choose the source again to see or remove its saved imports.

### Strava imports

Select **Strava imports** in Profile. No Strava developer application, password, browser session or Endurain server is required. This is an import of your own exported summaries, not a connection to Strava’s website or API. **Sync now** does not fetch Strava data.

1. Unzip your [Strava account export](https://support.strava.com/en-us/articles/15401919-how-do-i-export-my-strava-data) locally. Select the English **activities.csv** file, not the ZIP. Alternatively select an [Agent Automation activity list](https://github.com/long2know/agent-automation/blob/main/shared/fitness.ts) as JSON.
2. Choose **Import workouts**. Uploads are limited to 8 MiB and 20,000 rows. Split larger exports into smaller files, repeating the CSV header. Dates in the English CSV are read as UTC. The second `Distance` column contains meters; a lone display column has ambiguous units and is ignored.
3. See **Fitness → All workouts** for Strava-only and matched Google + Strava activities. Matching uses a saved Strava link or a unique match by time, sport and consistent measurements. The Google workout keeps its ID and charts. Strava-only entries show a summary and a **View on Strava** link. Use **Edit links** or **Keep separate** on the Google workout to override a match.

The JSON format is an array. Keep IDs as strings, include the UTC offset on `start`, and use meters for `distance` and `elevation` and seconds for `duration`:

```json
[
  {"stravaId":"1234567890","title":"Morning run","type":"Run","start":"2026-12-27T08:15:00Z","distance":5100,"duration":1700,"elevation":42}
]
```

**Automatic delivery:** In **Profile → Strava imports → Automatic delivery**, choose **Create delivery key**. Copy the key when shown. It allows adding or updating Strava summaries for this account, not reading data, deleting records or signing in. Replacing or revoking the key invalidates the old one immediately.

In [Agent Automation](https://github.com/long2know/agent-automation), add an HTTPS webhook connection with the displayed URL and **Bearer** authentication. Put the key only in the connection’s token field. For your staged exports, use a `strava.listActivities` tool step with ID `activities`, then a **Notify** step with that webhook connection as its channel and `{{activities}}` as its message. Use small pages: Notify accepts at most 16,000 characters. Schedule delivery in the sending application. This does not require an AI step.

The receiver at `<mount>/api/strava/inbox` accepts authenticated `HEAD` for a connection check and `POST` with `Content-Type: application/json` and `Authorization: Bearer <delivery key>`. Send a JSON array or Agent Automation’s `{"message":"<JSON array>"}` envelope, up to 128 KiB per request. A `204` acknowledges success. Empty lists are harmless. A partial delivery never removes missing workouts. For larger file uploads, use the updated [nginx example](deploy/nginx/health-dashboard.conf) or set `client_max_body_size 8m` for the dashboard location.

The dashboard stores only encrypted summaries, not uploaded files, notes or GPS tracks. Repeating an ID updates the saved workout. A malformed batch or conflicting copies of an ID in the same file are rejected together. **Remove Strava imports** clears these summaries and revokes delivery without removing Google workouts, saved manual links or originals. **Live updates** picks up new deliveries without a browser refresh.

### Other health providers (research only)

These are **not active integrations**. A Google-independent primary provider will require separating sign-in from Google Health consent, keeping per-source history and mapping provider-specific measurements without duplicating daily totals or treating different readiness scores as interchangeable.

| Provider | Practical path |
| --- | --- |
| [Oura](https://cloud.ouraring.com/v2/docs) | OAuth and the cloud API fit the existing server. Start with daily sleep, readiness, heart rate, activity and workouts; use paged history and refresh-token rotation. Gen3 and later require [active membership](https://support.ouraring.com/hc/en-us/articles/4415266939155-The-Oura-API). |
| [Apple Health / Fitness](https://developer.apple.com/documentation/healthkit/reading-data-from-healthkit) | An iPhone HealthKit companion could send changes and deletions, including supported Apple Watch workouts and activity summaries. [Health XML export](https://support.apple.com/guide/iphone/share-your-health-data-iph5ede58c3d/ios) is a manual alternative. Sign in with Apple does not grant HealthKit access. |
| [Samsung Health](https://developer.samsung.com/health/blog/en/accessing-samsung-health-data-through-health-connect) | Use an Android companion with Health Connect permissions, including separate permissions for [older history](https://developer.android.com/health-and-fitness/health-connect/read-data) and background reads. The richer [Samsung Health Data SDK](https://developer.samsung.com/health/data/guide/app-verification.html) needs partner approval for public distribution. |

If keeping Google as the primary is acceptable, its [mobile app can already upload permitted Apple Health and Health Connect records](https://developers.google.com/health/data-management/sync/local-datastores) to the Google Health API. The available metrics and historical depth depend on what the phone shares. Other server-side candidates include [Garmin Connect Personal](https://developer.garmin.com/gc-developer-program/overview/) for the owner's own health data and FIT files, and [Polar AccessLink](https://www.polar.com/accesslink-api/) for OAuth-based training and daily activity.

### Connect Withings

Google sign-in remains the dashboard login. Withings is an independent, read-only source. No Android exporter, APK, Health Connect bridge, Drive access or webhook is needed.

1. Register an application for the public API in the [Withings developer dashboard](https://developer.withings.com/dashboard/). The [API plan](https://developer.withings.com/developer-guide/v3/withings-solutions/withings-api-plans/) describes account eligibility. Set the callback URL to the exact one shown under **Profile → Withings**, by default `https://apps.long2know.com/health-dashboard/oauth/withings/callback`. This is an OAuth callback, not a notification endpoint.
2. Set `HEALTH_DASHBOARD_WITHINGS_CLIENT_ID` and `HEALTH_DASHBOARD_WITHINGS_CLIENT_SECRET` in the server's `.env`. The supplied Compose service maps those to `HealthDashboard__Withings__ClientId` and `HealthDashboard__Withings__ClientSecret` under `environment`; include both mappings in custom stacks. Recreate the service. Do not put secrets in a URL or the web client.
3. In **Profile**, choose **Connect Withings** and authorize `user.metrics`. After the redirect, the first import starts automatically. Subsequent imports run alongside Google sync with independent progress and errors. Check **Profile** for the last successful sync or reconnect there if a grant expired.
4. **Health → Withings readings** shows the selected day and up to 30 prior days. Choose another date to explore older readings. Select a trend icon to chart a metric, **Customize** to pin it or **Body composition by region → Scan** to compare individual scans. Upgrading from 0.7 moves cached readings into a separate encrypted history. The next sync checks previously imported dates once for additional fields; keep the same key and `/data` directory.

**Daily reconciliation:** weight, height and fat percentage prefer the latest available Withings reading of each kind, otherwise Google's daily value. A weight mirrored to Google is not counted as another weigh-in. Blood pressure uses the latest complete systolic/diastolic pair from one group. Manual blood pressure, bone mass and water mass take precedence for that date until cleared. The trend's **Source** selector lets you inspect each source separately without changing the original readings.

The server reads measurement groups (`category=1`, not goals) from [Measure – Getmeas](https://developer.withings.com/openapi.yaml). It scales `value × 10^unit`, keeps the local measurement time and model when available and separates these types:

| Measurements | Withings type IDs |
| --- | --- |
| Weight, height, fat-free mass, fat %, fat mass, muscle, water and bone mass | 1, 4, 5, 6, 8, 76, 77, 88 |
| Extracellular and intracellular water, visceral fat index, basal metabolic rate and metabolic age | 168, 169, 170, 226, 227 |
| Regional fat-free, fat and muscle mass | 173, 174, 175, by position (right/left arms 2/3, left/right legs 10/11, torso 12) |
| Diastolic and systolic pressure, pulse, pulse wave velocity, vascular age | 9, 10, 11, 91, 155 |
| Left/right foot nerve health, combined nerve health, nerve response, electrochemical skin conductance | 158, 159, 167, 196, 229 |
| Temperature, SpO₂, body and skin temperature, VO₂ max, glucose | 12, 54, 71, 73, 123, 182 |

Muscle, bone and water percentages use `100 × mass / weight` **from the same weigh-in**, as does body fat when type 6 is absent. Water overlaps other tissues; it isn't fluid intake. Visceral fat is an index, not a weight or percentage. Nerve readings are individual provider values, not a reconstruction of the app's confirmed monthly result. The API does not specify a display unit for type 229.

What you see in the mobile app can exceed what the [device and API plan](https://developer.withings.com/developer-guide/v3/data-api/all-available-health-data/) share. Several measurements, including regional composition, vascular age, pulse wave velocity and nerve scores, are marked **Advanced Biomarkers**. PWV is region-dependent. The [Body Scan guide](https://developer.withings.com/developer-guide/v3/data-api/all-available-health-data-body-scan/) includes 158/159 but the general filter list omits them. If rejected, the importer retries without those types; if advanced access is denied it tries core measurements and reports limited access in Profile. It does not generate scores for missing fields.

**Disconnect Withings** removes the local grant and Withings imports, attempts revocation and leaves Google, Endurain and manual data intact.

<details>
<summary>What the Withings Android app does with these readings</summary>

Static inspection of Withings 26.50.1 (202612100), APKM SHA-256 `4e59d5b241f4cad2f53a8b84fde3c6a548f0a0c0a8e94719c9e433c3e94dde97`, base APK SHA-256 `5061f0b636bc29d95dcf7e25c852d5ae82537368eaf63e989e60611faad51a82`. REA inventoried the package (`ev_bedc80be8359d353d66ee2ab561b7edcb139a0017a9383f82532c83788dbd9f8`). Its archive coverage was partial. The observations below are direct static reads of the manifest, resources and DEX instructions, not execution or live account observations.

- `Measure` accepts a service measurement's type, unit, value and limb position. `ar00.e` in `classes3.dex` prepares those fields for local storage. `LimbPosition`, `SegmentalBodyCompositionMeasureType` and `qp2.m` distinguish a region by both type and position. `c43.emit` in `classes4.dex` calculates muscle and fat percentages from the same group.
- `CardioScore` and `r3d.y` in `classes.dex` look up dated values. `k83.invokeSuspend` reads **Heart Age** (internal type 271), **Cardio Responsiveness** (272) and **Cardio Efficiency** (273) separately from vascular age and PWV. These are not documented Getmeas filters. The traced screens consume the values; they do not establish how a device or service produced them. Enter the displayed values in **Today → Log → Withings app**. No private API is used.
- `SudoAlgorithm` passes dated values and modes to native processing. `DefaultBodyProfileAlgorithm` uses skeletal muscle and fat mass indices plus history. Native entry points are present in the ARM64 split (REA `ev_deda4dc7a6b3b7fcdc33cf9aba932035851b169d18651619969db612d0dc4a40` and `ev_cdabda464755139c856ec76dedf5fb9e1d2026d146e9444d551bf40c5dcce5bf`). No exact diagnostic or Body Profile algorithm is inferred. Total muscle mass is not a skeletal muscle index.

</details>

## Workouts and route maps

**Recent workouts** is on Today by default with Google Activity access or a connected Endurain account. Use **Customize** on Today, Sleep or Health to toggle it independently of the **Workout count** chart. It lists the last three sessions through the selected date, with totals for the trailing seven days. **View all in Fitness** opens the full log, calendar and activity filters. Choose **Customize** for units, route previews on recent cards and optional street backgrounds. All three preferences are saved per account.

On wide screens, **All workouts** and the selected-day list show distance, duration, average pace, average heart rate, peak heart rate and calories without opening details. When a workout has no saved peak, elevation gain or steps take its place. The list uses saved summaries, not a separate detail request per row. The next Endurain sync after upgrading from 0.8.0 or 0.8.1 refreshes older summaries once for peak heart rate. Google's daily maximum is not a workout maximum. Phones keep the short start-time, duration and distance summary.

Select a workout or **View details** for its map, charts, links, zone minutes, measurements and recorded splits. Explore heart rate, elevation, speed, pace, cadence, power and temperature where recorded. Switch between elapsed time and distance when the distance samples permit it. Drag, hover or use the arrow keys to inspect a sample; a marker follows on the route when that sample has coordinates. The workout summary can include a higher recorded maximum than the peaks of a downsampled chart. Zone times use Endurain's five recorded zones when supplied, otherwise Google's four. Each percentage describes its share of the reported time, without intensity weighting.

### Connect Endurain

Endurain imports your own workout summaries independently, even without Google Activity access. You can keep an existing **Google Health → Strava → Endurain** pipeline. The dashboard does not need a Strava token. **Fitness → All workouts** filters Google-only, Endurain-only and matched workouts. A matched pair counts once. Daily Google steps, energy and distance are never increased by an imported workout.

1. In Endurain v0.22.x go to **Settings → Security → Sessions & access → API keys**. Create a [key](https://docs.endurain.com/integrate/api-keys/) with **`activities:read` only**. Copy it when shown.
2. On the dashboard, open **Profile → Additional workouts → Endurain → Save sources**. Enter the HTTPS website root (e.g. `https://fitness.example.org`, including a path prefix if applicable, not `/api/v1` or an activity URL) and paste the key. Choose **Test and save**. The server verifies a read before replacing a saved key. The key is encrypted per account, never returned to the browser or kept in browser storage.
3. The import starts automatically. Use **Sync history → Endurain history** for a separate window, or **Profile → Sync Endurain** to refresh it. Check the imported and matched counts in Fitness. **View details** loads available samples. **View on Strava** opens the original recording if its ID is available.
4. To resolve a duplicate, open the Google workout and choose **Link Strava or Endurain**, **Override links** or **Edit links**. Select a nearby unmatched recording or paste its URL. **Keep separate** prevents matching without removing shortcuts. Uncheck it to allow matching again. **Use Google Health only** switches charts without changing the match.

**Matching is local.** The dashboard tries a saved Endurain UUID, then a saved Strava ID. Without a saved link it requires compatible sports and starts within 90 seconds, plus consistent duration or distance. Both sides must have a unique match; ambiguous sessions stay separate. The combined summary uses Google's values first and fills missing measurements from Endurain. Deleting one source recording does not delete the other.

The [Endurain v0.22.5 change feed](https://github.com/endurain-project/endurain/blob/34b4a6da759545c4ccb33938279b53f97a94be7b/docs/integrate/sync.md) (`GET /api/v1/sync?types=activity`) supplies additions, edits and deletions. Each page and its cursor are saved together. Changes can take a few minutes to appear. Expired cursors trigger a fresh inventory; missing activities are pruned only when it completes. The [owner list](https://github.com/endurain-project/endurain/blob/34b4a6da759545c4ccb33938279b53f97a94be7b/backend/app/modules/activities/activity/router.py#L42-L81) fills extended windows and supports older servers without the feed. On these servers use **Recheck workouts** for older edits or deletions.

Regular incremental Endurain syncs also check the owner list for the recent dates. This can add a delayed workout before it appears in the feed, but can't overwrite a feed update or restore a deleted activity. Feed changes still apply to older workouts. A full inventory or **Resume** does not repeat this supplemental check.

Requests use `X-API-Key`, not URL credentials. Maps and [streams](https://github.com/endurain-project/endurain/blob/34b4a6da759545c4ccb33938279b53f97a94be7b/backend/app/modules/activities/activity_streams/router.py) (up to 2,400 samples) load on demand and aren't persisted. **Disconnect Endurain** removes the saved key and imported summaries without changing Google, manual links or original activities. Revoke unused keys in Endurain itself.

Public HTTPS sites on port 443 need no additional configuration. **Private DNS, a private network, or a custom HTTPS port:** explicitly pin the exact Endurain site as the only allowed API destination. In the included Compose stack set `HEALTH_DASHBOARD_ENDURAIN_TRUSTED_BASE_URL=https://fitness.example.org`. In an existing custom Compose service add `HealthDashboard__Endurain__TrustedBaseUrl: https://fitness.example.org` under `environment` and recreate the service. The Profile URL must match; normal certificate validation still applies. No API key belongs in Compose. Without this setting, local/private addresses are blocked. Redirects are never followed.

### Enable GPS tracks

1. In the Google Cloud project for the existing web client, go to [Google Auth Platform → Data Access](https://console.cloud.google.com/auth/scopes) → **Add or remove scopes**. Add `https://www.googleapis.com/auth/googlehealth.location.readonly`, click **Update**, then **Save**. Keep `googlehealth.activity_and_fitness.readonly`. No new client, redirect URI, API key or Compose variable is needed.
2. In the dashboard account menu choose **Reconnect Google Health**. Select **Workout routes** and keep any other optional categories you want. Approve both Activity and location access on Google's consent screen.
3. Open **View details** or choose **Show route** on a recent workout. **Check for route** means Google omitted the GPS flag. Indoor sessions, manual records and some imports may have no track. If you decline location access or a route is unavailable, other measurements still work.

The server uses the [reconciled exercise ID](https://developers.google.com/health/reference/rest/v4/users.dataTypes.dataPoints/reconcile) for the signed-in account to [download that workout's TCX](https://developers.google.com/health/reference/rest/v4/users.dataTypes.dataPoints/exportExerciseTcx) on demand. It returns bounded coordinates and chart samples, not the file. If speed isn't recorded it may be calculated from adjacent distance and time readings. With Heart metrics access, if TCX lacks pulse, the dashboard requests heart-rate averages and maxima over just the workout interval, including for indoor activities. The track is drawn locally with start and finish markers. GPS coordinates are not written to SQLite or included in normal sync.

**Show streets** is optional for each map or as a saved preference in **Customize**. Your browser then requests the visible tiles from [OpenStreetMap](https://www.openstreetmap.org/copyright), revealing the map area, your IP address and the dashboard origin to the tile service. Tiles can be cached by the browser. The actual track, credentials and workout ID are not sent to the tile service. If tiles are unavailable the local route still works.

### Link a workout to Strava or Endurain

Without an API key, go to **Customize → Find workouts on Endurain**, enter your Endurain web address once and save. **Find [date] on Endurain** then opens that day's activities. Only clicking that link sends the workout date to your server. This uses [Endurain's date filters](https://github.com/endurain-project/endurain/blob/34b4a6da759545c4ccb33938279b53f97a94be7b/frontend/src/features/activities/views/ActivitiesView.vue#L71-L84); older versions may open the unfiltered list.

For an exact match, expand the workout and select **Link Strava or Endurain**. Paste the Strava activity's numeric ID or full `https://www.strava.com/activities/…` URL and/or the HTTPS activity page URL from Endurain (`/activity/<UUID>` on v0.21+, numeric IDs on older versions). Use the actual activity page rather than a shortened share link. Choose **Save links**. A direct Endurain link replaces the day lookup for that workout. To remove a link, select **Edit links**, clear its field and save.

These links work without API credentials. They stay with that Google workout across syncs, are encrypted with your account, and are removed when the workout leaves the synced history. Following a link opens the provider in a new tab.

## Android dashboard coverage

The web app is an independent implementation. The reference was [Google Health (Fitbit) Android 5.14.1](https://www.apkmirror.com/apk/google-inc/google-health-fitbit/google-health-fitbit-5-14-1-health-mobile-1104154608-1038138226-release/), package `com.fitbit.FitbitMobile`, version code `1104154608`, together with the [Play Store screenshots](https://play.google.com/store/apps/details?id=com.fitbit.FitbitMobile) and [Google Health help](https://support.google.com/googlehealth/answer/14237011). See also the [public data-type matrix](https://developers.google.com/health/data-types) and [aggregation rules](https://developers.google.com/health/aggregate-data).

| View | Widgets and calculations |
| --- | --- |
| Today | Primary Goal, Focus Metrics, weekly progress, your best days, sleep, workouts and recovery. Progress = recorded value ÷ target. The ring fills at 100%; the number can exceed it. Recovery signals compare sleep, resting HR and HRV with the previous 30 calendar days, excluding the selected day and missing readings. |
| Fitness | Daily activity, energy, floors, elevation gain, VO₂ max, hourly steps, personal heart zones, weekly progress, exercise calendar, workout filters, GPS maps, splits and running details. Workouts use the local start date; a day counts once even with multiple workouts. Prefer active time and reported pace, otherwise derive pace from speed or time/distance. No free-text notes. |
| Sleep | Main session, naps, sleep stages with a scrubbable timeline, seven-day schedule, time in bed, latency, 30-day comparisons and time below a local sleep goal. Sleep belongs to its local wake date. Google’s main-session flag takes precedence; without it, prefer a non-nap, staged, longer session. **Sleep including naps** sums reported minutes asleep, not time in bed. |
| Health | Hourly and daily heart rate, HRV, respiratory rate, SpO₂, skin temperature change, weight and body trends, glucose, energy intake, macro shares, hydration, mindful days/minutes and heart event counts. Local baseline = mean of available readings in the preceding 30 calendar days, not a clinical range. |

### Reading the numbers

- **Activity:** [Active Zone Minutes](https://support.google.com/googlehealth/answer/14236509) are already weighted by Google (one per moderate minute and two per vigorous or peak minute). Actual zone durations are separate. The weekly progress card uses 150 zone minutes over seven days. Hourly activity counts [at least 250 steps](https://support.google.com/googlehealth/answer/14225534) in each selected clock hour; default 09:00 through 17:59. Active calories are part of total burn, not added to it.
- **Sleep:** [Sleep efficiency](https://developers.google.com/health/data-types/sleep) is approximated from main-session minutes asleep ÷ sleep period × 100. Stage shares use the sleep period; overlapping short awakenings are not extra stage time. The local interruption count includes interior awake intervals longer than five minutes, not initial or final wakefulness. It does not infer gaps across separate sessions. Classic sleep lacks REM, light and deep stages. Personal averages are not Google's population benchmarks.
- **Health:** Skin change = nightly temperature − Google's baseline. BMI uses kg ÷ height in meters squared with the latest available height as of that day or your override. Lean mass uses Withings fat-free mass or `weight × (1 − body fat % ÷ 100)` from one weigh-in, otherwise Google's paired daily values. Google's weight, glucose and core temperature are daily averages. Energy split uses 4 kcal/g each for carbohydrate and protein, 9 kcal/g for fat; all three must be present. Remaining food energy uses your target, not estimated burn. Mindfulness excludes overlapping pauses once.
- **Missing data:** Gaps mean no returned measurement, not zero. Charts and averages exclude gaps. A real zero still counts. Device support, regions, permissions and Google's data reconciliation affect availability.
- **Skin temperature change:** The dashboard uses [Google's nightly temperature minus its baseline](https://developers.google.com/health/data-types/skin-temperature#working_with_deltas). If a dated summary has no usable pair (for example, an optional baseline is absent or Google reports `NaN`), the server checks that date's individual daily summaries. It accepts an unambiguous delta from a single record, never combines devices, and never substitutes zero. If no usable delta is available, the check completes, **Sync history** identifies the date, and the previous reading is kept or the chart shows a gap. A malformed response or unsuccessful request still leaves the check pending.

### Automatic estimates

**Today**, **Fitness** and **Sleep** include local estimates you can also pin, chart and compare with optional phone entries. They use Google readings, not manually entered scores or Endurain data. These are descriptive comparisons, **not** Google's scores, adaptive targets or training advice.

| Estimate | Calculation and minimum data |
| --- | --- |
| Readiness estimate | Equal-weight average of three personal percentile ranks: today's HRV, inverse resting HR, and average main sleep duration over the last seven nights. The baseline is the previous 28 days, with at least seven nights with all three inputs. At least four of the past seven nights including the selected night are required, plus current heart readings. Ties use midranks. A 50 is typical for your own history, not a Google readiness band. |
| Local sleep index | Recorded sleep efficiency as a percentage × fraction of the local nightly goal reached (capped at 100%). Excludes naps and sessions still processing. |
| Seven-night sleep gap | Seven times the nightly goal minus total main sleep for the week, floored at zero. Requires seven recorded nights. It isn't adaptive sleep debt. |
| Estimated cardio and workout load | One-minute HR and step rollups with both Activity and Heart metrics access. The workout portion is already included in total load, not added to it. See below. |
| Weekly cardio | Estimated daily loads since Monday, totaled before rounding down. The percentage uses the optional personal target or the weekly baseline. The chart leaves missing and future days blank. |
| Weekly load baseline | The mean estimated daily load over the four complete Monday–Sunday weeks before this week, multiplied by seven. Requires at least 21 days with 720+ heart-rate minutes and a load estimate. The progress percentage uses floored weekly load divided by floored baseline. |
| Training load vs baseline | Seven days of estimated load as a percentage of a nonzero weekly baseline from the preceding 28 days. Requires seven days with 720+ heart-rate minutes apiece and 21 such baseline days. When today has less than 12 hours of data, today's comparison ends yesterday. The scale uses 0%, 30%, 60%, 90%, 110% and 150% display boundaries; it does not claim that the watch assigned a training status. |

**How cardio load is estimated:** the [published Google research model](https://arxiv.org/html/2508.11613v2#S1.SS2) uses heart-rate reserve. For each minute, `x = (mean HR − resting HR) / (maximum HR − resting HR)`, limited to 0–1. We use the daily peak zone's upper bound, estimating the ceiling from the 85% reserve threshold if the zone ends at 220 bpm or above. We require recorded steps or an overlapping workout for positive credit. A minute earns nothing below 30%, and otherwise earns `0.64 × x × exp(1.795 × x)`, discounted to 70% below 40%. The exponent is the midpoint of the paper's two coefficients, not an inference of sex. The light-band discount, movement rule and use of recorded workout intervals including pauses are approximations. Overlapping sessions count only once. No matched evidence means no estimate. Only day totals, coverage and the maximum used are cached, not minute samples. Unrecorded movement, sparse sensor coverage, or different max-HR settings can produce significant differences from the phone.

### Android-only values and limitations

Use **Today → Log** to record exact phone values for the selected date, including Withings Heart Age, Cardio Efficiency and Cardio Responsiveness. Clear a field and save to remove it. These entries are stored locally, never sent to a provider and never substituted for a Google stream or local estimate. Preview edits are temporary.

The public API doesn't return the app's [Readiness](https://support.google.com/googlehealth/answer/14236710), [Sleep Score](https://support.google.com/googlehealth/answer/14236513) or [Cardio Load](https://support.google.com/googlehealth/answer/15402655). For phone scores you enter, Readiness is low below 30, moderate at 30–64 and high at 65 or above. Sleep Score is poor below 60, fair at 60–79, good at 80–89 and excellent at 90 or above. Manual weekly load sums your entries since Monday. Outside-workout load is total minus workout load. Other manual fields include the phone's target limits, sleep need and debt, body responses, daily cycling cadence, blood pressure, waist, bone mass and body water. Recorded workout cadence may be available in the activity detail.

No exact device or server scoring formula was recovered. The app doesn't replicate native Android launcher installation, Google Coach, device management, clinical interpretations, population benchmarks, friends' leaderboards, medical records, cycle prediction, mood history or proprietary Resilience status. The public read API and this web app do not provide all Android features.

<details>
<summary>Android evidence and boundaries</summary>

Static inspection, not a logged-in device session. The APKMirror universal bundle SHA-256 was `72e6f4363ff7d82989c102d89e1e28f0be887930ed6d67428456ebc09c9e9f3f`; the base APK SHA-256 was `142791a06d738d0e71fa799a1e5ab646d258a7f7424b01051ad56a9ce9819ac7`. These identify the artifacts; they are not a third-party authenticity attestation. No APK, source, images or Android resources are shipped with the dashboard.

| Static observation | REA evidence ID |
| --- | --- |
| Manifest, package and SDK; 61,836 classes. Component projection was partial. | `ev_eb307c4bf13a64e71d230e6242d84742da222a8baedcc02b2f65e3c416ed8bde` |
| Resource table: 12,412 parsed entries and 345 unparsed. Includes goal, sleep efficiency, zone weighting, and score labels. | `ev_e1788fd95471076ef5d31437bfe03014d006bbfa659f26672438f358adf695aa` |
| `FocusMetricsWidgetReceiver.onUpdate` and `PrimaryGoalWidgetProvider.onUpdate` distinguish quick access and step widgets. | `ev_da1d15ce78a26fa78b889a1fe7a17c39bbf3665b89d270f6e5e69ed91380a41c`, `ev_07b33cee1caef818129770af4de4b0598e61bffc66d753758fb9187c9f43de79` |
| DEX initializers `yfn` and `ccwh`: 43 key-metric and 90 data-hub identifiers, including non-widget, unspecified and gated entries. Enumeration is not proof of runtime availability. | `ev_e24e0ccc889b0bf28143c685a922d652fd870c898f845190c898292868d76556`, `ev_28c1e52d30fecbd2b9d5f919f354c8ad28a07e9bd253faa10e8e51fea7149116` |
| `bjss.t` applies readiness bands to an existing value. `ysj.O` consumes an overall sleep score; `CardioLoad` receives combined, active and passive values. These observations do not establish upstream algorithms. | `ev_df5ad06b4801e88a418be7a873a71baa81ef49162fe887e9dbc2b4db2bece44c`, `ev_7961482e89b03b5e8682dd394fcd5eca1534af39e147a5b6b9162d6bf3499079`, `ev_c63a6cf018ba3875ec1d4dbb6ffd8f668b7af1404a1edf72f7e22251e18a7a22` |
| The daily summary response path includes readiness and stress; the adapter passes an existing Readiness value into the result. | `ev_cfba227cb8eaef8dcc1029aefe7b7ed633b0c8f0e8b69caea6960c30f07ca2d2`, `ev_6673ed4fa11b51d1efc14582915fc5882f60b722fd7175921ff5275f01bfedd8`, `ev_38a4feb3c60de8d142757e4e5518d042cc0f739d2ff36cc4fb252ba7637a32e5` |
| `bhtk.o` totals returned loads. `bcbk.a` computes progress from integer portions with a denominator of at least one. The visible 150 fallback is not a personalized target. | `ev_3bb19da3dba9ea0ba3d713f4a1aa48aaf6923caf473a40958e97f723814d1606`, `ev_09e9452b0f437630ee48f75760a8943fedf058362fb2637e0e749fc9a2479036` |

A separate static DEX pass on the same APK traced supplied sleep period and schedule values (`aauk.f`, `ysj.J`), the stress/Resilience mapping (`azzz.a`, `biuj.invokeSuspend`), and workload ratio and label (`azzr.a`, `azjk.b`) with six chart boundaries (`bhuf.h`, `bhtd`). This distinguishes display logic from upstream scoring. It does not establish that all processing runs on a server. The v4 and v4beta published data-point schemas checked at revision `20261217` do not expose those proprietary results.

</details>

## Sync history and troubleshooting

Open **Sync history** beside **Sync now**. The server keeps the most recent scheduled run and up to 20 manual runs per source. A separate list shows the last 20 Google attempts, newest first. One import may span several attempts. Select **Issues only** to find failures even after a successful retry. Each issue lists the operation, HTTP status if available and a safe reason code.

Sync runs on the server, with one job per provider per account. **Sync now** joins active jobs instead of duplicating them. A manual `POST /api/sync` can return `202` with `syncRunning: true`; `GET /api/sync/status` reports `googleRunning`, `withingsRunning`, `endurainRunning` and `syncRuns`. Reload `GET /api/dashboard` when a source finishes. Use `POST /api/sync/stop` with `{"source":"google","id":"<run id>"}` to stop that specific job. `POST /api/sync`, `/api/withings/sync` and `/api/endurain/sync` accept `{"historyFrom":"2015-01-01"}`, `{"resumeHistory":true}` or `{"restartHistory":true}`. Legacy `historyDays` requests are supported; `0` on Withings or Endurain restores the Google start. All paths are under the configured mount.

The server reads up to three Google metrics concurrently and paces large imports. Each metric is applied only after all pages for that batch succeed. An authoritative empty response clears stale values in the requested range; a failed page never does. Transient errors get one retry with backoff. Historical batches save at most three metrics at a time, with separate six-day windows for minute-based estimates. An invalid response can trigger up to five range splits per metric per pass to isolate a bad day. Failed dates keep their prior values and stay unchecked. `POST /api/sync` accepts `{"resumeHistory":true}` to fill Google gaps, `{"historyDays":365}` to extend history or `{"recheckWorkouts":true}` to reread workouts.

Defaults: **30 seconds per Google request** and **240 seconds per sync pass**. The included Compose file supports `HEALTH_DASHBOARD_GOOGLE_TIMEOUT_SECONDS` (5–120) and `HEALTH_DASHBOARD_SYNC_TIMEOUT_SECONDS` (30–900). For a custom Compose file the corresponding `environment` keys are `HealthDashboard__Google__TimeoutSeconds` and `HealthDashboard__SyncTimeoutSeconds`. The request timeout must be shorter than the sync deadline. Recreate the service after changing these settings.

| Symptom | What to do |
| --- | --- |
| Sign-in works but reads fail with `403 SERVICE_DISABLED` or “Google denied a read” | In the **OAuth client's project**, [enable Google Health API](https://console.cloud.google.com/apis/library/health.googleapis.com). OAuth consent and API enablement are separate. Wait a few minutes and sync again. |
| `MISSING_OAUTH_SCOPE` or `ACCESS_TOKEN_SCOPE_INSUFFICIENT` | Check [Data Access](https://console.cloud.google.com/auth/scopes), then use **Reconnect Google Health** to approve the affected categories. |
| `ACCOUNT_NOT_LINKED` | Sign into the Google Health mobile app with the same personal Google account. Complete setup or [migrate Fitbit](https://support.google.com/fitbit/answer/14237024), then sync again. |
| `redirect_uri_mismatch` | Check the exact external scheme, host, mount and `/oauth/google/callback` path in the web client. Do not include the Docker port or a trailing slash. |
| Sign-in unavailable or account denied | Check all four credential/access settings, the dashboard email allowlist, and Google's **Audience → Test users**. Recreate the container after an `.env` change. |
| Container exits with an `EncryptionKey` error | Use a 32-byte key (64 hex characters or Base64). Hex requires 0.1.1 or newer. Use the original key for an existing database. |
| `TIMEOUT` | A particular Google request took too long. Check the operation shown. If this happens repeatedly, check connectivity from the container to Google Health and OAuth. It doesn't by itself mean access expired. |
| `SYNC_DEADLINE` | The whole sync ran out of time. Earlier releases could report this as a `TIMEOUT` against whichever metric was active at 60 seconds. Check completed streams and retry counts before changing limits. |
| `INVALID_RESPONSE` | Google returned an unreadable value or page. Affected dates stay pending. Check the metric and dates in **Issues only**; **Resume import** retries gaps without clearing saved readings. |
| `CHECKPOINT_REJECTED` | The server could not save a particular date. It tries to save the other dates from the same response without fetching them again. Previous readings for failed dates remain intact. |
| `DATABASE_BUSY`, `DATABASE_FULL` or `DATABASE_ERROR` | Check the SQLite volume for locks, available space and write access. Resolve the storage issue before resuming. |
| `IMPORT_ERROR` | The import stopped at the listed step. Use the error type, date range and operation in **Sync history** to identify where it stopped. |
| `RECONNECT_REQUIRED` or `RATE_LIMIT_EXCEEDED` | Reconnect for expired access. For a rate limit, let Google’s quota recover before requesting another sync. |

For the operator, sign-in failures and failed sync operations also produce warnings in the container logs:

```sh
docker compose logs --since 1h --timestamps health-dashboard
```

Sync warnings identify the trigger, outcome, operation, status, reason and duration without email addresses, tokens, readings or Google's raw response. There is no public diagnostics endpoint or external analytics service. The container health probe checks that the web service responds, not that a user's Google permissions are working.

## Sync and data handling

The service encrypts account metadata in `/data/health-dashboard.sqlite`: email, tokens, time zone, sync history, checked ranges, layout, goals, manual entries, optional leaderboard nickname and code, Endurain site/key, cursor and activity links. Google summaries and Withings measurement groups have separate encrypted day records. Endurain summaries, including title, time, sport, measurements and source links, are encrypted per activity. Private notes and map samples are not retained. Indexes use an account ID hash, day numbers and per-connection activity hashes. The encryption key comes from the environment, not SQLite. `/data/keys` stores ASP.NET session-protection keys. Keep the same data volume and key on upgrade. No provider token or stored Endurain key is sent to the React client.

**Sign out** ends the dashboard session, not the user's Google session or background sync. **Disconnect and delete data** removes the local record and requests revocation of Google's grant. It never modifies the source health history. If revocation fails, remove the dashboard from [Google Account connections](https://myaccount.google.com/connections). Removing someone from the allowlist stops access and sync but does not erase their record. Disconnect before removing an account if deletion is desired.

Use of data received from Google Health adheres to the [Google Health API Developer and User Data Policy](https://developers.google.com/health/policies/health-api-developer-user-data-policy), including its Limited Use requirements.

## Build locally

With .NET 11 SDK and Node 24 or newer:

```sh
(cd client && npm ci && npm run lint && npm test && npm run build)
dotnet restore --locked-mode
dotnet test -c Release --no-restore
HealthDashboard__BaseUrl=http://localhost:3000/health-dashboard \
  dotnet run --project HealthDashboard.Service -c Release --no-launch-profile
```

Open `http://localhost:3000/health-dashboard/`. Direct .NET runs use the `HealthDashboard__...` keys in the Compose service rather than reading `.env`. For local Google sign-in use the corresponding localhost callback in a development Google project. The test suite uses simulated Google responses, not real accounts.

To build and run the image locally without pulling from GHCR:

```sh
docker build --platform linux/amd64 -t health-dashboard:local .
HEALTH_DASHBOARD_PRODUCTION_IMAGE=health-dashboard:local \
  HEALTH_DASHBOARD_PULL_POLICY=never docker compose up -d --wait
```

The [publish workflow](.github/workflows/publish.yml) builds and tests on pull requests and `main`. On `main` it pushes the tested image to GHCR with commit and `latest` tags and checks anonymous pull access. The [dashboard package](https://github.com/long2know/health-dashboard/pkgs/container/health-dashboard) is public; pulling it does not require a registry login.

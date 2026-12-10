# BuildMind: set up and run on a new Windows computer

This guide runs the whole system locally: the backend (API, MySQL, geometry and RAG services, test mail) in
Ubuntu on WSL 2, and the Angular frontend on Windows. It is a local development setup with **synthetic regulation
rules**; it is not a production deployment and its plans are not approved building drawings.

Before you start, bring the items in [docs/portable/EXTERNAL-RESOURCES.md](docs/portable/EXTERNAL-RESOURCES.md).
The first start downloads several GB, so use a good connection. Each block says where to run it.

## 1. Windows and WSL 2 (PowerShell as Administrator)

```powershell
wsl --install -d Ubuntu-24.04
```

Restart if asked, open **Ubuntu 24.04**, and create your Linux user.

## 2. Docker and tools (Ubuntu)

```bash
sudo apt-get update
sudo apt-get install -y git python3 openssl util-linux libacl1 acl ca-certificates curl
sudo install -m 0755 -d /etc/apt/keyrings
sudo curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc
echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/ubuntu $(. /etc/os-release && echo $VERSION_CODENAME) stable" | sudo tee /etc/apt/sources.list.d/docker.list
sudo apt-get update
sudo apt-get install -y docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
sudo usermod -aG docker $USER
```

Close Ubuntu, run `wsl --shutdown` in PowerShell, open Ubuntu again and check:

```bash
docker run --rm hello-world && docker compose version
```

## 3. Frontend tools (PowerShell)

```powershell
winget install --id Git.Git -e
```

```powershell
winget install --id OpenJS.NodeJS.LTS -e
```

Open a new PowerShell window. `node --version` must be 22.22.3+, 24.15+ or 26+.

## 4. Clone both repositories

Backend, in Ubuntu. Keep it in your Linux home, **not** under `/mnt/c` (file permissions would not work):

```bash
cd ~ && git clone -b main https://github.com/Kogulanathan69/BuildMind-Platform.git
cd ~/BuildMind-Platform
```

Frontend, in PowerShell:

```powershell
git clone -b main https://github.com/Kogulanathan69/BuildMind-Platform-Frontend.git $HOME\BuildMind-Frontend
```

All backend commands below run in `~/BuildMind-Platform`.

## 5. Import the regulation corpus (Ubuntu)

Copy `buildmind-corpus.tar.gz` to your Windows Downloads folder. Do not unpack it in Windows.

```bash
bash tools/portable/corpus.sh import "/mnt/c/Users/<WindowsUser>/Downloads/buildmind-corpus.tar.gz"
```

Expected: `REGULATION_CORPUS_IMPORTED`. Every file is checked against `deploy/portable/corpus.sha256`.

## 6. Start the backend (Ubuntu)

```bash
bash tools/portable/start-demo.sh
```

This creates passwords, keys and certificates, builds the images, creates the MySQL database, applies all
migrations and starts the services. It uses the **residential-v2** room catalogue. Success ends with
`BUILDMIND_PORTABLE_BACKEND_READY`. Always start with this script: plain `start.sh` switches back to the smaller
synthetic catalogue.

Check health:

```bash
curl -s http://127.0.0.1:5382/health/ready
```

`mysql`, `python`, `rag` and `storage` must all be `Healthy`.

| Address | Use |
|---|---|
| http://127.0.0.1:4310 | Application (after step 7) |
| http://127.0.0.1:5382/swagger/index.html | API |
| http://localhost:8227 | Mailpit: verification codes and password links |

## 7. Start the frontend (PowerShell)

```powershell
cd $HOME\BuildMind-Frontend; powershell -ExecutionPolicy Bypass -File tools\start-frontend.ps1 -Rebuild
```

It installs dependencies, builds, points the app at `http://127.0.0.1:5382` and serves
http://127.0.0.1:4310. Use that exact address or `http://localhost:4310`: the API accepts no other port.

## 8. Accounts

New registrations are customers. The code arrives in Mailpit.

**First administrator** (Ubuntu, interactive; password 8 to 15 characters):

```bash
docker exec -it bm-v3-int-api-1 dotnet BuildMind.API.dll provision-admin
```

Then verify it at http://127.0.0.1:4310/auth/verify-code and sign in.

**Second administrator** (required: whoever registers a rule cannot publish it):

```bash
docker exec -it bm-v3-int-api-1 dotnet BuildMind.API.dll provision-additional-admin
```

Verify it the same way.

**Staff:** invite them from the Admin pages. The invitation mail (in Mailpit) holds a code: the staff member sets a
password at http://127.0.0.1:4310/auth/reset-password, then must **also verify the address** at
http://127.0.0.1:4310/auth/verify-code before signing in works.

**Architects:** register and verify as a normal user. An admin then grants the Architect role, creates the architect
record, marks it verified and lists it. Details: [ADMIN-PROVISIONING-RUNBOOK.md](docs/captain-development/ADMIN-PROVISIONING-RUNBOOK.md).

## 9. Publish the synthetic rules (Ubuntu, once per database)

```bash
bash tools/v3/run-synthetic-rules.sh
```

Enter the first administrator, then the second. Expect 7 `PUBLISHED` lines and `failures=0`. These rules are
labelled synthetic and are **not** real regulations.

## 10. Optional: OpenAI (AI chat, plan editing, voice)

Without a key the app uses a labelled rule-based fallback and AI voice is unavailable. OpenAI calls are paid.
In Ubuntu, type the key at a hidden prompt:

```bash
read -rsp "OpenAI key: " K; printf '%s' "$K" > ~/.local/share/buildmind-v3-int/secrets/openai_api_key; unset K; echo
bash tools/portable/start-demo.sh
```

## 11. Optional: real email through Gmail

Mailpit is the default and needs nothing. For Gmail, create a Google **app password**, then:

```bash
read -rsp "Gmail app password: " K; printf '%s' "$K" > ~/.local/share/buildmind-v3-int/secrets/gmail_app_password; unset K; echo
BM_EMAIL_MODE=gmail BM_GMAIL_ADDRESS=you@gmail.com bash tools/portable/start-demo.sh
```

Delivery is limited to that address unless `BM_RECIPIENT_MODE=customer` is also set. Give the same
`BM_EMAIL_MODE` and `BM_GMAIL_ADDRESS` on every later start.

## 12. Optional: maps

Without a key the map is off and land measurements can still be typed in. Map services are billed by their
providers. Allow `http://127.0.0.1:4310/*` and `http://localhost:4310/*` in the key's website restrictions.

Google Maps (PowerShell, in the frontend folder; needs a browser key and a Map ID):

```powershell
powershell -ExecutionPolicy Bypass -File tools\set-map-provider.ps1 -Provider google
```

Mapbox: put a public (`pk.`) token in `public\config.local.json`:

```json
{ "map": { "provider": "mapbox", "publicToken": "pk.your-token" } }
```

After either one, run the step 7 command again.

## Stop and restart

```bash
bash tools/portable/stop.sh
bash tools/portable/start-demo.sh
```

```powershell
powershell -ExecutionPolicy Bypass -File tools\start-frontend.ps1 -Stop
```

The database, uploads, keys and certificates are kept. After `git pull`, run the backend start script again and the
frontend command with `-Rebuild`. After a Windows restart, start both again.

## Troubleshooting

| Symptom | What to do |
|---|---|
| `DOCKER_ENGINE_UNAVAILABLE` | `sudo systemctl start docker`; check you are in the `docker` group (step 2). |
| `REGULATION_CORPUS_MISSING_OR_CHANGED` | Repeat step 5. |
| `pipefail: invalid option name` | The file has Windows line endings: delete the clone and clone again in Ubuntu. |
| A service is unhealthy | `docker logs --tail 50 bm-v3-int-rag-service-1` (or `-api-1`, `-python-services-1`). |
| `PREVIOUS_MIGRATION_REQUIRES_REVIEW` | A migration was interrupted. Read `tools/portable/migrate.sh` before removing the marker. |
| App says it is not configured | Run the step 7 command again with `-Rebuild`. |
| Cannot sign in after registering | Verify the address with the Mailpit code. Passwords are 8 to 15 characters. |
| No layouts can be generated | Check step 9 and that the land, north direction and requirements are confirmed. |
| `RATE_LIMITED` or error 429 | Too many sign-in or code requests. Wait one minute. |
| Port already in use | Stop the other program on 4310, 5382 or 8227. |

Never run `docker compose down -v` unless you mean to erase the database.

## Not included

AI architectural image generation, a mobile app and real regulation publication (STEP 8B / G06) are on hold.

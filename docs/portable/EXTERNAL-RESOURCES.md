# Resources that are not in Git

The repositories are public, so none of these is committed. Never commit them.

## Regulation corpus (required)

| | |
|---|---|
| File | `buildmind-corpus.tar.gz` |
| Size | 287,613,895 bytes |
| SHA-256 | `3aef0c46e8138d603de0f29f3020d865c2c13faeeecb1acbc6b02e2b852e655c` |
| Contents | the three approved source PDFs, their extraction, the index and the manifest |
| Per-file checksums | `deploy/portable/corpus.sha256` |

Transfer it privately (encrypted USB drive or a private university folder), only to people allowed to use the
source documents. Check redistribution terms before sharing further. Check the archive on Windows:

```powershell
Get-FileHash -Algorithm SHA256 $HOME\Downloads\buildmind-corpus.tar.gz
```

Then import it (`UNIVERSITY-SETUP.md`, step 5). To make a new bundle on a machine that has the corpus:

```bash
bash tools/portable/corpus.sh export /mnt/c/Users/<WindowsUser>/Documents/buildmind-corpus.tar.gz
```

A new archive has a different archive hash; the per-file checksums stay the same.

## Keys (all optional)

| Resource | Where it goes | Without it |
|---|---|---|
| OpenAI API key | `<state>/secrets/openai_api_key` | rule-based fallback; no AI voice |
| Gmail app password | `<state>/secrets/gmail_app_password` | Mailpit captures mail locally |
| Google Maps browser key and Map ID | frontend `public/config.local.json` | no map; measurements can be typed |
| Mapbox public token | frontend `public/config.local.json` | as above |

`<state>` is `~/.local/share/buildmind-v3-int`. Do not copy this folder between computers: passwords, signing keys
and certificates are generated on first start. Carry keys in a password manager.

## Not transferred

The database, user accounts, projects, uploaded surveys and generated reports stay on the original computer. A new
computer starts empty.

## Downloaded during setup

Docker packages, base images (pinned by digest), NuGet, pip and npm packages. Python services use the constraint
files in `deploy/captain/`; the frontend uses `package-lock.json`.

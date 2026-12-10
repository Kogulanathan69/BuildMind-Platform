# Customer Side — backend status

Scope: authentication and e-mail OTP, session persistence, survey processing, land intelligence, requirements, floor plan
generation, AI plan editing, the global assistant, voice, drawing exports and regulation answers. Admin and Staff
development is on hold. STEP 8B (real regulation activation) is on hold. Nothing here is a production deployment.

## API additions

These routes are not yet part of the `docs/captain-development/openapi.captain-dev.json` snapshot. All require a signed-in
user and are under `/api/v1`.

| Method and path | Purpose |
| --- | --- |
| `GET /assistant/status` | Whether the language model assistant is available |
| `POST /assistant/ask` | Read-only question. Body: `message`, `projectId?`, `planId?`, `page?`, `language?`, `history?` |
| `GET /assistant/voice/status` | Whether voice is available |
| `POST /assistant/transcribe`, `POST /projects/{projectId}/assistant/transcribe` | Speech to text (multipart) |
| `POST /assistant/speech`, `POST /projects/{projectId}/assistant/speech` | Text to speech. Body: `text`, `voice?`, `language?` |
| `POST /projects/{projectId}/plans/{planId}/assistant/turn` | One Design Studio assistant turn |

`POST /regulations/assistant` gained an optional `language` field (`en`, `ta`, `tanglish`); the snapshot includes it.

Session persistence uses an HttpOnly `bm_refresh` cookie, with credentialed CORS only on sign-in, refresh and sign-out.

## Configuration

* `Authentication:EmailOtp:Smtp:RecipientMode` is `Restricted` (default) or `Customer`. `tools/portable/configure.sh`
  sets it from `BM_RECIPIENT_MODE`.
* `CaptainIntegration:Assistant:Enabled` and `CaptainIntegration:Voice:Enabled`. API keys and mail passwords are read from
  secret files outside the repository.

## Known issues and unverified items

* Voice: a physical microphone and speakers, Tamil pronunciation, and Tamil or Tanglish speech transcription are not
  verified. The speech provider returned HTTP 429 for a period on 2026-12-08.
* Exports: drawing exports have not been checked in third-party CAD software or printed to scale. Two-storey gallery
  output is not verified live.
* Regulations: the rule evidence in local projects is synthetic test data. Answers are not official compliance advice, and
  text from scanned sources can contain unreadable fragments, especially Sinhala.
* Assistant routes listed above still need to be added to the OpenAPI snapshot.
* The full backend test suites were not re-run when these commits were made; the survey feature and zoned layout tests were.

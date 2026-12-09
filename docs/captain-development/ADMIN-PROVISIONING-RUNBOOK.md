# Initial ADMIN provisioning (operator-only)

Public **Create account** only ever creates a CUSTOMER (the request has just `email` and `password`; the JWT carries no role).
STAFF accounts are created by an Admin invitation; ARCHITECT onboarding stays Admin-controlled. The first ADMIN is created
privately by someone with shell access to the API container. There is no HTTP endpoint for it.

## Command

```bash
docker exec -it bm-v3-int-api-1 dotnet BuildMind.API.dll provision-admin
```

* Takes **no arguments** (any argument is refused), so credentials never reach a process list, shell history or script.
* Needs a real terminal (`-it`); the password is typed hidden, twice, then you type `YES`.
* Same email/password rules as registration (password 8-15 characters). Stored with the shared password hasher.
* Creates the account, the ADMIN role and one hash-chained `ADMIN_PROVISIONED` audit event in a single transaction.
* The audit-chain head row is locked first, so concurrent attempts are serialised; only one can succeed.
* Refused (exit 2, nothing changed) when an active admin already exists or the email is already registered; an existing
  account is never promoted. Exit codes: 0 created, 1 failed, 2 refused, 64 usage, 65 invalid/cancelled.
* Email verification is **not** bypassed: the account is created unverified. At `/auth/verify` enter the email and password,
  receive the code by email, then sign in at `/auth/login`.
* Nothing in this command logs or prints the email, password or hash.

## Related, unchanged
* `CaptainIntegration:AdminBootstrap:Email` is RETIRED: the API ignores it and logs a warning; no account is ever promoted at start-up. Use `provision-admin` (first admin) or `provision-additional-admin` (further admins; the operator must also authenticate as an existing active admin).
* A second administrator (needed to publish rule versions) is an existing customer account granted ADMIN by the first admin.

## Initialising empty reference data (no data is invented)
* System policies: `PUT /api/v1/admin/policies/{key}` (admin) or the Admin > Policies page.
* Requirement catalogue: `POST /api/v1/admin/catalogues` with `docs/captain-development/samples/requirement-catalogue.*.json`, then `…/publish`.
  Runtime files: `CaptainIntegration:RequirementCatalogueFile` and `…:GenerationPolicyFile` (set by `tools/portable/configure.sh`).
* Synthetic development rules: `python3 tools/v3/register_synthetic_rules.py <api-url>` with `BM_ADMIN_*` and `BM_ADMIN2_*`
  in the environment (two administrators; the registrant cannot publish). Real rules stay refused while STEP 8B / G06 is on hold.

## Additional administrators (`provision-additional-admin`)

```
docker exec -it bm-v3-int-api-1 dotnet BuildMind.API.dll provision-additional-admin
```

The command takes no arguments and needs an interactive terminal. It prompts for: the authorizing existing admin's email and password (hidden), the new admin's email, the new admin's password (hidden, twice) and a literal `YES`. It refuses when the authorizer is not an active admin or the password is wrong (one generic message for both), when the new email is already registered (existing accounts are never promoted by this command) or when anything is invalid. The account is created email-unverified, so the verification-code step still applies at first sign-in. The audit chain records `ADMIN_PROVISIONED_ADDITIONAL` with the authorizing admin as actor. Shell access alone is therefore not enough to create an admin.

Two-person regulation publication is unchanged: the admin who registers a rule version cannot publish it.

Note: an authenticated active admin can still grant or revoke the ADMIN role of an existing account from the Roles screen (self-change is refused; the last admin cannot be removed; every change is audited). That is an in-product administrative action, not public promotion; it is left as is.

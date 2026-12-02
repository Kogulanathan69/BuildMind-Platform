#!/usr/bin/env bash
# Create or repair the Python internal-token secret with least-privilege, ACL-free permissions.
#   owner: the invoking user · group: BM_SECRETS_GID (default 10900) · mode: 0440
# The python-services container joins only that group (compose group_add), so no ACL and no root are needed.
# Usage: BM_STATE=/path/to/state [BM_SECRETS_GID=10900] deploy/portable/provision-python-secret.sh [--rotate]
set -euo pipefail
: "${BM_STATE:?set BM_STATE}"
gid="${BM_SECRETS_GID:-10900}"
dir="$BM_STATE/secrets"
file="$dir/python_internal_token"
umask 077
mkdir -p "$dir"
if [[ ! -s "$file" || "${1:-}" == "--rotate" ]]; then
  tmp="$(mktemp "$dir/.token.XXXXXX")"
  openssl rand -hex 32 > "$tmp"   # 64 hex chars; never printed
  mv -f "$tmp" "$file"
fi
# chgrp to a group the user is not in needs privilege; sudo only for these two metadata changes.
if ! chgrp "$gid" "$file" 2>/dev/null; then sudo chgrp "$gid" "$file"; fi
chmod 0440 "$file"
chmod 0750 "$dir"
if ! chgrp "$gid" "$dir" 2>/dev/null; then sudo chgrp "$gid" "$dir"; fi
stat -c 'secret %n owner=%u group=%g mode=%a' "$file"

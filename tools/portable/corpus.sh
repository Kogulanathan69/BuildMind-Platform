#!/usr/bin/env bash
# Moves the regulation corpus (not stored in Git) between machines and checks it against deploy/portable/corpus.sha256.
#   bash tools/portable/corpus.sh verify
#   bash tools/portable/corpus.sh export <bundle.tar.gz>     on the machine that has the corpus
#   bash tools/portable/corpus.sh import <bundle.tar.gz>     on the new machine
# Move the bundle as the single archive: some file names inside it cannot be extracted on a Windows file system.
set -Eeuo pipefail
umask 077

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
STATE="${BM_STATE:-${HOME}/.local/share/buildmind-v3-int}"
CORPUS="${STATE}/corpus"
MANIFEST="${ROOT}/deploy/portable/corpus.sha256"

verify() {
    if [[ -f "$1/approved_corpus_manifest.json" ]] && (cd "$1" && sha256sum --check --strict --quiet "$MANIFEST"); then
        return 0
    fi
    echo "REGULATION_CORPUS_MISSING_OR_CHANGED: $1" >&2
    echo "Import the corpus bundle: bash tools/portable/corpus.sh import <bundle.tar.gz>" >&2
    echo "See docs/portable/EXTERNAL-RESOURCES.md." >&2
    return 1
}

case "${1:-}" in
    verify)
        verify "$CORPUS"
        echo "REGULATION_CORPUS_VERIFIED"
        ;;
    export)
        [[ -n "${2:-}" ]] || { echo "usage: corpus.sh export <bundle.tar.gz>" >&2; exit 64; }
        verify "$CORPUS"
        tar -C "$CORPUS" -czf "$2" .
        sha256sum "$2"
        ;;
    import)
        [[ -f "${2:-}" ]] || { echo "usage: corpus.sh import <bundle.tar.gz>" >&2; exit 64; }
        mkdir -p "$STATE"
        chmod 700 "$STATE"
        staging="$(mktemp -d "${STATE}/.corpus.XXXXXX")"
        trap '[[ -d "$staging" ]] && chmod -R u+w "$staging" && rm -rf "$staging" || true' EXIT
        tar -C "$staging" -xzf "$2" --no-same-owner
        verify "$staging"
        # Nothing is overwritten: an existing corpus folder is kept beside the new one.
        if [[ -d "$CORPUS" ]]; then
            mv "$CORPUS" "${CORPUS}.before-import.$(date -u +%Y%m%dT%H%M%SZ)"
        fi
        mv "$staging" "$CORPUS"
        verify "$CORPUS"
        echo "REGULATION_CORPUS_IMPORTED: $CORPUS"
        ;;
    *)
        echo "usage: corpus.sh verify | export <bundle.tar.gz> | import <bundle.tar.gz>" >&2
        exit 64
        ;;
esac

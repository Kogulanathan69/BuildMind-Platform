"""Controlled offline CLI for batch candidate rule extraction (never publishes active rules)."""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

from .config import ExtractionConfig
from .document_loader import load_synthetic_document, load_verified_documents
from .extraction_pipeline import ExtractionPipeline


def _run_synthetic_demo() -> dict:
    from tests.synthetic_corpus import NORTH, NORTH_JURISDICTION, PAGES, SOUTH, SOUTH_JURISDICTION, TITLES

    pipeline = ExtractionPipeline(ExtractionConfig(ai_provider="none", synthetic_mode=True))
    packages = []
    for doc_id, jur in ((NORTH, NORTH_JURISDICTION), (SOUTH, SOUTH_JURISDICTION)):
        doc = load_synthetic_document(
            document_id=doc_id,
            document_name=TITLES[doc_id],
            pages=PAGES[doc_id],
            jurisdiction=jur,
            authority="Synthetic Council",
        )
        packages.append(pipeline.extract_and_export(doc))
    return {"mode": "synthetic-demo", "packages": packages}


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="BuildMind offline regulation rule extraction CLI")
    sub = parser.add_subparsers(dest="command", required=True)

    extract_cmd = sub.add_parser("extract", help="Extract PENDING candidates from a hash-verified corpus manifest")
    extract_cmd.add_argument("--corpus-root", required=True)
    extract_cmd.add_argument("--manifest", required=True)
    extract_cmd.add_argument("--step4", action="store_true")
    extract_cmd.add_argument("--out-dir", required=True)

    demo_cmd = sub.add_parser("synthetic-demo", help="Run offline extraction on the repository synthetic corpus")
    demo_cmd.add_argument("--out", default="")

    args = parser.parse_args(argv)

    if args.command == "synthetic-demo":
        output = _run_synthetic_demo()
        rendered = json.dumps(output, indent=2)
        if args.out:
            out_path = Path(args.out)
            out_path.parent.mkdir(parents=True, exist_ok=True)
            out_path.write_text(rendered + "\n", encoding="utf-8")
        else:
            print(rendered)
        return 0

    docs = load_verified_documents(args.corpus_root, args.manifest, step4=args.step4)
    out_dir = Path(args.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    pipeline = ExtractionPipeline(ExtractionConfig(ai_provider="none", synthetic_mode=False))
    summary = []
    for doc in docs:
        package = pipeline.extract_and_export(doc)
        out_file = out_dir / f"{doc.document_id[:16]}.review.json"
        out_file.write_text(json.dumps(package, indent=2) + "\n", encoding="utf-8")
        summary.append(
            {
                "documentId": doc.document_id,
                "jobId": package["jobId"],
                "candidates": package["reviewSummary"]["pendingReviewCount"],
                "quarantined": package["reviewSummary"]["quarantinedCount"],
                "conflicts": package["reviewSummary"]["conflictCount"],
                "outFile": str(out_file),
            }
        )
    print(json.dumps({"extractedDocuments": len(summary), "legalStatusVerified": False, "active": False, "results": summary}, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))

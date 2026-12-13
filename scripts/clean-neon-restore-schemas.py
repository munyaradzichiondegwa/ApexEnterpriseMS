#!/usr/bin/env python3
"""Emit DROP SCHEMA statements for restore-target schemas absent from source metadata."""
import json
import sys
from pathlib import Path


def main() -> int:
    if len(sys.argv) != 3:
        raise SystemExit("usage: clean-neon-restore-schemas.py SOURCE_METADATA TARGET_SCHEMA_LIST")
    metadata = json.loads(Path(sys.argv[1]).read_text(encoding="utf-8"))
    source_counts = metadata.get("schemaObjectCounts")
    if not isinstance(source_counts, dict) or not source_counts or "public" not in source_counts:
        raise SystemExit("source schema metadata is missing or incomplete; refusing to clean restore target")
    source_schemas = set(source_counts)
    for raw_name in Path(sys.argv[2]).read_text(encoding="utf-8").splitlines():
        schema = raw_name.strip()
        if not schema or schema in source_schemas:
            continue
        escaped = schema.replace('"', '""')
        print(f'DROP SCHEMA IF EXISTS "{escaped}" CASCADE;')
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

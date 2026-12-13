#!/usr/bin/env python3
"""Emit cleanup SQL for restore-only extensions and schemas absent from source metadata."""
import json
import sys
from pathlib import Path


def main() -> int:
    if len(sys.argv) != 4:
        raise SystemExit(
            "usage: clean-neon-restore-schemas.py SOURCE_METADATA TARGET_SCHEMA_LIST TARGET_EXTENSION_LIST"
        )
    metadata = json.loads(Path(sys.argv[1]).read_text(encoding="utf-8"))
    source_counts = metadata.get("schemaObjectCounts")
    source_extensions = metadata.get("extensions")
    if not isinstance(source_counts, dict) or not source_counts or "public" not in source_counts:
        raise SystemExit("source schema metadata is missing or incomplete; refusing to clean restore target")
    if not isinstance(source_extensions, list) or not source_extensions:
        raise SystemExit("source extension metadata is missing or incomplete; refusing to clean restore target")
    source_schemas = set(source_counts)
    source_extension_names = {
        item.get("name") for item in source_extensions
        if isinstance(item, dict) and isinstance(item.get("name"), str)
    }
    if not source_extension_names or len(source_extension_names) != len(source_extensions):
        raise SystemExit("source extension metadata contains invalid entries; refusing to clean restore target")

    # Drop extension-owned objects first; DROP SCHEMA CASCADE alone would
    # otherwise remove these extensions from the catalog as a side effect.
    for raw_name in Path(sys.argv[3]).read_text(encoding="utf-8").splitlines():
        extension = raw_name.strip()
        if not extension or extension in source_extension_names:
            continue
        escaped = extension.replace('"', '""')
        print(f'DROP EXTENSION IF EXISTS "{escaped}" CASCADE;')

    for raw_name in Path(sys.argv[2]).read_text(encoding="utf-8").splitlines():
        schema = raw_name.strip()
        if not schema or schema in source_schemas:
            continue
        escaped = schema.replace('"', '""')
        print(f'DROP SCHEMA IF EXISTS "{escaped}" CASCADE;')
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

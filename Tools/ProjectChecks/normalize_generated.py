#!/usr/bin/env python3
"""Normalize generated text files: strip trailing whitespace and EOF blank lines."""

import argparse
import sys
from pathlib import Path

TEXT_EXTENSIONS = {".cs", ".json"}


def iter_files(paths):
    for raw in paths:
        path = Path(raw)
        if path.is_file():
            yield path
        elif path.is_dir():
            for child in sorted(path.rglob("*")):
                if child.is_file() and child.suffix.lower() in TEXT_EXTENSIONS:
                    yield child


def normalize_file(path):
    text = path.read_text(encoding="utf-8")
    lines = [line.rstrip() for line in text.splitlines()]
    while lines and lines[-1] == "":
        lines.pop()
    normalized = "\n".join(lines) + "\n" if lines else ""
    if normalized != text:
        path.write_text(normalized, encoding="utf-8")
        return True
    return False


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("paths", nargs="+", help="generated directories or files")
    parser.add_argument("--quiet", action="store_true")
    arguments = parser.parse_args()
    changed = [path for path in iter_files(arguments.paths) if normalize_file(path)]
    if not arguments.quiet:
        print(f"normalize_generated: {len(changed)} file(s) normalized")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

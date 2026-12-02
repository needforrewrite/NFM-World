#!/usr/bin/env python3
"""Packs the data the asset preview mounts into one archive.

An allowlist, not the full game's exclusion list: the preview shows a single self-contained radpack,
so it needs the error mesh a stage falls back to and one text font (which stands in for every font
family - see AposGraphics). Everything else in the data tree - the other fonts, images, sounds, the
stock models, stages, gamemodes, AIs, music - is load-bearing for the game and dead weight here.

Usage: pack_preview_data.py <output.zip> <data-root> [<data-root> ...]
Run by the PackPreviewData target in NFMWorld.Browser.Preview.csproj.
"""

import importlib.util
import os
import sys
import zipfile

REQUIRED = (
    "data/models/error.rad",
    "data/fonts/NotoSans-Regular.ttf",
    # The baked distance-field atlas; absent or stale only costs a slower first draw, so optional.
)
OPTIONAL = ("data/fonts/NotoSans-Regular.msdf",)


def load_pack_data():
    # Importing the full head's packer must not leave a __pycache__ in its directory.
    sys.dont_write_bytecode = True
    path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "NFMWorld.Browser", "pack_data.py")
    spec = importlib.util.spec_from_file_location("pack_data", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def main() -> int:
    if len(sys.argv) < 3:
        print(__doc__)
        return 2

    output, roots = os.path.abspath(sys.argv[1]), sys.argv[2:]
    pack_data = load_pack_data()
    os.makedirs(os.path.dirname(output), exist_ok=True)

    wanted = set(REQUIRED) | set(OPTIONAL)
    found = {}

    # Roots come in priority order and the first copy of a name wins, like the game's own packer.
    for path, name in pack_data.iter_files(roots):
        if name in wanted and name not in found:
            found[name] = path

    missing = [name for name in REQUIRED if name not in found]

    if missing:
        print(f"preview data: missing {', '.join(missing)}", file=sys.stderr)

        return 1

    # Deflated: the font atlas is float data that compresses like text, and ZipArchive inflates on read.
    with zipfile.ZipFile(output, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for name in sorted(found):
            archive.write(found[name], name)

    size = sum(os.path.getsize(path) for path in found.values())
    print(f"preview data: {len(found)} files, {size / 1048576:.2f} MB -> {output} ({os.path.getsize(output) / 1048576:.2f} MB)")

    return 0


if __name__ == "__main__":
    sys.exit(main())

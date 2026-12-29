"""Bundle the two independently mounted world archives for a local installation."""

import hashlib
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile

DIST = Path("dist")
files = [DIST / name for name in ("blahhh.vpk", "blahhh_skybox.vpk")]
archive = DIST / "blahhh-original-textures.zip"
with ZipFile(archive, "w", ZIP_DEFLATED, compresslevel=3) as out:
    for file in files:
        out.write(file, f"maps/{file.name}")

with ZipFile(archive) as check:
    if check.testzip() is not None:
        raise ValueError("Invalid archive")
    for file in files:
        with file.open("rb") as src, check.open(f"maps/{file.name}") as dst:
            if (
                hashlib.file_digest(src, "sha256").digest()
                != hashlib.file_digest(dst, "sha256").digest()
            ):
                raise ValueError(f"VPK changed while archiving {file}")
print(f"Verified {archive}")

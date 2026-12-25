"""Build the download map for repairing individual files from split ZIP releases."""
import gzip
import hashlib
import json
from pathlib import Path
import struct
import sys
import zipfile


def build(archive):
    assets = Path(__file__).resolve().parents[1] / "Launcher" / "Assets"
    config = json.loads((assets.parent / "server.json").read_text(encoding="utf-8-sig"))
    with open(archive, "rb") as src:
        digest = hashlib.file_digest(src, "sha256").hexdigest().upper()
        if digest != config["Sha256"].upper():
            raise ValueError("ZIP SHA-256 does not match server.json")
        with zipfile.ZipFile(src) as z:
            starter, = [e for e in z.infolist() if Path(e.filename).name == "gmzstarter_r.exe"]
            root = starter.filename[:-len("gmzstarter_r.exe")]
            entries = {}
            for entry in z.infolist():
                if entry.is_dir() or not entry.filename.startswith(root):
                    continue
                src.seek(entry.header_offset)
                header = src.read(30)
                if header[:4] != b"PK\x03\x04" or entry.compress_type not in (0, 8) or entry.flag_bits & 1:
                    raise ValueError(entry.filename)
                name_length, extra = struct.unpack_from("<HH", header, 26)
                start = entry.header_offset + 30 + name_length + extra
                entries[entry.filename[len(root):]] = [start, entry.compress_size, entry.compress_type]
    data = json.dumps({"Archive": digest, "Files": entries}, separators=(",", ":")).encode()
    (assets / "ranges.gz").write_bytes(gzip.compress(data, compresslevel=6, mtime=0))
    print(f"Mapped {len(entries)} entries")


if __name__ == "__main__":
    build(sys.argv[1])

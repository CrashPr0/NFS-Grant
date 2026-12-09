#!/usr/bin/env python3
"""Exit with an error if a WebGL build folder carries a VERA token.

Unity LZ4-compresses data.unity3d inside *.data, so a plain grep gives a false
"clean". This unpacks it, looks for the token fields, and also looks for the
exact token values from this checkout's sign-in files, if there are any. It
never prints a token.
"""
import json
import pathlib
import re
import struct
import sys

FIELDS = ("buildAuthToken", "userAuthToken")
TOKEN = re.compile(rb'"(?:buildAuthToken|userAuthToken)"\s*:\s*"[^"]')


def lz4(source, size):
    out = bytearray()
    i = 0
    while i < len(source):
        token = source[i]
        i += 1
        literal = token >> 4
        if literal == 15:
            while True:
                byte = source[i]
                i += 1
                literal += byte
                if byte != 255:
                    break
        out += source[i:i + literal]
        i += literal
        if i >= len(source):
            break
        offset = source[i] | source[i + 1] << 8
        i += 2
        match = token & 15
        if match == 15:
            while True:
                byte = source[i]
                i += 1
                match += byte
                if byte != 255:
                    break
        match += 4
        position = len(out) - offset
        while match > 0:
            chunk = out[position:position + min(match, offset)]
            out += chunk
            position += len(chunk)
            match -= len(chunk)
    assert len(out) == size, "bad LZ4 block"
    return bytes(out)


def unpack(data):
    """Every file inside a UnityWebData bundle, with UnityFS blocks decompressed."""
    p = 16
    end = struct.unpack_from("<I", data, p)[0]
    p += 4
    out = []
    while p < end:
        offset, size, name_length = struct.unpack_from("<III", data, p)
        p += 12 + name_length
        part = data[offset:offset + size]
        if not part.startswith(b"UnityFS\0"):
            out.append(part)
            continue
        q = 8
        version = struct.unpack_from(">I", part, q)[0]
        q += 4
        for _ in range(2):
            q = part.index(b"\0", q) + 1
        _, packed, unpacked_size, flags = struct.unpack_from(">qIII", part, q)
        q += 20
        if version >= 7:
            q = (q + 15) & ~15
        if flags & 0x80:
            info = part[-packed:]
        else:
            info = part[q:q + packed]
            q += packed
        if flags & 0x3F:
            info = lz4(info, unpacked_size)
        if flags & 0x200:
            q = (q + 15) & ~15
        r = 16
        count = struct.unpack_from(">i", info, r)[0]
        r += 4
        blocks = bytearray()
        for _ in range(count):
            full, small, block_flags = struct.unpack_from(">IIH", info, r)
            r += 10
            chunk = part[q:q + small]
            q += small
            assert block_flags & 0x3F in (0, 2, 3), "unknown compression"
            blocks += lz4(chunk, full) if block_flags & 0x3F else chunk
        out.append(bytes(blocks))
    return b"".join(out)


def local_tokens():
    root = pathlib.Path(__file__).resolve().parent.parent
    values = []
    for path in root.glob("Assets/VERA/Authentication/*/*.json"):
        info = json.loads(path.read_text(encoding="utf-8-sig"))
        values += [info[field].encode() for field in FIELDS if info.get(field)]
    return values


def main(folder):
    secrets = local_tokens()
    bad, unpacked = [], 0
    for path in pathlib.Path(folder).rglob("*"):
        if not path.is_file():
            continue
        data = path.read_bytes()
        if data.startswith(b"UnityWebData1.0\0"):
            data, unpacked = unpack(data), unpacked + 1
        if TOKEN.search(data) or any(secret in data for secret in secrets):
            bad.append(str(path))
    if bad:
        sys.exit(f"NOT CLEAN: VERA token in {bad}")
    if not unpacked:
        sys.exit("NOT CHECKED: no Unity data file found")
    print(f"Clean: no VERA token ({len(secrets)} local values also searched for).")


if __name__ == "__main__":
    main(sys.argv[1])

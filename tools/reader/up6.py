# lets UnityPy 1.25 read unity 6000.5 serialized files (format v23).
# v23 puts a second 16-byte hash, an int blob size, an "mhtt" magic and an int
# version in front of each typetree blob; the blob itself is unchanged.
from UnityPy.helpers import TypeTreeNode as _ttn

_orig = _ttn.TypeTreeNode.parse_blob.__func__


def _parse_blob(cls, reader, version):
    if version >= 23:
        pos = reader.Position
        reader.read_bytes(16)
        size = reader.read_int()
        magic = bytes(reader.read_bytes(4))
        if magic != b"mhtt":
            raise ValueError("no mhtt magic at %x (size %d, got %r)" % (pos, size, magic))
        reader.read_int()
        return _orig(cls, reader, 22)
    return _orig(cls, reader, version)


_ttn.TypeTreeNode.parse_blob = classmethod(_parse_blob)

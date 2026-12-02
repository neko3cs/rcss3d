"""モニターポートのフレーミング: 4 バイト Big-Endian 長プレフィックス + UTF-8 の S 式。"""

from __future__ import annotations

import struct

_HEADER = struct.Struct(">I")
MAX_FRAME_BYTES = 64 * 1024 * 1024


def encode_frame(text: str) -> bytes:
    payload = text.encode("utf-8")
    return _HEADER.pack(len(payload)) + payload


class FrameDecoder:
    """TCP のバイト列を逐次投入し、完成したメッセージ文字列を取り出す。"""

    def __init__(self) -> None:
        self._buf = bytearray()

    def feed(self, data: bytes) -> list[str]:
        self._buf.extend(data)
        messages: list[str] = []
        while len(self._buf) >= _HEADER.size:
            (length,) = _HEADER.unpack_from(self._buf)
            if length > MAX_FRAME_BYTES:
                raise ValueError(f"frame too large: {length} bytes")
            end = _HEADER.size + length
            if len(self._buf) < end:
                break
            messages.append(self._buf[_HEADER.size:end].decode("utf-8", errors="replace"))
            del self._buf[:end]
        return messages

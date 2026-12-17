"""VMC 송신기가 쓰는 OSC 1.0 메시지와 번들. 표준 라이브러리(struct)만 쓴다(이슈 #37 결정 1 "가").

다루는 형식은 VMC에 필요한 것뿐이다. 인자는 `i`(int32), `f`(float32), `s`(UTF-8 문자열)이고 모두
big-endian이다. 문자열은 끝에 NUL을 붙이고 4바이트 배수가 되도록 NUL로 채운다(NUL이 적어도 하나).

- 메시지: 주소 문자열, 형식 태그 문자열(`,` 뒤에 인자마다 한 글자), 인자들.
- 번들: `#bundle\\0`, 시각 태그 8바이트(1 = 바로), 원소마다 int32 크기와 그 메시지.

`pack_bundles`는 메시지들을 순서대로 담아, 번들 하나가 정한 크기(기본 1500바이트)를 넘지 않게 나눈다.
`decode`는 송신기 확인과 테스트를 위한 읽기이고 중첩 번들도 푼다. 깨진 입력은 None이다.
"""

import struct

BUNDLE_TAG = b"#bundle\x00"
IMMEDIATELY = 1  # OSC 시각 태그 0x0000000000000001
BUNDLE_HEADER_SIZE = len(BUNDLE_TAG) + 8
MAX_DATAGRAM = 1500
MAX_DEPTH = 8


def encode_string(text):
    raw = text.encode("utf-8") + b"\x00"
    return raw + b"\x00" * (-len(raw) % 4)


def encode_message(address, *args):
    """인자는 int → i, float → f, str → s. bool은 받지 않는다."""
    tags = ","
    body = []
    for arg in args:
        if isinstance(arg, bool):
            raise TypeError("bool argument is not supported")
        if isinstance(arg, int):
            tags += "i"
            body.append(struct.pack(">i", arg))
        elif isinstance(arg, float):
            tags += "f"
            body.append(struct.pack(">f", arg))
        elif isinstance(arg, str):
            tags += "s"
            body.append(encode_string(arg))
        else:
            raise TypeError(f"unsupported OSC argument: {type(arg).__name__}")
    return encode_string(address) + encode_string(tags) + b"".join(body)


def encode_bundle(messages, time_tag=IMMEDIATELY):
    parts = [BUNDLE_TAG, struct.pack(">Q", time_tag)]
    for m in messages:
        parts.append(struct.pack(">i", len(m)))
        parts.append(m)
    return b"".join(parts)


def pack_bundles(messages, limit=MAX_DATAGRAM):
    """메시지들을 순서대로 번들에 담는다. 번들 하나가 limit 바이트를 넘으면 다음 번들로 넘긴다."""
    bundles = []
    current = []
    size = BUNDLE_HEADER_SIZE
    for m in messages:
        need = 4 + len(m)
        if BUNDLE_HEADER_SIZE + need > limit:
            raise ValueError(f"OSC message of {len(m)} bytes does not fit in a {limit}-byte bundle")
        if current and size + need > limit:
            bundles.append(encode_bundle(current))
            current = []
            size = BUNDLE_HEADER_SIZE
        current.append(m)
        size += need
    if current:
        bundles.append(encode_bundle(current))
    return bundles


def _read_string(data, offset):
    end = data.find(b"\x00", offset)
    if end < 0:
        return None, offset
    padded = end + 1 + (-(end + 1 - offset) % 4)
    if padded > len(data) or any(data[end + 1:padded]):
        return None, offset
    try:
        return data[offset:end].decode("utf-8"), padded
    except UnicodeDecodeError:
        return None, offset


def decode_message(data):
    """(주소, 인자 튜플) 또는 None."""
    address, offset = _read_string(data, 0)
    if not address or not address.startswith("/"):
        return None
    tags, offset = _read_string(data, offset)
    if tags is None or not tags.startswith(","):
        return None
    args = []
    for tag in tags[1:]:
        if tag == "i" or tag == "f":
            if offset + 4 > len(data):
                return None
            args.append(struct.unpack_from(">i" if tag == "i" else ">f", data, offset)[0])
            offset += 4
        elif tag == "s":
            text, offset2 = _read_string(data, offset)
            if text is None:
                return None
            args.append(text)
            offset = offset2
        else:
            return None
    if offset != len(data):
        return None
    return address, tuple(args)


def decode(data, depth=0):
    """패킷 하나(메시지나 번들) → (주소, 인자) 목록, 깨졌으면 None."""
    if data.startswith(b"#"):
        if depth >= MAX_DEPTH or not data.startswith(BUNDLE_TAG) or len(data) < BUNDLE_HEADER_SIZE:
            return None
        out = []
        offset = BUNDLE_HEADER_SIZE
        while offset < len(data):
            if offset + 4 > len(data):
                return None
            (size,) = struct.unpack_from(">i", data, offset)
            offset += 4
            if size <= 0 or size % 4 or offset + size > len(data):
                return None
            inner = decode(data[offset:offset + size], depth + 1)
            if inner is None:
                return None
            out.extend(inner)
            offset += size
        return out
    message = decode_message(data)
    return None if message is None else [message]

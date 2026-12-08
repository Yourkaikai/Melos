"""Create a deterministic local-only 110-second WAV pair with RIFF INFO tags."""
import math
import pathlib
import struct
import sys

p = pathlib.Path(sys.argv[1])
p.mkdir(exist_ok=True, parents=True)
sr = 44100
def chunk(tag, data):
    return tag + struct.pack("<I", len(data)) + data + (b"\0" if len(data) % 2 else b"")
for suffix, hz in (("Alpha", 440), ("Beta", 660)):
    title = f"MelosQA-Tone-{suffix}"
    samples = b"".join(struct.pack("<h", round(2200 * math.sin(2 * math.pi * hz * k / sr))) for k in range(sr))
    data = (b"WAVE" +
            chunk(b"fmt ", struct.pack("<HHIIHH", 1, 1, sr, sr * 2, 2, 16)) +
            chunk(b"LIST", b"INFO" + chunk(b"INAM", title.encode() + b"\0") + chunk(b"IART", b"Melos QA Fixture\0")) +
            chunk(b"data", samples * 110))
    (p / f"{title}.wav").write_bytes(b"RIFF" + struct.pack("<I", len(data)) + data)
(p / "play.m3u8").write_text("#EXTM3U\nMelosQA-Tone-Alpha.wav\nMelosQA-Tone-Beta.wav\n", encoding="utf-8")

"""Bake the editable color ramps into TA's point-sampled palette strip."""

from bisect import bisect_right
from colorsys import rgb_to_hsv
from pathlib import Path
from struct import pack
from zlib import compress, crc32


RESOLUTION = 32
NEUTRAL_SATURATION = 0.18

# Each entry contains sRGB lightness cutoffs and output colors, darkest first.
RAMPS = {
    "neutral": ((0.23, 0.48, 0.73), ("000000", "424242", "868686", "DADADA")),
    "warm": ((0.24, 0.46, 0.71), ("291B16", "73442D", "BA7B43", "F1CD7D")),
    "green": ((0.24, 0.46, 0.70), ("13271D", "345B34", "67984E", "B7CB7F")),
    "cool": ((0.23, 0.45, 0.68), ("15223C", "344F78", "558BB6", "A5D1E9")),
    "purple": ((0.26, 0.55), ("2D1D38", "754C81", "CCA2CD")),
}
# Hue ranges in degrees. Warm wraps through red at 0 degrees.
HUE_CUTOFFS = (75, 165, 260, 330)
HUE_GROUPS = ("warm", "green", "cool", "purple", "warm")
OUTPUT = Path(__file__).resolve().parents[2] / "Assets/PixelRender/Resources/MergedPaletteLut.png"


def to_linear(value):
    return value / 12.92 if value <= 0.04045 else ((value + 0.055) / 1.055) ** 2.4


def output_color(red, green, blue):
    hue, saturation, value = rgb_to_hsv(red, green, blue)
    if saturation < NEUTRAL_SATURATION or value < 0.06:
        group = "neutral"
    else:
        group = HUE_GROUPS[bisect_right(HUE_CUTOFFS, hue * 360)]
    luminance = sum(weight * to_linear(channel) for weight, channel in
                    zip((0.2126, 0.7152, 0.0722), (red, green, blue)))
    lightness = 12.92 * luminance if luminance <= 0.0031308 else 1.055 * luminance ** (1 / 2.4) - 0.055
    thresholds, colors = RAMPS[group]
    return bytes.fromhex(colors[bisect_right(thresholds, lightness)])


def png_chunk(tag, data):
    return pack(">I", len(data)) + tag + data + pack(">I", crc32(tag + data))


def bake():
    for thresholds, colors in RAMPS.values():
        if len(colors) != len(thresholds) + 1 or not all(
            low < high for low, high in zip((0,) + thresholds, thresholds + (1,))
        ):
            raise ValueError("Ramp cutoffs must increase between zero and one.")
    n = RESOLUTION
    samples = [(i + 0.5) / n for i in range(n)]
    rows = b"".join(
        b"\0" + b"".join(output_color(red, green, blue) for blue in samples for red in samples)
        for green in reversed(samples)
    )
    header = pack(">IIBBBBB", n * n, n, 8, 2, 0, 0, 0)
    OUTPUT.write_bytes(
        b"\x89PNG\r\n\x1a\n" + png_chunk(b"IHDR", header)
        + png_chunk(b"IDAT", compress(rows)) + png_chunk(b"IEND", b"")
    )


if __name__ == "__main__":
    bake()

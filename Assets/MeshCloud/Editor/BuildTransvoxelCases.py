"""Pack the official Transvoxel.cpp tables for CloudMesher.compute."""
import argparse
from pathlib import Path
import re
import struct


def table(source, name):
    return source.split(name + "[", 1)[1].split("{", 1)[1].split("};", 1)[0]


def numbers(row):
    return [int(value, 0) for value in re.findall(r"0x[0-9a-fA-F]+|\d+", row)]


def pack(source, prefix, case_count, max_triangles, reverse):
    classes = numbers(table(source, prefix + "CellClass"))
    geometry = [
        (int(count, 16) & 15, numbers(indices))
        for count, indices in re.findall(
            r"\{(0x[0-9a-fA-F]+),\s*\{([^{}]*)\}\}",
            table(source, prefix + "CellData"),
        )
    ]
    vertices = [
        numbers(row)
        for row in re.findall(r"\{([^{}]*)\}", table(source, prefix + "VertexData"))
    ]
    if len(classes) != case_count or len(vertices) != case_count:
        raise ValueError(f"Unexpected number of {prefix} cases")

    words = []
    for cell_class, edges in zip(classes, vertices):
        count, indices = geometry[cell_class & 127]
        if count > max_triangles or len(indices) != count * 3:
            raise ValueError(f"Unexpected triangle count for {prefix} class {cell_class}")
        words.append(count)
        for offset in range(0, len(indices), 3):
            a, b, c = (edges[index] & 255 for index in indices[offset:offset + 3])
            # The reference class flag handles complementation. Transition
            # faces in the compute shader also use an outward U/V basis.
            if bool(cell_class & 128) != reverse:
                b, c = c, b
            words.append(a | b << 8 | c << 16)
        words.extend([0] * (max_triangles - count))
    return words


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path, help="Official Transvoxel.cpp")
    args = parser.parse_args()
    source = args.source.read_text(encoding="utf-8-sig")
    words = pack(source, "regular", 256, 5, False) + pack(source, "transition", 512, 12, True)
    output = Path(__file__).resolve().parents[1] / "Resources/MeshCloud/TransvoxelCases.bytes"
    output.write_bytes(struct.pack(f"<{len(words)}I", *words))


if __name__ == "__main__":
    main()

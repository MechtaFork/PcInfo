"""Значок PcInfo (П-700): из общего набора MechtaFork 2026 - svg рисуется в каждом размере отдельно (16 px чёткий).

    uv run --no-project --with resvg-py --with pillow python -I -X utf8 tools/make_icon.py

Пишет src/PcInfo.App/Assets/AppIcon.ico (16, 24, 32, 48, 64, 128, 256) и docs/images/icon.png (256) для README.
"""
import io
import os
import sys

import resvg_py
from PIL import Image

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SVG = sys.argv[1] if len(sys.argv) > 1 else r"C:\Work\Projects\Media\Icons\mechtafork-2026\svg\pcinfo.svg"
SIZES = (16, 24, 32, 48, 64, 128, 256)

frames = [Image.open(io.BytesIO(bytes(resvg_py.svg_to_bytes(svg_path=SVG, width=s, height=s)))).convert("RGBA") for s in SIZES]
ico = os.path.join(ROOT, "src", "PcInfo.App", "Assets", "AppIcon.ico")
frames[-1].save(ico, format="ICO", sizes=[f.size for f in frames], append_images=frames[:-1])
frames[-1].save(os.path.join(ROOT, "docs", "images", "icon.png"))
print("значок:", ico, [f.size for f in frames])

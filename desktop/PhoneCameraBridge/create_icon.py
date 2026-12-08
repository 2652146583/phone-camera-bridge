"""Regenerate camera.ico with Pillow (build-time only)."""

from pathlib import Path
from PIL import Image, ImageDraw

size = 256
image = Image.new("RGBA", (size, size), (0, 0, 0, 0))
draw = ImageDraw.Draw(image)
draw.rounded_rectangle((13, 13, 243, 243), radius=55, fill=(15, 31, 47, 255))
draw.rounded_rectangle((44, 79, 179, 183), radius=27, fill=(73, 190, 215, 255))
draw.polygon([(170, 108), (221, 81), (221, 183), (170, 156)], fill=(73, 190, 215, 255))
draw.ellipse((87, 100, 150, 163), fill=(15, 31, 47, 255))
draw.ellipse((100, 113, 137, 150), fill=(220, 251, 255, 255))
image.save(Path(__file__).with_name("camera.ico"), format="ICO", sizes=[(16, 16), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])

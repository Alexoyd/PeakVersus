"""Draws the launcher icon (src/PeakVersusInstaller/peakversus.ico): a peak with an orange summit flag, the same
mood as the launcher header. Run with any Python that has Pillow:  python launcher_icon.py <out.ico>
"""
import sys

from PIL import Image, ImageDraw

S = 256


def draw():
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle((8, 8, S - 8, S - 8), radius=48, fill=(37, 46, 64, 255))
    d.rounded_rectangle((8, 8, S - 8, 120), radius=48, fill=(46, 58, 92, 255))
    d.rectangle((8, 80, S - 8, 130), fill=(46, 58, 92, 255))
    d.polygon([(8, 210), (70, 150), (100, 172), (150, 96), (220, 200), (248, 186), (248, 248), (8, 248)], fill=(33, 41, 60, 255))
    d.polygon([(150, 96), (128, 128), (142, 124), (152, 136), (164, 122), (176, 126)], fill=(225, 230, 240, 255))
    d.line([(150, 98), (150, 40)], fill=(242, 233, 216, 255), width=7)
    d.polygon([(153, 40), (206, 54), (153, 70)], fill=(232, 116, 42, 255))
    # Clip to the rounded square.
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle((8, 8, S - 8, S - 8), radius=48, fill=255)
    img.putalpha(Image.composite(img.getchannel("A"), Image.new("L", (S, S), 0), mask))
    return img


if __name__ == "__main__":
    draw().save(sys.argv[1], sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])

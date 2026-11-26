"""Génère Assets/app.png (512 px) et Assets/app.ico (16 → 256 px) — charte TN v2, « Icône d'application ».

Tuile Bleu TN arrondie (rayon 22 %) + éclair blanc plein et grand (≈ 78 % de la hauteur, 70 % de la largeur),
sans trait fin : lisible jusqu'à 16 px. Même dessin que le logo de la barre supérieure (MainWindow.xaml).
Lancer avec un Python qui a Pillow : python scripts/make_icon.py [aperçu.png]
"""
from pathlib import Path

from PIL import Image, ImageDraw

TILE = (15, 98, 254, 255)  # Bleu TN #0F62FE
WHITE = (255, 255, 255, 255)
SS = 8  # suréchantillonnage
ASSETS = Path(__file__).resolve().parent.parent / "Assets"

# Éclair sur grille 24x24 (bornes x 3..21, y 2..22)
BOLT = [(13, 2), (3, 14), (12, 14), (11, 22), (21, 10), (12, 10)]


def draw(size: int) -> Image.Image:
    s = size * SS
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle([0, 0, s - 1, s - 1], radius=s * 0.22, fill=TILE)
    k = s * 0.78 / 20.0
    ox = (s - 18 * k) / 2 - 3 * k
    oy = (s - 20 * k) / 2 - 2 * k
    d.polygon([(ox + x * k, oy + y * k) for x, y in BOLT], fill=WHITE)
    return img.resize((size, size), Image.LANCZOS)


def main():
    draw(512).save(ASSETS / "app.png")
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    frames = [draw(n) for n in sizes]
    frames[-1].save(ASSETS / "app.ico", sizes=[(n, n) for n in sizes], append_images=frames[:-1])
    preview = Image.new("RGBA", (sum(sizes) + 10 * len(sizes), 256), (240, 243, 247, 255))
    x = 0
    for f in frames:
        preview.paste(f, (x, 0), f)
        x += f.width + 10
    return preview


if __name__ == "__main__":
    import sys
    p = main()
    if len(sys.argv) > 1:
        p.save(sys.argv[1])

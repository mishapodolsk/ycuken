"""Генерация иконки и логотипа «Йцукен».

Знак: графитовая клавиша (у неё виден нижний торец — как у настоящей клавиши),
на ней белая «И» и отдельно нарисованная янтарная «кратка» — та самая дужка,
которая превращает «И» в «Й».

Дужка строится из двух кривых: середина выше концов, концы мягко опускаются,
толщина максимальна в середине. Это важно — кратка, нарисованная «улыбкой»
(концы вверх), читается как галочка или тильда и сразу выдаёт, что знак нарисован
на глазок, а не по букве.

Крупные размеры рисуются с запасом 4× и уменьшаются (PIL не сглаживает дуги),
мелкие (16–32 px) — с запасом 8×: там дужка занимает пару пикселей и без
сглаживания превращается в грязную точку. До 20 px клавиша рисуется плоской:
торец и блик в таком размере всё равно превращаются в грязь, а контраст нужен.
"""
import io
import math
import os
import struct

from PIL import Image, ImageDraw, ImageFilter, ImageFont

OUT = os.path.join(os.path.dirname(__file__), "..", "Assets")
os.makedirs(OUT, exist_ok=True)

GRAPHITE = (71, 85, 105)        # slate-600 — верх площадки
GRAPHITE_BOTTOM = (30, 41, 59)  # slate-800
GRAPHITE_DEEP = (15, 23, 42)    # slate-900 — торец
WHITE = (255, 255, 255, 255)
AMBER = (251, 191, 36, 255)     # amber-400 — на тёмном
AMBER_DARK = (217, 119, 6, 255)  # amber-600  — на белом
INK = (17, 24, 39, 255)
GREY = (107, 114, 128, 255)

GLYPH = "И"

# Геометрия знака. Доли от стороны знака — так один и тот же код рисует и 16 px, и 512 px.
FACE_HEIGHT = 0.912     # высота светлой площадки клавиши (остальное — торец)
FACE_TAPER = 0.016      # насколько площадка уже клавиши: даёт видимую боковую стенку
CORNER = 0.235          # радиус скругления
GLYPH_SCALE = 0.56      # размер «И» относительно стороны
BREVE_WIDTH = 0.62      # ширина дужки относительно ширины буквы
BREVE_THICKNESS = 0.046
BREVE_GAP = 0.036       # просвет между буквой и дужкой
BREVE_DEPTH = 0.18      # насколько середина дужки выше её концов


def rounded_mask(size, radius):
    mask = Image.new("L", size, 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        [0, 0, size[0] - 1, size[1] - 1], radius=radius, fill=255)
    return mask


def gradient(size, top, bottom):
    img = Image.new("RGBA", size, (0, 0, 0, 0))
    draw = ImageDraw.Draw(img)
    for y in range(size[1]):
        t = y / max(size[1] - 1, 1)
        draw.line(
            [(0, y), (size[0], y)],
            fill=tuple(round(top[i] + (bottom[i] - top[i]) * t) for i in range(3)) + (255,),
        )
    return img


def font(bold, size):
    name = "segoeuib.ttf" if bold else "segoeui.ttf"
    return ImageFont.truetype(os.path.join(os.environ["WINDIR"], "Fonts", name), size)


def draw_breve(draw, cx, endpoints_y, width, thickness, fill):
    """Кратка: середина выше концов, концы опускаются плавно, толщина растёт к середине.

    Рисуем не толстую дугу (PIL обрубает её концы квадратом), а полумесяц:
    внешняя и внутренняя кривые сходятся в точках на концах.
    """
    depth = width * BREVE_DEPTH
    steps = 64

    outer, inner = [], []
    for index in range(steps + 1):
        t = index / steps
        x = cx + (t - 0.5) * width
        taper = math.sin(math.pi * t) ** 0.65        # 0 на концах, 1 в середине
        y = endpoints_y - depth * taper              # середина выше
        outer.append((x, y - thickness * taper / 2))
        inner.append((x, y + thickness * taper / 2))

    draw.polygon(outer + inner[::-1], fill=fill)


def keycap(big, detailed):
    """Клавиша: тёмный торец снизу, светлая площадка сверху, мягкий блик по кромке."""
    if not detailed:
        body = gradient((big, big), GRAPHITE, GRAPHITE_DEEP)
        body.putalpha(rounded_mask((big, big), int(big * CORNER)))
        return body

    side = gradient((big, big), tuple(round(c * 0.62) for c in GRAPHITE), GRAPHITE_DEEP)
    side.putalpha(rounded_mask((big, big), int(big * CORNER)))

    face_w = int(big * (1 - FACE_TAPER * 2))
    face_h = int(big * FACE_HEIGHT)
    face = gradient((face_w, face_h), GRAPHITE, GRAPHITE_BOTTOM)
    face.putalpha(rounded_mask((face_w, face_h), int(big * CORNER)))

    canvas = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    canvas.alpha_composite(side)
    canvas.alpha_composite(face, (int(big * FACE_TAPER), 0))

    glow = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    ImageDraw.Draw(glow).rounded_rectangle(
        [big * (FACE_TAPER + 0.07), big * 0.035, big * (1 - FACE_TAPER - 0.07), big * 0.26],
        radius=int(big * 0.14), fill=(255, 255, 255, 26))
    canvas.alpha_composite(glow.filter(ImageFilter.GaussianBlur(big * 0.028)))
    return canvas


def ink_box(glyph_font, text):
    """Точная рамка чернил относительно точки пера (anchor='ls').

    PIL отдаёт рамку по ширине продвижения: у «И» в Segoe UI она на 8 % шире контура
    и сдвинута вправо на боковой просвет. На глаз это выглядит так, будто дужка
    съехала влево, а знак в иконке стоит не по центру. Поэтому меряем по пикселям.
    """
    size = glyph_font.size
    canvas = Image.new("L", (size * 3, size * 4), 0)
    ImageDraw.Draw(canvas).text((size, size * 2), text, font=glyph_font, fill=255, anchor="ls")

    box = canvas.getbbox()
    if box is None:
        return (0, 0, 0, 0)

    return (box[0] - size, box[1] - size * 2, box[2] - size, box[3] - size * 2)


def draw_yot(canvas, face_height, scale, fill, breve_fill, breve_thickness=None):
    """«Й» по центру площадки: буква и дужка центрируются вместе, иначе знак уезжает вниз."""
    big = canvas.size[0]
    draw = ImageDraw.Draw(canvas)

    glyph_font = font(True, int(big * scale))
    box = ink_box(glyph_font, GLYPH)
    glyph_width = box[2] - box[0]
    glyph_height = box[3] - box[1]

    thickness = breve_thickness or big * BREVE_THICKNESS
    gap = big * BREVE_GAP
    width = glyph_width * BREVE_WIDTH
    block = width * BREVE_DEPTH + thickness

    mark_height = glyph_height + gap + block
    glyph_top = face_height / 2 - mark_height / 2 + block + gap
    baseline = glyph_top - box[1]

    # Центрируем по чернилам, а не по продвижению: у «И» слева есть просвет.
    draw.text((big / 2 - (box[0] + box[2]) / 2, baseline), GLYPH,
              font=glyph_font, fill=fill, anchor="ls")
    draw_breve(draw, big / 2, glyph_top - gap, width, thickness, breve_fill)


def render_icon(size):
    detailed = size >= 24
    scale = 4 if detailed else 8
    big = size * scale

    icon = keycap(big, detailed)

    # На мелких размерах дужку делаем толще: полтора пикселя не переживают сжатие.
    thickness = None if detailed else big * 0.085
    draw_yot(icon, big * (FACE_HEIGHT if detailed else 1.0), GLYPH_SCALE,
             WHITE, AMBER, thickness)

    return icon.resize((size, size), Image.LANCZOS)


def write_ico(path, sizes):
    """ICO собираем сами: каждый размер рисуется нативно, а не даунскейлится."""
    images = [render_icon(size) for size in sizes]

    blobs = []
    for image in images:
        buffer = io.BytesIO()
        image.save(buffer, format="PNG")
        blobs.append(buffer.getvalue())

    with open(path, "wb") as file:
        file.write(struct.pack("<HHH", 0, 1, len(images)))

        offset = 6 + 16 * len(images)
        for image, blob in zip(images, blobs):
            side = 0 if image.width >= 256 else image.width
            file.write(struct.pack("<BBBBHHII", side, side, 0, 0, 1, 32, len(blob), offset))
            offset += len(blob)

        for blob in blobs:
            file.write(blob)

    print(f"icon.ico written ({', '.join(str(s) for s in sizes)})")


def build_sizes():
    """Проверка читаемости в реальных размерах иконки (сетка с увеличением 4×)."""
    sizes = [16, 20, 24, 32, 48, 64, 128]
    scale, padding = 4, 24
    step = max(sizes) * scale + padding
    canvas = Image.new("RGBA", (step * len(sizes), step + padding), (244, 245, 247, 255))

    for index, size in enumerate(sizes):
        small = render_icon(size)
        big = small.resize((size * scale, size * scale), Image.NEAREST)
        canvas.alpha_composite(big, (index * step + padding // 2, padding // 2))

    canvas.save(os.path.join(OUT, "logo-sizes.png"))
    print("logo-sizes.png written")


def build_wordmark(name, tagline):
    """Знак + название. Дужка над «Й» рисуется тем же кодом, что и в иконке."""
    scale = 2
    width, height = 1180, 360

    mark_size = 200
    mark_x = 40
    text_x = mark_x + mark_size + 34
    title_baseline = 202
    tagline_baseline = 262

    title_font = font(True, 108 * scale)
    tagline_font = font(False, 34 * scale)

    # Подпись не должна упираться в край: подбираем кегль, пока не влезет.
    available = (width - text_x - 30) * scale
    tagline_size = 34
    while tagline_size > 20:
        tagline_font = font(False, tagline_size * scale)
        if tagline_font.getlength(tagline) <= available:
            break
        tagline_size -= 1

    box = ink_box(title_font, GLYPH)
    glyph_width = box[2] - box[0]
    pen = text_x * scale - box[0]
    ink_top = title_baseline * scale + box[1]

    # Знак центрируем по всему текстовому блоку: от верха заглавных до низа подписи.
    block_center = (ink_top + tagline_baseline * scale) / 2

    canvas = Image.new("RGBA", (width * scale, height * scale), (255, 255, 255, 255))
    mark = render_icon(mark_size)
    canvas.alpha_composite(mark, (mark_x * scale, int(block_center - mark_size * scale / 2)))

    draw = ImageDraw.Draw(canvas)
    draw.text((pen, title_baseline * scale), GLYPH, font=title_font, fill=INK, anchor="ls")

    # Дужка садится почти вплотную к букве: у настоящей «Й» просвет маленький.
    draw_breve(
        draw,
        text_x * scale + glyph_width / 2,
        ink_top - 4 * scale,
        glyph_width * 0.70,
        11 * scale,
        AMBER_DARK,
    )

    # «ЦУКЕН» продолжаем с той же точки пера: так межбуквенный просвет остаётся
    # таким, каким его задаёт шрифт, и слово не распадается на две части.
    draw.text((pen + title_font.getlength(GLYPH), title_baseline * scale), name[1:],
              font=title_font, fill=INK, anchor="ls")

    draw.text((text_x * scale, tagline_baseline * scale), tagline, font=tagline_font,
              fill=GREY, anchor="ls")

    canvas.resize((width, height), Image.LANCZOS).save(os.path.join(OUT, "logo-wordmark.png"))
    print(f"logo-wordmark.png written (подпись {tagline_size}px)")


if __name__ == "__main__":
    write_ico(os.path.join(OUT, "icon.ico"), [16, 20, 24, 32, 40, 48, 64, 128, 256])
    render_icon(512).save(os.path.join(OUT, "logo.png"))
    print("logo.png written")
    build_sizes()
    build_wordmark("ЙЦУКЕН", "автопереключение раскладки RU/EN для Windows")

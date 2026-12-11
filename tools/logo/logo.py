"""Erzeugt alle Logo-Dateien von Release Master (Zeichen: Schild mit Zeitleiste).

Aufruf aus dem Repo-Wurzelordner:  python3 tools/logo/logo.py
Braucht Python 3 mit Pillow und Node mit Playwright (zum Rastern der SVGs).
Schreibt SVG, PNG, ICO (Windows) und ICNS (macOS) an ihre festen Orte im Repo.
"""
import io, json, os, re, subprocess, sys, tempfile
from PIL import Image

NAVY, BLUE, BLUE_DARK = '#0F1B2D', '#1D4ED8', '#3B82F6'
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
WWW = os.path.join(ROOT, 'src', 'ReleaseMaster', 'wwwroot')
ICONS = os.path.join(ROOT, 'installer', 'icons')


def body(m, p, a):
    """Das Zeichen im 64er-Raster: m = Schild, p = Zeitleiste, a = Freigabe-Punkt."""
    return f'''<path d="M32 3.5 L54.5 11.5 V30 C54.5 45 44.5 55.5 32 60.5 C19.5 55.5 9.5 45 9.5 30 V11.5 Z" fill="{m}"/>
<path d="M24 18 V42" stroke="{p}" stroke-opacity=".45" stroke-width="2.4"/>
<circle cx="24" cy="18" r="3" fill="{p}" fill-opacity=".7"/>
<circle cx="24" cy="29" r="3" fill="{p}" fill-opacity=".7"/>
<rect x="31" y="16.5" width="13" height="3" rx="1.5" fill="{p}" fill-opacity=".55"/>
<rect x="31" y="27.5" width="10" height="3" rx="1.5" fill="{p}" fill-opacity=".55"/>
<circle cx="24" cy="42" r="6" fill="{a}" stroke="{m}" stroke-width="2"/>
<path d="M21.3 42.1 L23.3 44.1 L27 40.1" fill="none" stroke="#fff" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/>
<rect x="34" y="40.5" width="13" height="3" rx="1.5" fill="{p}"/>'''


def svg(inner, defs=''):
    return f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">{defs}\n{inner}\n</svg>\n'


def themed():
    """Zeichen, das sich dem hellen oder dunklen Modus anpasst (README auf GitHub).
    Nicht für die App: deren Content-Security-Policy sperrt eingebettete Stile, auch in SVG-Dateien."""
    inner = body('var(--m)', 'var(--p)', 'var(--a)')
    inner = re.sub(r'\b(fill|stroke)="(var\([^"]+\))"', r'style="\1:\2"', inner)
    inner = re.sub(r'style="([^"]+)" style="([^"]+)"', r'style="\1;\2"', inner)
    css = (f'<style>:root{{--m:{NAVY};--p:#fff;--a:{BLUE}}}'
           f'@media (prefers-color-scheme:dark){{:root{{--m:#fff;--p:{NAVY};--a:{BLUE_DARK}}}}}</style>')
    return svg(inner, '\n' + css)


def tile(x, size, radius, scale):
    """App-Symbol: weisses Schild auf marineblauer, abgerundeter Fläche."""
    off = (64 - 64 * scale) / 2
    grad = ('<defs><linearGradient id="g" x1="0" y1="0" x2=".35" y2="1">'
            f'<stop offset="0" stop-color="#1E3556"/><stop offset="1" stop-color="{NAVY}"/></linearGradient></defs>')
    return svg(f'<rect x="{x}" y="{x}" width="{size}" height="{size}" rx="{radius}" fill="url(#g)"/>\n'
               f'<g transform="translate({off:.2f} {off:.2f}) scale({scale})">{body("#fff", NAVY, BLUE_DARK)}</g>', '\n' + grad)


# Windows: Fläche fast randlos; in kleinen Grössen wird das Schild grösser, damit es lesbar bleibt.
WIN_LARGE = tile(2, 60, 13.5, .7)
WIN_SMALL = tile(0, 64, 12, .86)
# macOS: Apple-Raster (824 von 1024 px Fläche, Ecken ca. 185 px).
MAC = tile(6.25, 51.5, 11.6, .56)


def render(jobs):
    """jobs: Liste (svg-text, grösse, ziel.png). Rastert mit Chromium über Playwright."""
    with tempfile.TemporaryDirectory() as tmp:
        spec = []
        for i, (text, size, _) in enumerate(jobs):
            src = os.path.join(tmp, f'{i}.svg')
            open(src, 'w').write(text)
            spec.append({'src': src, 'size': size, 'out': os.path.join(tmp, f'{i}.png')})
        subprocess.run(['node', os.path.join(os.path.dirname(__file__), 'render.js'), json.dumps(spec)], check=True)
        return [Image.open(s['out']).convert('RGBA').copy() for s in spec]


def setup_bitmaps(shield, tile_img):
    """Bilder im Windows-Setup (WixUIBannerBmp 493x58, WixUIDialogBmp 493x312), 24-Bit-BMP ohne Transparenz."""
    banner = Image.new('RGB', (493, 58), 'white')
    small = shield.resize((44, 44), Image.LANCZOS)
    banner.paste(small, (493 - 44 - 14, 7), small)
    banner.save(os.path.join(ICONS, 'setup-banner.bmp'), format='BMP')
    dialog = Image.new('RGB', (493, 312), 'white')
    panel = Image.new('RGB', (164, 312), NAVY)
    dialog.paste(panel, (0, 0))
    big = tile_img.resize((112, 112), Image.LANCZOS)
    dialog.paste(big, (26, 28), big)
    dialog.save(os.path.join(ICONS, 'setup-dialog.bmp'), format='BMP')


def main():
    os.makedirs(ICONS, exist_ok=True)
    files = {
        os.path.join(WWW, 'logo.svg'): svg(body(NAVY, '#fff', BLUE)),
        os.path.join(WWW, 'logo-negativ.svg'): svg(body('#fff', NAVY, BLUE_DARK)),
        # Favicon als Fläche: gut sichtbar in hellen und dunklen Browser-Tabs, ohne eingebettete Stile.
        os.path.join(WWW, 'favicon.svg'): WIN_SMALL,
        os.path.join(ROOT, 'docs', 'logo.svg'): themed(),
        os.path.join(ICONS, 'app-icon-windows.svg'): WIN_LARGE,
        os.path.join(ICONS, 'app-icon-macos.svg'): MAC,
    }
    for path, text in files.items():
        open(path, 'w').write(text)

    win_sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    mac_sizes = [16, 32, 64, 128, 256, 512, 1024]
    jobs = [(WIN_SMALL if s <= 32 else WIN_LARGE, s, None) for s in win_sizes]
    jobs += [(MAC, s, None) for s in mac_sizes]
    jobs += [(WIN_SMALL, s, None) for s in (16, 32, 48)]
    jobs += [(WIN_SMALL, 180, None)]
    imgs = render(jobs)
    win, mac, favs, touch = imgs[:9], imgs[9:16], imgs[16:19], imgs[19]
    shield = render([(svg(body(NAVY, '#fff', BLUE)), 96, None), (WIN_LARGE, 128, None)])
    setup_bitmaps(*shield)

    win[-1].save(os.path.join(ICONS, 'ReleaseMaster.ico'), format='ICO',
                 sizes=[(s, s) for s in win_sizes], append_images=win[:-1])
    mac[-1].save(os.path.join(ICONS, 'ReleaseMaster.icns'), format='ICNS', append_images=mac[:-1])
    favs[-1].save(os.path.join(WWW, 'favicon.ico'), format='ICO', sizes=[(16, 16), (32, 32), (48, 48)], append_images=favs[:-1])
    touch.save(os.path.join(WWW, 'apple-touch-icon.png'))
    # PNG-Favicon für Browser ohne SVG-Favicon (z. B. Safari), 32 px.
    favs[1].save(os.path.join(WWW, 'favicon-32.png'))
    mac[5].save(os.path.join(ICONS, 'app-icon-512.png'))
    print('Logo-Dateien geschrieben.')


if __name__ == '__main__':
    sys.exit(main())

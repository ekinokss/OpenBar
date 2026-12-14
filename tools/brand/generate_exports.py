"""AgentPulse identity - reproducible SVG + PNG export generator.

Single source of truth for geometry. Writes:
  source/primary/*.svg, source/concepts/*.svg
  exports/primary-tile-dark/, primary-tile-light/   (manifest-mirroring names/sizes)
  exports/primary-unplated-dark/, primary-unplated-light/
  exports/monochrome/, exports/taskbar/*.ico, exports/concepts/, exports/preview/

Requires: Python 3.12 + Pillow 10.1 or newer. No Inkscape/ImageMagick needed.
Run:  python tools/brand/generate_exports.py  (writes assets/brand/exports; packaging set lives in packaging/AgentPulse.Package/Images)
All drawing is supersampled (3x target) then LANCZOS-downscaled.
"""
import os
from PIL import Image, ImageDraw, ImageFont

ROOT = os.environ.get("AGENTPULSE_BRAND_ROOT", os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "assets", "brand"))
EX = os.path.join(ROOT, "exports"); SRC = os.path.join(ROOT, "source")

# --- palette (see docs/IDENTITY.md) ---
INK   = (15, 27, 45, 255)      # #0F1B2D Pulse Ink
PAPER = (246, 248, 253, 255)   # #F6F8FD Pulse Paper (sampled from current tiles)
CYAN_D = (76, 194, 255, 255)   # #4CC2FF = ThemeColors dark "AccentTextFillColorPrimaryBrush" (Active)
CYAN_L = (0, 111, 184, 255)    # #006FB8 light-ground cyan (contrast-checked, spec §3)
WHITE = (255, 255, 255, 255)

# --- primary mark geometry, 256-unit grid ---
# Parent baseline y=128 -> spike (peak 72, trough 180) -> parent baseline ->
# diagonal step DOWN to the indented child baseline y=162 -> cyan live tip.
PRIMARY_PTS = [(26,128),(74,128),(100,72),(128,180),(150,128),(172,128),(188,162),(224,162)]
PRIMARY_STROKE = 24
TIP = (224, 162); TIP_R = 17
# mark bbox incl. stroke/tip:
BBOX = (14, 60, 241, 192)   # x0,y0,x1,y1  (w=227,h=132)

# concept 2: echo pulse (parent spike + smaller child spike on same baseline)
ECHO_PTS = [(26,134),(74,134),(100,66),(128,186),(152,134),(176,134),(192,98),(208,162),(220,134)]
ECHO_TIP = (226, 134)
# concept 3: parent-child nodes
def draw_nodes(d, ink, accent, tr):  # tr: (x,y)->(x,y) transform
    def L(pts, w):
        d.line([tr(p) for p in pts], fill=ink, width=int(w*tr.s), joint="curve")
        r = w/2*tr.s
        for (x,y) in [tr(p) for p in pts]:
            d.ellipse([x-r,y-r,x+r,y+r], fill=ink)
    def C(c, r, f):
        x,y = tr(c); rr = r*tr.s
        d.ellipse([x-rr,y-rr,x+rr,y+rr], fill=f)
    L([(88,108),(88,150),(172,150)], 20); L([(88,108),(88,194)], 20)
    C((88,92), 34, ink); C((188,150), 25, ink); C((88,204), 25, accent)

class Tr:
    """Map 256-grid coords into a canvas rect. s = scale, ox/oy = origin px."""
    def __init__(self, s, ox, oy): self.s, self.ox, self.oy = s, ox, oy
    def __call__(self, p): return (self.ox + p[0]*self.s, self.oy + p[1]*self.s)

def draw_mark(d, tr, ink, accent, pts=PRIMARY_PTS, stroke=PRIMARY_STROKE, tip=TIP, tip_r=TIP_R):
    d.line([tr(p) for p in pts], fill=ink, width=max(1, round(stroke*tr.s)), joint="curve")
    r = stroke/2*tr.s
    for (x,y) in [tr(p) for p in pts]:
        d.ellipse([x-r,y-r,x+r,y+r], fill=ink)
    x,y = tr(tip); rr = tip_r*tr.s
    d.ellipse([x-rr,y-rr,x+rr,y+rr], fill=accent)

def render_square(size, bg, ink, accent, mark_frac, concept="primary"):
    """Square canvas `size` px. bg None = transparent. mark_frac = mark bbox width / canvas."""
    SS = 3
    W = H = size*SS
    im = Image.new("RGBA", (W,H), bg if bg else (0,0,0,0))
    d = ImageDraw.Draw(im)
    bw, bh = BBOX[2]-BBOX[0], BBOX[3]-BBOX[1]
    s = (mark_frac*W)/bw
    ox = (W - bw*s)/2 - BBOX[0]*s
    oy = (H - bh*s)/2 - BBOX[1]*s
    tr = Tr(s, ox, oy)
    if concept == "primary":
        draw_mark(d, tr, ink, accent)
    elif concept == "echo":
        draw_mark(d, tr, ink, accent, ECHO_PTS, 23, ECHO_TIP, 18)
    elif concept == "nodes":
        draw_nodes(d, ink, accent, tr)
    return im.resize((size,size), Image.LANCZOS)

def render_rect(w,h,bg,ink,accent):
    """Wide/splash: full-bleed bg, mark centred, bbox height = 62% of canvas height."""
    SS = 3
    W,H = w*SS, h*SS
    im = Image.new("RGBA",(W,H), bg if bg else (0,0,0,0))
    d = ImageDraw.Draw(im)
    bw,bh = BBOX[2]-BBOX[0], BBOX[3]-BBOX[1]
    s = (0.62*H)/bh
    ox = (W-bw*s)/2 - BBOX[0]*s; oy = (H-bh*s)/2 - BBOX[1]*s
    draw_mark(d, Tr(s,ox,oy), ink, accent)
    return im.resize((w,h), Image.LANCZOS)

def save(im, folder, name):
    os.makedirs(folder, exist_ok=True)
    p = os.path.join(folder, name); im.save(p); return p

# manifest-mirroring size tables (measured from current packaging Images/)
APPICON_SCALE = {100:44, 125:55, 150:66, 200:88, 400:176}
TARGETSIZE = [16,24,32,48,256]
STORE = {100:50, 125:63, 150:75, 200:100, 400:200}
SMALL = {100:71, 125:89, 150:107, 200:142, 400:284}
MEDIUM = {100:150, 125:188, 150:225, 200:300, 400:600}
LARGE = {100:310, 125:388, 150:465, 200:620, 400:1240}
WIDE = {100:(310,150), 125:(388,188), 150:(465,225), 200:(620,300), 400:(1240,600)}
SPLASH = {100:(620,300), 125:(775,375), 150:(930,450), 200:(1240,600), 400:(2480,1200)}
# small-size optical compensation for plated targetsize icons (spec §5)
TARGET_FRAC = {16:0.82, 24:0.78, 32:0.74, 48:0.70, 256:0.64}

def plated_square(size):
    if size in TARGET_FRAC and size <= 256: return TARGET_FRAC[size]
    return 0.64

def export_variant(folder, bg, ink, accent):
    n = 0
    for sc, px in APPICON_SCALE.items():
        save(render_square(px, bg, ink, accent, 0.64), folder, f"AppIcon.scale-{sc}.png"); n+=1
    for px in TARGETSIZE:
        save(render_square(px, bg, ink, accent, TARGET_FRAC[px]), folder, f"AppIcon.targetsize-{px}.png"); n+=1
    for table, base in ((STORE,"StoreLogo"),(SMALL,"SmallTile"),(MEDIUM,"MediumTile"),(LARGE,"LargeTile")):
        for sc, px in table.items():
            save(render_square(px, bg, ink, accent, 0.64), folder, f"{base}.scale-{sc}.png"); n+=1
    for sc,(w,h) in WIDE.items():
        save(render_rect(w,h,bg,ink,accent), folder, f"WideTile.scale-{sc}.png"); n+=1
    for sc,(w,h) in SPLASH.items():
        save(render_rect(w,h,bg,ink,accent), folder, f"SplashScreen.scale-{sc}.png"); n+=1
    return n

def export_unplated(folder, ink, accent, altform):
    """Saved under the full manifest altform names so the folder is drop-in for Images/."""
    n = 0
    for px in TARGETSIZE:
        save(render_square(px, None, ink, accent, 0.88), folder, f"AppIcon.{altform}_targetsize-{px}.png"); n+=1
    return n

# ---------------- SVG source ----------------
def svg_mark(ink_hex, tip_hex, bg_hex=None, extra=""):
    pts = " ".join(f"{x},{y}" for x,y in PRIMARY_PTS)
    bg = f'<rect width="256" height="256" fill="{bg_hex}"/>' if bg_hex else ""
    return (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256" width="256" height="256">\n'
            f'  <title>Agent Pulse primary mark</title>\n  {bg}{extra}\n'
            f'  <polyline points="{pts}" fill="none" stroke="{ink_hex}" stroke-width="24" '
            f'stroke-linecap="round" stroke-linejoin="round"/>\n'
            f'  <circle cx="{TIP[0]}" cy="{TIP[1]}" r="{TIP_R}" fill="{tip_hex}"/>\n</svg>\n')

def write_svgs():
    P = os.path.join(SRC,"primary"); C = os.path.join(SRC,"concepts")
    os.makedirs(P, exist_ok=True); os.makedirs(C, exist_ok=True)
    files = {
      f"{P}/agentpulse-mark-on-dark.svg":      svg_mark("#F6F8FD","#4CC2FF"),
      f"{P}/agentpulse-mark-on-light.svg":     svg_mark("#0F1B2D","#006FB8"),
      f"{P}/agentpulse-tile-dark.svg":         svg_mark("#F6F8FD","#4CC2FF","#0F1B2D"),
      f"{P}/agentpulse-tile-light.svg":        svg_mark("#0F1B2D","#006FB8","#F6F8FD"),
      f"{P}/agentpulse-mono-white.svg":        svg_mark("#FFFFFF","#FFFFFF"),
      f"{P}/agentpulse-mono-ink.svg":          svg_mark("#0F1B2D","#0F1B2D"),
    }
    # concept 2: echo pulse
    epts = " ".join(f"{x},{y}" for x,y in ECHO_PTS)
    files[f"{C}/concept-echo-pulse.svg"] = (
      '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256" width="256" height="256">\n'
      '  <title>Concept 2 — echo pulse (parent spike + child spike)</title>\n'
      f'  <polyline points="{epts}" fill="none" stroke="#0F1B2D" stroke-width="23" stroke-linecap="round" stroke-linejoin="round"/>\n'
      f'  <circle cx="{ECHO_TIP[0]}" cy="{ECHO_TIP[1]}" r="18" fill="#006FB8"/>\n</svg>\n')
    # concept 3: parent-child nodes
    files[f"{C}/concept-parent-child-nodes.svg"] = (
      '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256" width="256" height="256">\n'
      '  <title>Concept 3 — parent/child session nodes</title>\n'
      '  <path d="M88,108 V150 H172 M88,108 V194" fill="none" stroke="#0F1B2D" stroke-width="20" stroke-linecap="round"/>\n'
      '  <circle cx="88" cy="92" r="34" fill="#0F1B2D"/>\n'
      '  <circle cx="188" cy="150" r="25" fill="#0F1B2D"/>\n'
      '  <circle cx="88" cy="204" r="25" fill="#006FB8"/>\n</svg>\n')
    # lockup (font-dependent; not rasterised into manifest assets)
    pts = " ".join(f"{x},{y}" for x,y in PRIMARY_PTS)
    files[f"{P}/agentpulse-lockup-horizontal.svg"] = (
      '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 960 256" width="960" height="256">\n'
      '  <title>Agent Pulse lockup (requires Segoe UI; convert text to outlines before print)</title>\n'
      f'  <polyline points="{pts}" fill="none" stroke="#0F1B2D" stroke-width="24" stroke-linecap="round" stroke-linejoin="round"/>\n'
      f'  <circle cx="{TIP[0]}" cy="{TIP[1]}" r="{TIP_R}" fill="#006FB8"/>\n'
      '  <text x="282" y="140" font-family="Segoe UI" font-size="92" font-weight="600" fill="#0F1B2D">Agent Pulse</text>\n'
      '  <text x="286" y="188" font-family="Segoe UI" font-size="27" letter-spacing="6" fill="#5A6B82">OPENCODE ACTIVITY, AT A GLANCE</text>\n</svg>\n')
    for path, content in files.items():
        with open(path,"w",encoding="utf-8",newline="\n") as f: f.write(content)
    return len(files)

# ---------------- preview/contact sheets ----------------
def font(sz):
    try: return ImageFont.truetype(os.path.join(os.environ.get("SystemRoot", "C:\\Windows"), "Fonts", "seguisb.ttf"), sz)
    except Exception: return ImageFont.load_default()

def _fit(im, box=176):
    s = im.size[0]
    if s > box:
        return im.resize((box,box), Image.LANCZOS)
    mag = max(1, box//s)
    return im.resize((s*mag, s*mag), Image.NEAREST)

def preview_sheet():
    """Contact sheet: variant columns x size rows, each fitted to a 176px box."""
    groups = [
        ("tile-dark",   [(s, lambda s=s: render_square(s, INK, PAPER, CYAN_D, 0.64 if s>48 else TARGET_FRAC.get(s,0.64))) for s in (256,48,32,24,16)], (255,255,255)),
        ("tile-light",  [(s, lambda s=s: render_square(s, PAPER, INK, CYAN_L, 0.64 if s>48 else TARGET_FRAC.get(s,0.64))) for s in (256,48,32,24,16)], (235,235,235)),
        ("unplated-dark", [(s, lambda s=s: render_square(s, None, PAPER, CYAN_D, 0.88)) for s in (256,48,32,24,16)], (32,32,32)),
        ("unplated-light",[(s, lambda s=s: render_square(s, None, INK, CYAN_L, 0.88)) for s in (256,48,32,24,16)], (246,248,253)),
        ("mono-white",  [(s, lambda s=s: render_square(s, None, WHITE, WHITE, 0.88)) for s in (256,48,32,24,16)], (32,32,32)),
        ("mono-ink",    [(s, lambda s=s: render_square(s, None, INK, INK, 0.88)) for s in (256,48,32,24,16)], (246,248,253)),
    ]
    cell_w, cell_h, head_h, row_label_w = 200, 196, 44, 64
    sizes = [s for s,_ in groups[0][1]]
    W = row_label_w + len(groups)*cell_w
    H = head_h + len(sizes)*cell_h
    sheet = Image.new("RGBA",(W,H),(255,255,255,255)); d = ImageDraw.Draw(sheet)
    for gi,(gname,_,bgc) in enumerate(groups):
        d.text((row_label_w+gi*cell_w+10, 12), gname, fill=(0,0,0,255), font=font(22))
    for ri,s in enumerate(sizes):
        cy = head_h + ri*cell_h
        d.text((6,cy+cell_h//2-12), f"{s}", fill=(0,0,0,255), font=font(22))
        for gi,(gname,items,bgc) in enumerate(groups):
            cx = row_label_w + gi*cell_w
            cell = Image.new("RGBA",(cell_w,cell_h),bgc+(255,))
            disp = _fit(items[ri][1]())
            cell.alpha_composite(disp, ((cell_w-disp.size[0])//2,(cell_h-disp.size[1])//2))
            sheet.alpha_composite(cell,(cx,cy))
    save(sheet.convert("RGB"), os.path.join(EX,"preview"), "contact-sheet.png")

def small_strip():
    """True-size strip: 16/24/32/48 unplated on Win11-like dark + light taskbar bars, plus enlargements."""
    bar_dark=(32,32,32,255); bar_light=(243,243,243,255)
    W = 1100
    # layout: per theme: label 36 + bar 84 + gap 12 + enlargement row (max 200) + gap 28
    H = 20 + 2*(36+84+12+200+28)
    sheet = Image.new("RGBA",(W,H),(255,255,255,255)); d = ImageDraw.Draw(sheet)
    y = 20
    for label,bar,ink,acc in (("dark taskbar (unplated-dark)",bar_dark,PAPER,CYAN_D),
                              ("light taskbar (unplated-light)",bar_light,INK,CYAN_L)):
        d.text((16,y),label,fill=(0,0,0,255),font=font(24)); y+=36
        bar_im = Image.new("RGBA",(W-32,84),bar)
        x = 12
        for s in (16,24,32,48):
            im = render_square(s,None,ink,acc,0.88)
            bar_im.alpha_composite(im,(x,(84-s)//2))
            d2 = ImageDraw.Draw(bar_im); d2.text((x,62),str(s),fill=(140,140,140,255),font=font(16))
            x+=s+22
        sheet.alpha_composite(bar_im,(16,y)); y+=96
        x = 16
        for s,mag in ((16,11),(24,7),(32,5),(48,3)):
            im0 = render_square(s,None,ink,acc,0.88)
            im = im0.resize((s*mag,s*mag),Image.NEAREST)
            cell = Image.new("RGBA",(s*mag+8,s*mag+8),bar)
            cell.alpha_composite(im,(4,4)); sheet.alpha_composite(cell,(x,y))
            d.text((x+4,y+s*mag+12),f"{s}px x{mag}",fill=(0,0,0,255),font=font(18))
            x+=s*mag+28
        y += 200+28
    save(sheet.convert("RGB"), os.path.join(EX,"preview"), "small-size-strip.png")

def concept_sheet():
    """Echo + nodes concepts composited on ink and paper grounds at 256/48/16 (fitted)."""
    groups = [
        ("echo on ink",   lambda s: render_square(s, INK, PAPER, CYAN_D, 0.88, concept="echo"), INK),
        ("echo on paper", lambda s: render_square(s, PAPER, INK, CYAN_L, 0.88, concept="echo"), PAPER),
        ("nodes on ink",  lambda s: render_square(s, INK, PAPER, CYAN_D, 0.88, concept="nodes"), INK),
        ("nodes on paper",lambda s: render_square(s, PAPER, INK, CYAN_L, 0.88, concept="nodes"), PAPER),
    ]
    sizes = (256,48,16); cell_w, cell_h, head_h, row_label_w = 220, 196, 44, 56
    W = row_label_w + len(groups)*cell_w; H = head_h + len(sizes)*cell_h
    sheet = Image.new("RGBA",(W,H),(255,255,255,255)); d = ImageDraw.Draw(sheet)
    for gi,(gname,_,_) in enumerate(groups):
        d.text((row_label_w+gi*cell_w+10,12), gname, fill=(0,0,0,255), font=font(22))
    for ri,s in enumerate(sizes):
        cy = head_h + ri*cell_h
        d.text((6,cy+cell_h//2-12), f"{s}", fill=(0,0,0,255), font=font(22))
        for gi,(_,fn,_) in enumerate(groups):
            cx = row_label_w + gi*cell_w
            disp = _fit(fn(s))
            cell = Image.new("RGBA",(cell_w,cell_h),(255,255,255,255))
            cell.alpha_composite(disp, ((cell_w-disp.size[0])//2,(cell_h-disp.size[1])//2))
            sheet.alpha_composite(cell,(cx,cy))
    save(sheet.convert("RGB"), os.path.join(EX,"preview"), "concepts-sheet.png")

def main():
    for sub in ("primary-tile-dark","primary-tile-light","primary-unplated-dark","primary-unplated-light","monochrome","taskbar","concepts","preview"):
        os.makedirs(os.path.join(EX,sub), exist_ok=True)
    os.makedirs(os.path.join(SRC,"primary"), exist_ok=True); os.makedirs(os.path.join(SRC,"concepts"), exist_ok=True)
    print("SVGs:", write_svgs())
    print("tile-dark (manifest mirror):", export_variant(os.path.join(EX,"primary-tile-dark"), INK, PAPER, CYAN_D))
    print("tile-light:", export_variant(os.path.join(EX,"primary-tile-light"), PAPER, INK, CYAN_L))
    print("unplated-dark:", export_unplated(os.path.join(EX,"primary-unplated-dark"), PAPER, CYAN_D, "altform-unplated"))
    print("unplated-light:", export_unplated(os.path.join(EX,"primary-unplated-light"), INK, CYAN_L, "altform-lightunplated"))
    # monochrome (transparent, key sizes)
    for s in (16,24,32,48,256):
        save(render_square(s,None,WHITE,WHITE,0.88), os.path.join(EX,"monochrome"), f"mono-white-{s}.png")
        save(render_square(s,None,INK,INK,0.88), os.path.join(EX,"monochrome"), f"mono-ink-{s}.png")
    print("monochrome: 10")
    # taskbar .ico (unplated dark + light)
    for name,ink,acc in (("AgentPulse.ico",PAPER,CYAN_D),("AgentPulse-light.ico",INK,CYAN_L)):
        master = render_square(256,None,ink,acc,0.88)
        master.save(os.path.join(EX,"taskbar",name), format="ICO",
                    sizes=[(16,16),(24,24),(32,32),(48,48),(64,64),(128,128),(256,256)])
    print("ico: 2")
    # concepts (light-ground + dark-ground 256, plus echo small strip source)
    save(render_square(256,None,INK,CYAN_L,0.88,concept="echo"), os.path.join(EX,"concepts"), "concept-echo-on-light-256.png")
    save(render_square(256,None,PAPER,CYAN_D,0.88,concept="echo"), os.path.join(EX,"concepts"), "concept-echo-on-dark-256.png")
    save(render_square(256,None,INK,CYAN_L,0.88,concept="nodes"), os.path.join(EX,"concepts"), "concept-nodes-on-light-256.png")
    save(render_square(256,None,PAPER,CYAN_D,0.88,concept="nodes"), os.path.join(EX,"concepts"), "concept-nodes-on-dark-256.png")
    print("concepts: 4")
    preview_sheet(); small_strip(); concept_sheet()
    print("preview: contact-sheet.png, small-size-strip.png, concepts-sheet.png")

if __name__ == "__main__":
    main()


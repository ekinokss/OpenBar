"""Verify identity exports against the current repo packaging set.

Checks: every current Images/ file has a same-named, same-size counterpart in
primary-tile-dark (plated) or the unplated folders; alpha behaviour (plated =
opaque corners, unplated = transparent corners); mono + ico presence;
contrast ratios. Prints a SHA-256 inventory table (see docs/IDENTITY.md).
Exit code non-zero on any failure.
Run: python tools/brand/verify_exports.py
"""
import hashlib, os, sys
from PIL import Image

ROOT = os.environ.get("AGENTPULSE_BRAND_ROOT", os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "assets", "brand"))
REPO_IMAGES = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "packaging", "AgentPulse.Package", "Images")
EX = os.path.join(ROOT, "exports")

def sha256(p):
    h = hashlib.sha256()
    with open(p,"rb") as f:
        for chunk in iter(lambda: f.read(1<<20), b""): h.update(chunk)
    return h.hexdigest().upper()

def lum(hexc):
    c = [int(hexc[i:i+2],16)/255 for i in (0,2,4)]
    c = [x/12.92 if x <= 0.03928 else ((x+0.055)/1.055)**2.4 for x in c]
    return 0.2126*c[0]+0.7152*c[1]+0.0722*c[2]
def ratio(a,b):
    la,lb = lum(a),lum(b); return (max(la,lb)+0.05)/(min(la,lb)+0.05)

fails = []
def check(cond, msg):
    print(("PASS " if cond else "FAIL ") + msg)
    if not cond: fails.append(msg)

# 1. mirror current packaging set
for name in sorted(os.listdir(REPO_IMAGES)):
    src = os.path.join(REPO_IMAGES, name)
    if not os.path.isfile(src): continue
    want = Image.open(src).size
    if "altform-lightunplated" in name:
        cand = os.path.join(EX,"primary-unplated-light", name)
    elif "altform-unplated" in name:
        cand = os.path.join(EX,"primary-unplated-dark", name)
    else:
        cand = os.path.join(EX,"primary-tile-dark", name)
    if not os.path.exists(cand):
        check(False, f"{name}: missing counterpart {cand}"); continue
    got = Image.open(cand).size
    check(got == want, f"{name}: {got} == current {want}")

# 2. alpha behaviour
for name in ("LargeTile.scale-100.png","AppIcon.targetsize-256.png","WideTile.scale-100.png"):
    im = Image.open(os.path.join(EX,"primary-tile-dark",name)).convert("RGBA")
    a = im.getchannel("A")
    check(a.getpixel((0,0))==255 and a.getpixel((im.width-1,im.height-1))==255,
          f"tile-dark {name}: corners opaque (full-bleed tile)")
for folder,fn in (("primary-unplated-dark","AppIcon.altform-unplated_targetsize-256.png"),
                  ("primary-unplated-light","AppIcon.altform-lightunplated_targetsize-256.png")):
    im = Image.open(os.path.join(EX,folder,fn)).convert("RGBA")
    check(im.getchannel("A").getpixel((2,2))==0, f"{folder}: corners transparent")
    check(im.getchannel("A").getextrema()[1]==255, f"{folder}: mark opaque")

# 3. mono + ico + concepts + svg
for s in (16,24,32,48,256):
    for m in ("mono-white","mono-ink"):
        p = os.path.join(EX,"monochrome",f"{m}-{s}.png")
        check(os.path.exists(p) and Image.open(p).size==(s,s), f"monochrome {m}-{s}.png {s}x{s}")
for ico in ("AgentPulse.ico","AgentPulse-light.ico"):
    p = os.path.join(EX,"taskbar",ico)
    ok = os.path.exists(p) and os.path.getsize(p) > 0
    if ok:
        im = Image.open(p); ok = im.format=="ICO"
    check(ok, f"taskbar {ico} valid ICO")
for f in ("primary/agentpulse-tile-dark.svg","primary/agentpulse-mark-on-light.svg",
          "primary/agentpulse-mono-ink.svg","primary/agentpulse-lockup-horizontal.svg",
          "concepts/concept-echo-pulse.svg","concepts/concept-parent-child-nodes.svg"):
    check(os.path.exists(os.path.join(ROOT,"source",f)), f"source {f}")

# 4. contrast (WCAG relative-luminance ratios)
for fg,bg,need in [("4CC2FF","0F1B2D",3.0),("006FB8","F6F8FD",3.0),
                   ("0F1B2D","F6F8FD",7.0),("F6F8FD","0F1B2D",7.0),
                   ("006FB8","FFFFFF",4.5),("4CC2FF","202020",3.0)]:
    r = ratio(fg,bg)
    check(r >= need, f"contrast #{fg} on #{bg} = {r:.2f}:1 (>= {need})")

print()
print("=== SHA-256 inventory (exports/, source/, tools/; sizes in bytes) ===")
total = 0
for dirpath,_,files in os.walk(ROOT):
    for fn in sorted(files):
        p = os.path.join(dirpath,fn)
        rel = os.path.relpath(p, ROOT).replace(os.sep,"/")
        sz = os.path.getsize(p); total += sz
        print(f"{rel}\t{sz}\t{sha256(p)}")
print(f"TOTAL_FILES_EXCL_SPEC above; TOTAL_BYTES={total}")
print()
print("FAILURES:", len(fails))
sys.exit(1 if fails else 0)


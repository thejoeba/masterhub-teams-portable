"""The MasterHUB key style, shared by the omh-* services so their keys match the ones the hub
draws itself (masterhub-core render.rs): black background, a bold label centred near the top,
and the icon at two thirds of the key, centred and near the bottom. Text-only keys centre a
larger label. Sizes are the hub's own fractions of the 72 px key.

Load it with importlib (the services run with python -I):
    style = load_style()   # see omh-teams-watch
"""
import os

import cairo

KEY = 72
BG = (0.0, 0.0, 0.0)
FG = (1.0, 1.0, 1.0)
ICON = KEY * 2 // 3                      # 48
ICON_X = (KEY - ICON) / 2                # 12
ICON_Y = KEY - ICON - KEY // 24          # 21
FONT_EM = 1.362  # Noto Sans: the hub sizes text by ascent + descent, cairo by the em
BADGE_RED = (0.80, 0.15, 0.15)
MIN_PX = 11  # the hub goes down to 7 px; below about 11 a label can't be read on the keypad


def label(cr, text, has_icon=True, rgb=FG, y=None, px=None, max_width=None):
    """Draw `text` the way the hub draws a key label: bold, centred around `y`, shrinking by
    whole pixels to fit (down to MIN_PX, still readable), then cut with … if it still doesn't."""
    y = KEY * (0.14 if has_icon else 0.5) if y is None else y
    px = KEY * (0.2 if has_icon else 0.28) if px is None else px
    max_width = KEY * 0.9 if max_width is None else max_width
    cr.select_font_face("Sans", cairo.FONT_SLANT_NORMAL, cairo.FONT_WEIGHT_BOLD)
    while True:
        cr.set_font_size(px / FONT_EM)
        if cr.text_extents(text).x_advance <= max_width or px <= MIN_PX:
            break
        px -= 1
    line = text
    while len(line) > 1 and cr.text_extents(line + ("…" if line != text else "")).x_advance > max_width:
        line = line[:-1]
    if line != text:
        line = line.rstrip() + "…"
    asc, desc = cr.font_extents()[:2]
    cr.set_source_rgb(*rgb)
    cr.move_to((KEY - cr.text_extents(line).x_advance) / 2, y + (asc - desc) / 2)
    cr.show_text(line)


def background(cr, rgb=BG):
    cr.set_source_rgb(*rgb)
    cr.paint()


FADED = (0.45, 0.45, 0.48)  # the label of an idle key
FADED_ALPHA = 0.3           # its icon


HOME_PROFILE = "Desktop"
HUB_CONFIG = (os.path.join(os.environ["APPDATA"], "openmasterhub", "config.toml") if os.name == "nt"
              else os.path.expanduser("~/.config/openmasterhub/config.toml"))


def stat_slots(profile, keys):
    """(keys, priority) a stats-row module should claim on this profile: all of them at the
    home page's priority 4 on the home page, elsewhere only the slots that page leaves blank
    (no key, or a background only) at priority 1, so the page's own services draw over them."""
    if profile == HOME_PROFILE:
        return tuple(keys), 4
    try:
        import tomllib
        cfg = tomllib.load(open(HUB_CONFIG, "rb"))
        page = next(p for p in cfg["profile"] if p["name"] == profile)["page"][0]
    except (OSError, ValueError, StopIteration, KeyError, IndexError):
        return (), 1
    used = {k["index"] for k in page.get("key", []) if set(k) - {"index", "background"}}
    return tuple(k for k in keys if k not in used), 1


def icon(cr, surface, alpha=1.0):
    """Paint an image surface into the standard icon box, scaled to fit (faded below alpha 1)."""
    s = min(ICON / surface.get_width(), ICON / surface.get_height())
    cr.save()
    cr.translate(ICON_X + (ICON - surface.get_width() * s) / 2, ICON_Y + (ICON - surface.get_height() * s) / 2)
    cr.scale(s, s)
    cr.set_source_surface(surface, 0, 0)
    cr.get_source().set_filter(cairo.FILTER_BEST)
    cr.paint_with_alpha(alpha)
    cr.restore()


def badge(cr, count, fill=BADGE_RED, text_rgb=FG):
    """A count badge on the icon's top-right corner."""
    txt = str(count) if count < 100 else "99+"
    cr.select_font_face("Sans", cairo.FONT_SLANT_NORMAL, cairo.FONT_WEIGHT_BOLD)
    cr.set_font_size(11)
    w = max(18, cr.text_extents(txt).x_advance + 8)
    bx, by = ICON_X + ICON - w / 2, ICON_Y - 3
    cr.set_source_rgb(*fill)
    cr.new_sub_path()
    cr.arc(bx + 9, by + 9, 9, 1.5708, 4.7124)
    cr.arc(bx + w - 9, by + 9, 9, 4.7124, 1.5708)
    cr.close_path()
    cr.fill()
    cr.set_source_rgb(*text_rgb)
    cr.move_to(bx + (w - cr.text_extents(txt).x_advance) / 2, by + 13)
    cr.show_text(txt)


def dot(cr, rgb, ring=BG):
    """A presence dot on the icon's bottom-right corner."""
    cx, cy = ICON_X + ICON - 6, ICON_Y + ICON - 6
    cr.set_source_rgb(*ring)
    cr.arc(cx, cy, 8, 0, 6.2832)
    cr.fill()
    cr.set_source_rgb(*rgb)
    cr.arc(cx, cy, 6, 0, 6.2832)
    cr.fill()

# The colours of text-only action keys (the config's `background`), one role each.
GO = "#1f7a3a"        # primary actions and views: Run, Build, PR views, Approve, New
VIEW = "#2b4a6f"      # links, toggles and lookups: Web links, Viewed/Split, Find, Share
SECONDARY = "#4b3a78" # secondary actions: git, terminal, Logcat, Raise hand, Merge
DANGER = "#a4262c"    # stop and destructive: Stop, Leave, Kick, Muted
NAV = "#3a3a46"       # navigation and neutral states: Home, Mic, Camera

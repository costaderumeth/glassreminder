# Glass Reminders — Blender render progress on the island.
# Installed by Glass Reminders into Blender's "scripts/startup" folder, so it runs when Blender starts.
# It only starts the local Glass Reminders app with a progress number; nothing goes on the internet.
# To remove it: delete this file from %APPDATA%\Blender Foundation\Blender\<version>\scripts\startup.

import bpy, os, re, subprocess, time
from bpy.app.handlers import persistent

EXE = r"__GLASS_REMINDERS_EXE__"
_state = {"frames": 1, "done": 0, "last": 0.0, "pct": -1, "name": "", "start": 0.0}
_rx_cycles = re.compile(r"Sample (\d+)/(\d+)")
_rx_eevee = re.compile(r"Rendering (\d+) / (\d+) samples")


def _send(*args):
    if not os.path.exists(EXE):
        return
    try:
        subprocess.Popen([EXE] + [str(a) for a in args], creationflags=0x08000000, close_fds=True)   # no console window
    except Exception:
        pass


def _scene_name(scene):
    name = bpy.path.basename(bpy.data.filepath) or "Untitled"
    return os.path.splitext(name)[0]


def _report(fraction, detail, force=False):
    pct = max(0, min(100, int(fraction * 100)))
    now = time.time()
    if not force and (pct == _state["pct"] or now - _state["last"] < 0.7):
        return
    _state["pct"], _state["last"] = pct, now
    _send("--progress", "blender", pct, "Rendering " + _state["name"], detail)


@persistent
def _on_init(scene, *a):
    s = scene
    _state.update(frames=1, done=0, pct=-1, last=0.0, name=_scene_name(s), start=time.time())
    _report(0, "Blender · starting", force=True)


@persistent
def _on_pre(scene, *a):
    # an animation renders many frames; we know it's an animation once a 2nd frame starts
    s = scene
    total = max(1, (s.frame_end - s.frame_start) // max(1, s.frame_step) + 1)
    _state["frames"] = total if _state["done"] > 0 else 1


@persistent
def _on_post(scene, *a):
    _state["done"] += 1


@persistent
def _on_stats(stats, *a):
    text = stats if isinstance(stats, str) else ""
    m = _rx_cycles.search(text) or _rx_eevee.search(text)
    frac_frame = (int(m.group(1)) / max(1, int(m.group(2)))) if m else 0.0
    frames = max(1, _state["frames"])
    if _state["done"] >= frames:  # still image or last frame
        frames = _state["done"] + 1
    overall = (_state["done"] + frac_frame) / frames if frames > 1 else frac_frame
    detail = ("Frame %d of %d · " % (_state["done"] + 1, frames) if frames > 1 else "") + "Blender"
    _report(overall, detail)


def _elapsed():
    secs = int(time.time() - _state["start"])
    return "%d min %02d s" % (secs // 60, secs % 60) if secs >= 60 else "%d s" % secs


@persistent
def _on_complete(scene, *a):
    _send("--finish", "blender", "Render finished — " + _state["name"], "Took " + _elapsed())


@persistent
def _on_cancel(scene, *a):
    _send("--finish", "blender", "Render cancelled", "Blender", "--failed")


_handlers = [
    ("render_init", _on_init), ("render_pre", _on_pre), ("render_post", _on_post),
    ("render_stats", _on_stats), ("render_complete", _on_complete), ("render_cancel", _on_cancel),
]


def register():
    for name, fn in _handlers:
        lst = getattr(bpy.app.handlers, name, None)
        if lst is not None and fn not in lst:
            lst.append(fn)


def unregister():
    for name, fn in _handlers:
        lst = getattr(bpy.app.handlers, name, None)
        if lst is not None and fn in lst:
            lst.remove(fn)


if __name__ == "__main__":
    register()

"""
Write golden fixtures from the Python engine. The C# engine must reproduce them.

Run:  python tools/make_golden.py

Each fixture is a made-up draft plus a list of steps. After every step the file
records the result, the error (if any), the whole draft, the side state and the
view. Ids come from a counter, so the C# engine must create ids in the same order.

Clip selectors in step arguments, resolved against the view before the step:
    {"$clips": [0, 2]}  ids of clips by position (tracks in order, clips in order)
    {"$clip": 1}        one clip id
    {"$track": 0}       a track id by position among the text tracks
Edits that create ids while looping over a set (glow on several clips at once)
are avoided: Python's set order cannot be reproduced.
"""
import json
import os
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
os.environ["HOME"] = os.environ["USERPROFILE"] = tempfile.mkdtemp()
sys.path.insert(0, str(ROOT))
import engine  # noqa: E402
from engine import EditError, Editor  # noqa: E402

OUT = ROOT / "tests" / "fixtures"
COUNTER = [0]


def counter_id():
    # counter first: group ids are the first 8 characters of a new id
    COUNTER[0] += 1
    return f"{COUNTER[0]:08X}-0000-0000-0000-{COUNTER[0]:012X}"


engine.new_id = counter_id


def style(text_len, color=(1, 1, 1), size=15, start=0, **extra):
    st = {"fill": {"content": {"render_type": "solid", "solid": {"color": list(color)}}},
          "font": {"path": "C:/fonts/en.ttf", "id": ""}, "size": size, "range": [start, text_len]}
    st.update(extra)
    return st


def segment(sid, mid, start, dur, refs=(), **extra):
    s = {"id": sid, "material_id": mid, "extra_material_refs": list(refs),
         "target_timerange": {"start": start, "duration": dur}, "source_timerange": None,
         "clip": {"scale": {"x": 1.0, "y": 1.0}, "rotation": 0.0, "transform": {"x": 0.0, "y": -0.5}},
         "render_index": 14000, "track_render_index": 1}
    s.update(extra)
    return s


def text_mat(mid, content, **extra):
    m = {"id": mid, "content": json.dumps(content, ensure_ascii=False), "check_flag": 7,
         "text_color": "#FFFFFF", "font_size": 15.0, "type": "text"}
    m.update(extra)
    return m


def draft(segs, texts, extra_materials=None, **extra):
    d = {"id": "D1", "fps": 30.0, "duration": 0,
         "canvas_config": {"width": 1920, "height": 1080, "ratio": "16:9"},
         "tracks": [{"id": "V", "type": "video", "segments": []},
                    {"id": "T", "type": "text", "flag": 0, "name": "", "attribute": 0, "segments": segs}],
         "materials": {"texts": texts, **(extra_materials or {})}}
    d["duration"] = max(s["target_timerange"]["start"] + s["target_timerange"]["duration"] for s in segs)
    d.update(extra)
    return d


ANIM = {"id": "A1", "type": "sticker_animation", "multi_language_current": "none",
        "animations": [{"id": "in1", "type": "in", "start": 0, "duration": 500000, "name": "Fade In"},
                       {"id": "out1", "type": "out", "start": 6500000, "duration": 500000, "name": "Fade Out"}]}
GLOW = {"id": "G1", "type": "text_effect", "panel_id": "text_glow", "name": "Glow",
        "bloom_params": {"color": "#FFEE00", "strength": 0.4, "range": 0.25}, "resource_id": "777"}


def basic():
    text = "this is a test of incredible things"
    return draft([segment("S1", "M1", 0, 7_000_000, ["A1"])],
                 [text_mat("M1", {"text": text, "styles": [style(len(text))]}, recognize_text=text)],
                 {"material_animations": [ANIM]})


def multistyle():
    # two style ranges; second clip is non-ASCII counted in UTF-16 units; third has emoji
    t1 = "red then blue words"
    t2 = "café naïve über"
    t3 = "go \U0001F680 now fast"
    u16 = lambda s: len(s.encode("utf-16-le")) // 2
    c1 = {"text": t1, "styles": [style(8, color=(1, 0, 0)), style(len(t1), color=(0, 0, 1), start=8)]}
    c2 = {"text": t2, "styles": [style(u16(t2))]}
    c3 = {"text": t3, "styles": [style(u16(t3), bold=True)]}
    return draft([segment("S1", "M1", 0, 4_000_000), segment("S2", "M2", 4_000_000, 3_000_000),
                  segment("S3", "M3", 7_000_000, 4_000_000)],
                 [text_mat("M1", c1), text_mat("M2", c2), text_mat("M3", c3)])


def glow():
    a, b = "glowing word", "plain one here"
    return draft([segment("S1", "M1", 0, 2_000_000, ["G1"]), segment("S2", "M2", 2_000_000, 3_000_000)],
                 [text_mat("M1", {"text": a, "styles": [style(len(a))]}, check_flag=71),
                  text_mat("M2", {"text": b, "styles": [style(len(b))]})],
                 {"effects": [GLOW]})


def unknown_fields():
    # fields this tool does not know, odd numbers, a second timeline mirror is not needed here
    text = "keep all my fields"
    c = {"text": text, "styles": [style(len(text), zz_style_unknown={"a": [1, 2.5]}, size=15.5)],
         "zz_content_unknown": True}
    d = draft([segment("S1", "M1", 0, 3_000_000, zz_seg={"n": -0.0, "tiny": 1e-05, "big": 12345678901234},
                       uniform_scale={"on": True, "value": 1.0000000149011612})],
              [text_mat("M1", c, zz_mat="x", font_size=15.5, words={"text": [], "start_time": []})],
              {"zz_list": [{"id": "Z1", "v": 0.30000000000000004}]},
              zz_top={"nested": {"deep": [None, False, "é\u00a0\u2028"]}}, platform={"app_version": "9.7.1"})
    d["tracks"].insert(1, {"id": "AU", "type": "audio", "segments": [], "zz": 1})
    return d


CASES = {
    "basic": (basic, [
        ("split", {}),
        ("set_settings", {"patch": {"short_max": 4, "group_max": 4}}),
        ("layer", {}),
        ("style", {"ids": {"$clips": [1]}, "patch": {"color": "#FF0000", "size": 30}}),
        ("set_settings", {"patch": {"gap": 2.0, "shift_x": 0.5}}),
        ("nudge_pos", {"ids": {"$clips": [0, 1]}, "dx": 0.1, "dy": -0.05}),
        ("unlayer", {}),
        ("set_time", {"seg_id": {"$clip": 2}, "start": 0}),
        ("set_time", {"seg_id": {"$clip": 2}, "track_id": "new"}),
        ("undo", {}),
        ("redo", {}),
        ("set_time", {"seg_id": {"$clip": 6}, "start": 7_500_000, "dur": 300_000}),
        ("shift_time", {"ids": {"$clips": [3, 4]}, "delta": -100_000}),
        ("shift_time", {"ids": {"$clips": [5]}, "delta": 2_000_000}),
        ("set_text", {"seg_id": {"$clip": 1}, "text": "IS"}),
        ("lock", {"ids": {"$clips": [0]}}),
        ("layer", {}),
        ("delete", {"ids": {"$clips": [5, 6]}}),
        ("lock", {"ids": {"$clips": [0]}}),
        ("undo", {}),
        ("undo", {}),
    ]),
    "multistyle": (multistyle, [
        ("split", {"ids": {"$clips": [0, 1]}}),
        ("split", {}),
        ("style", {"ids": {"$clips": [0]}, "patch": {
            "stroke": {"on": True, "color": "#00FF00", "width": 50},
            "shadow": {"on": True, "color": "#000000", "alpha": 80, "blur": 30, "distance": 8, "angle": -45},
            "background": {"on": True, "color": "#112233", "alpha": 60, "radius": 20},
            "curve": {"on": True, "angle": 90}}}),
        ("copy_style", {"seg_id": {"$clip": 0}}),
        ("paste_style", {"ids": {"$clips": [3]}}),
        ("style", {"ids": {"$clips": [0]}, "patch": {"stroke": {"on": False}, "shadow": {"on": False},
                                                     "background": {"on": False}, "curve": {"on": False}}}),
        ("style", {"ids": {"$clips": [4]}, "patch": {"font": "D:\\Fonts\\other.otf"}}),
        ("set_text", {"seg_id": {"$clip": 4}, "text": "naïveté"}),
        ("set_settings", {"patch": {"short_max": 5}}),
        ("layer", {}),
    ]),
    "glow": (glow, [
        ("style", {"ids": {"$clips": [1]}, "patch": {"glow": {"on": True, "color": "#00FFFF", "strength": 70}}}),
        ("split", {}),
        ("style", {"ids": {"$clips": [0]}, "patch": {"glow": {"on": False}}}),
        ("copy_style", {"seg_id": {"$clip": 1}}),
        ("paste_style", {"ids": {"$clips": [0]}}),
        ("paste_style", {"ids": {"$clips": [3]}}),
        ("delete", {"ids": {"$clips": [1]}}),
    ]),
    "unknown_fields": (unknown_fields, [
        ("style", {"ids": None, "patch": {"color": "#ABCDEF"}}),
        ("split", {}),
        ("set_settings", {"patch": {"short_max": 6}}),
        ("layer", {}),
    ]),
}


def flat(view):
    return [c["id"] for t in view["tracks"] for c in t["clips"]]


def resolve(value, view):
    if isinstance(value, dict):
        if "$clips" in value:
            ids = flat(view)
            return [ids[i] for i in value["$clips"]]
        if "$clip" in value:
            return flat(view)[value["$clip"]]
        if "$track" in value:
            return view["tracks"][value["$track"]]["id"]
        return {k: resolve(v, view) for k, v in value.items()}
    return value


def portable_view(view):
    # a copy: the view holds the editor's live settings dict
    v = json.loads(json.dumps(view, ensure_ascii=False))
    v.pop("path"), v.pop("project")
    return v


def run_case(name, build, steps):
    COUNTER[0] = 0
    root = Path(tempfile.mkdtemp()) / name
    root.mkdir()
    data = build()
    (root / "draft_content.json").write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")
    ed = Editor(root, settings=dict(engine.DEFAULT_SETTINGS))
    out = {"name": name, "settings": dict(engine.DEFAULT_SETTINGS), "input": data,
           "initial_view": portable_view(ed.view()), "steps": []}
    for op, args in steps:
        args_in = resolve(args, ed.view())
        rec = {"op": op, "args": args, "result": None, "error": None}
        try:
            rec["result"] = getattr(ed, op)(**args_in)
        except EditError as e:
            rec["error"] = str(e)
        rec["draft"] = ed.data
        rec["state"] = {"locks": sorted(ed.locks), "groups": ed.groups}
        rec["view"] = portable_view(ed.view())
        out["steps"].append(json.loads(json.dumps(rec, ensure_ascii=False)))
    return out


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    for name, (build, steps) in CASES.items():
        engine.save_settings(dict(engine.DEFAULT_SETTINGS))
        result = run_case(name, build, steps)
        path = OUT / f"{name}.golden.json"
        path.write_text(json.dumps(result, ensure_ascii=False, indent=1), encoding="utf-8")
        errors = sum(1 for s in result["steps"] if s["error"])
        print(f"{path.relative_to(ROOT)}: {len(result['steps'])} steps, {errors} refused")


if __name__ == "__main__":
    main()

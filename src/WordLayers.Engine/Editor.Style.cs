using System.Text.Json.Nodes;
using static WordLayers.Engine.Draft;

namespace WordLayers.Engine;

public sealed partial class Editor
{
    static readonly HashSet<string> KnownStyleKeys =
        ["fill", "font", "size", "range", "strokes", "shadows", "bold", "italic", "underline", "useLetterColor"];

    JsonObject? GlowOf(JsonObject seg, Dictionary<string, (JsonArray List, JsonObject Obj)> index)
    {
        foreach (var r in Json.Strings(seg["extra_material_refs"]))
            if (index.TryGetValue(r, out var e) && Files.IsGlow(e.Obj)) return e.Obj;
        return null;
    }

    JsonObject? GlowTemplate()
    {
        var here = Materials()["effects"] is JsonArray fx ? fx.FirstOrDefault(Files.IsGlow) as JsonObject : null;
        return here ?? _glowSaved;
    }

    static int CheckFlag(JsonObject mat) => Json.IsInt(mat["check_flag"]) ? (int)Json.AsInt(mat["check_flag"]) : 7;

    static JsonObject Solid(JsonNode? fillLike) =>
        Json.ObjOrEmpty(Json.ObjOrEmpty(Json.ObjOrEmpty(fillLike)["content"])["solid"]);

    static double R1(double v) => PyRound(v, 1);

    StyleView StyleOf(JsonObject content, JsonObject mat, JsonObject seg,
                      Dictionary<string, (JsonArray List, JsonObject Obj)> index)
    {
        var styles = content["styles"] is JsonArray { Count: > 0 } sa ? sa : null;
        var st = styles?[0] as JsonObject ?? new JsonObject();
        var solid = Solid(st["fill"]);
        var font = Json.AsStr(Json.ObjOrEmpty(st["font"])["path"]) ?? "";
        var size = st.ContainsKey("size") ? Json.ToFloat(st["size"], 15) : 15;
        var color = RgbHex(solid.ContainsKey("color") ? solid["color"] : new JsonArray(1, 1, 1));
        var stroke = new StrokeView(false, "#000000", 40);
        var shadow = new ShadowView(false, "#000000", 90, 15, 5, -45);
        var background = new BackgroundView(false, "#000000", 100, 30);
        var curve = new CurveView(false, 0);
        var glow = new GlowView(false, "#FFFFFF", 30, 20, "");

        var flag = CheckFlag(mat);
        if ((flag & 16) != 0 && Json.Truthy(mat["background_style"]))
            background = new BackgroundView(true,
                Json.Truthy(mat["background_color"]) ? Json.AsStr(mat["background_color"]) ?? "#000000" : "#000000",
                R1(Json.ToFloat(mat["background_alpha"], 1.0) * 100),
                R1(Json.ToFloat(mat["background_round_radius"], 0.0) * 100));
        if (mat["text_curve"] is JsonObject c && Json.Truthy(c["enable"]))
            curve = new CurveView(true, Json.ToFloat(c["angle"], 0));
        if (GlowOf(seg, index) is { } g)
        {
            var bp = Json.ObjOrEmpty(g["bloom_params"]);
            glow = new GlowView(true,
                Json.Truthy(bp["color"]) ? Json.AsStr(bp["color"]) ?? "#FFFFFF" : "#FFFFFF",
                R1(Json.ToFloat(bp["strength"], 0.3) * 100),
                R1(Json.ToFloat(bp["range"], 0.2) * 100),
                Json.AsStr(g["name"]) ?? "");
        }
        if (st["strokes"] is JsonArray { Count: > 0 } strokes && strokes[0] is JsonObject s0)
        {
            var sc = Solid(s0);
            stroke = new StrokeView(true, RgbHex(sc.ContainsKey("color") ? sc["color"] : new JsonArray(0, 0, 0)),
                                    R1(Json.ToFloat(s0["width"], 0.08) / 0.2 * 100));
        }
        if (st["shadows"] is JsonArray { Count: > 0 } shadows && shadows[0] is JsonObject h0)
        {
            var hc = Solid(h0);
            shadow = new ShadowView(true, RgbHex(hc.ContainsKey("color") ? hc["color"] : new JsonArray(0, 0, 0)),
                                    R1(Json.ToFloat(h0["alpha"], 0.9) * 100),
                                    R1(Json.ToFloat(h0["diffuse"], 0.025) * 600),
                                    Json.ToFloat(h0["distance"], 5),
                                    Json.ToFloat(h0["angle"], -45));
        }
        var extra = st.Select(kv => kv.Key).Where(k => !KnownStyleKeys.Contains(k)).Order(StringComparer.Ordinal).ToList();
        return new StyleView(font, size, color, stroke, shadow, background, curve, glow, extra);
    }

    // ---------------------------------------------------------------- writing styles

    static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(hi, v));

    static string Upper(JsonNode? v, string fallback) => (Json.AsStr(v) ?? fallback).ToUpperInvariant();

    static bool On(JsonObject o) => Json.Truthy(o["on"]);

    static double Num(JsonObject o, string key, double fallback) =>
        o.TryGetPropertyValue(key, out var v) ? Json.AsNum(v) : fallback;

    static string StrOr(JsonObject o, string key, string fallback) =>
        o.TryGetPropertyValue(key, out var v) ? Json.AsStr(v) ?? v?.ToJsonString() ?? "None" : fallback;

    static JsonObject SolidColor(string hex) =>
        new() { ["render_type"] = "solid", ["solid"] = new JsonObject { ["color"] = HexRgb(hex) } };

    bool WriteStyle(JsonObject mat, JsonObject patch)
    {
        var content = ReadContent(mat);
        if (content is null) return false;
        if (content["styles"] is not JsonArray { Count: > 0 } styles)
        {
            styles = new JsonArray(new JsonObject
            {
                ["range"] = new JsonArray(Json.Int(0), Json.Int(Units[1](Json.AsStr(content["text"])!))),
            });
            content["styles"] = styles;
        }
        var flag = CheckFlag(mat);
        foreach (var st in styles.OfType<JsonObject>())
        {
            if (patch.ContainsKey("color"))
            {
                var fill = Json.SetDefaultObj(st, "fill");
                var fc = Json.SetDefaultObj(fill, "content");
                if (!fc.ContainsKey("render_type")) fc["render_type"] = "solid";
                var solid = fc["solid"] is JsonObject { Count: > 0 } old ? (JsonObject)old.DeepClone() : new JsonObject();
                solid["color"] = HexRgb(Json.AsStr(patch["color"]));
                fc["solid"] = solid;
            }
            if (patch.ContainsKey("size"))
            {
                var size = Clamp(Json.AsNum(patch["size"]), 1.0, 500.0);
                st["size"] = size == Math.Floor(size) ? Json.Int((long)size) : Json.Float(size);
            }
            if (patch.ContainsKey("font") && Json.Truthy(patch["font"]))
                st["font"] = new JsonObject { ["path"] = FontPath(patch["font"]), ["id"] = "" };
            if (patch["stroke"] is JsonObject s)
            {
                if (On(s))
                {
                    var stroke = st["strokes"] is JsonArray { Count: > 0 } old && old[0] is JsonObject o0
                        ? (JsonObject)o0.DeepClone() : new JsonObject();
                    stroke["content"] = SolidColor(StrOr(s, "color", "#000000"));
                    stroke["width"] = Json.Float(Clamp(Num(s, "width", 40), 0.0, 100.0) / 100 * 0.2);
                    if (!stroke.ContainsKey("mode")) stroke["mode"] = Json.Int(0);
                    st["strokes"] = new JsonArray(stroke);
                }
                else st.Remove("strokes");
            }
            if (patch["shadow"] is JsonObject h)
            {
                if (On(h))
                {
                    var shadow = st["shadows"] is JsonArray { Count: > 0 } old && old[0] is JsonObject o0
                        ? (JsonObject)o0.DeepClone()
                        : new JsonObject
                        {
                            ["thickness_projection_angle"] = Json.Int(-45),
                            ["thickness_projection_enable"] = false,
                            ["thickness_projection_distance"] = Json.Int(0),
                        };
                    shadow["diffuse"] = Json.Float(Clamp(Num(h, "blur", 15), 0.0, 100.0) / 100 / 6);
                    shadow["alpha"] = Json.Float(Clamp(Num(h, "alpha", 90), 0.0, 100.0) / 100);
                    shadow["distance"] = Json.Float(Clamp(Num(h, "distance", 5), 0.0, 100.0));
                    shadow["content"] = SolidColor(StrOr(h, "color", "#000000"));
                    shadow["angle"] = Json.Float(Clamp(Num(h, "angle", -45), -180.0, 180.0));
                    st["shadows"] = new JsonArray(shadow);
                }
                else st.Remove("shadows");
            }
        }
        mat["content"] = Json.Dumps(content);
        // CapCut also keeps a plain copy of the main settings on the material.
        if (patch.ContainsKey("color")) mat["text_color"] = Upper(patch["color"], "");
        if (patch.ContainsKey("size"))
        {
            var s0 = styles[0] as JsonObject ?? new JsonObject();
            mat["font_size"] = Json.Float(s0.ContainsKey("size") ? Json.AsNum(s0["size"]) : 15);
        }
        if (patch.ContainsKey("font") && Json.Truthy(patch["font"]))
        {
            mat["font_path"] = FontPath(patch["font"]);
            foreach (var k in new[] { "font_id", "font_resource_id", "font_name" })
                if (mat.ContainsKey(k)) mat[k] = "";
        }
        if (patch["stroke"] is JsonObject s2)
        {
            flag = On(s2) ? flag | 8 : flag & ~8;
            if (On(s2))
            {
                mat["border_color"] = StrOr(s2, "color", "#000000").ToUpperInvariant();
                mat["border_width"] = Json.Float(Num(s2, "width", 40) / 100 * 0.2);
                mat["border_alpha"] = Json.Float(1.0);
            }
            else mat["border_color"] = "";
        }
        if (patch["shadow"] is JsonObject h2)
        {
            flag = On(h2) ? flag | 32 : flag & ~32;
            mat["has_shadow"] = On(h2);
            if (On(h2))
            {
                mat["shadow_color"] = StrOr(h2, "color", "#000000").ToUpperInvariant();
                mat["shadow_alpha"] = Json.Float(Num(h2, "alpha", 90) / 100);
                mat["shadow_smoothing"] = Json.Float(Num(h2, "blur", 15) / 100 * 3);
                mat["shadow_distance"] = Json.Float(Num(h2, "distance", 5));
                mat["shadow_angle"] = Json.Float(Num(h2, "angle", -45));
            }
        }
        if (patch["background"] is JsonObject b)  // stored on the material only
        {
            if (On(b))
            {
                if (!Json.Truthy(mat["background_style"])) mat["background_style"] = Json.Int(2);
                mat["background_color"] = StrOr(b, "color", "#000000").ToUpperInvariant();
                HexRgb(Json.AsStr(mat["background_color"]));
                mat["background_alpha"] = Json.Float(Clamp(Num(b, "alpha", 100), 0.0, 100.0) / 100);
                mat["background_round_radius"] = Json.Float(Clamp(Num(b, "radius", 30), 0.0, 100.0) / 100);
                flag |= 16;
            }
            else
            {
                mat["background_style"] = Json.Int(0);
                mat["background_color"] = "";
                flag &= ~16;
            }
        }
        if (patch["curve"] is JsonObject c)
        {
            var on = On(c);
            mat["text_curve"] = new JsonObject
            {
                ["enable"] = on,
                ["angle"] = Json.Float(on ? Clamp(Num(c, "angle", 0), -360.0, 360.0) : 0.0),
            };
            flag = on ? flag | 128 : flag & ~128;
        }
        if (mat.ContainsKey("check_flag") || flag != 7) mat["check_flag"] = Json.Int(flag);
        return true;
    }

    static string FontPath(JsonNode? font) => (Json.AsStr(font) ?? font!.ToJsonString()).Replace('\\', '/');

    /// <summary>Glow is an effect material linked from the clip, plus a flag on the text.</summary>
    void WriteGlow(JsonObject seg, JsonObject mat, JsonObject g, Dictionary<string, (JsonArray List, JsonObject Obj)> index)
    {
        var cur = GlowOf(seg, index);
        var flag = CheckFlag(mat);
        if (On(g))
        {
            if (cur is null)
            {
                var template = (Json.Truthy(g["effect"]) ? g["effect"] as JsonObject : null) ?? GlowTemplate()
                    ?? throw new EditException("Glow needs one example first: add glow to any text clip in CapCut, " +
                                               "save, and open that project here. After that it is remembered.");
                cur = (JsonObject)template.DeepClone();
                cur["id"] = NewId();
                var effects = Json.SetDefaultArr(Materials(), "effects");
                effects.Add(cur);
                Json.SetDefaultArr(seg, "extra_material_refs").Add(cur["id"]!.DeepClone());
                index[Json.AsStr(cur["id"])!] = (effects, cur);
            }
            var bp = Json.SetDefaultObj(cur, "bloom_params");
            if (g.ContainsKey("color"))
            {
                HexRgb(Json.AsStr(g["color"]));
                bp["color"] = Upper(g["color"], "");
            }
            if (g.ContainsKey("strength")) bp["strength"] = Json.Float(Clamp(Json.AsNum(g["strength"]), 0.0, 100.0) / 100);
            if (g.ContainsKey("range")) bp["range"] = Json.Float(Clamp(Json.AsNum(g["range"]), 0.0, 100.0) / 100);
            mat["check_flag"] = Json.Int(flag | 64);
        }
        else
        {
            if (cur is not null)
            {
                var id = Json.AsStr(cur["id"])!;
                var refs = (JsonArray)seg["extra_material_refs"]!;
                var hit = refs.FirstOrDefault(r => Json.AsStr(r) == id);
                if (hit is not null) refs.Remove(hit);
                index.Remove(id);
                DropMaterials([id]);
            }
            if ((flag & 64) != 0) mat["check_flag"] = Json.Int(flag & ~64);
        }
    }

    /// <summary>Change font, size, color or effects. Locked clips are skipped.</summary>
    public int Style(IEnumerable<string>? ids, JsonObject patch, string? coalesce = null) => Run(coalesce, () =>
    {
        var segs = Segs();
        var texts = Texts();
        var index = MatIndex();
        var chosen = Pick(ids, segs);
        var done = 0;
        foreach (var (sid, (_, seg)) in segs)
        {
            if (!chosen.Contains(sid) || _locks.Contains(sid)) continue;
            var mat = Json.AsStr(seg["material_id"]) is { } mid ? texts.GetValueOrDefault(mid) : null;
            if (mat is { Count: > 0 } && WriteStyle(mat, patch))
            {
                if (patch["glow"] is JsonObject glow)
                {
                    var g = new JsonObject();
                    foreach (var (k, v) in glow)
                        if (k != "effect") g[k] = v?.DeepClone();
                    WriteGlow(seg, mat, g, index);
                }
                done++;
            }
        }
        if (patch.ContainsKey("size") && _groups.Count > 0)
            foreach (var g in _groups.Values) LayoutGroup(g, segs, texts);
        return done;
    });

    public void CopyStyle(string segId)
    {
        var segs = Segs();
        var mat = segs.TryGetValue(segId, out var e) && Json.AsStr(e.Seg["material_id"]) is { } mid
            ? Texts().GetValueOrDefault(mid) : null;
        var content = mat is { Count: > 0 } ? ReadContent(mat) : null;
        if (content is null || content["styles"] is not JsonArray { Count: > 0 } styles)
            throw new EditException("Select one text clip to copy its style.");
        var style = new JsonObject();
        foreach (var (k, v) in (JsonObject)styles[0]!)
            if (k != "range") style[k] = v?.DeepClone();
        var fields = new JsonObject();
        foreach (var (k, v) in mat!)
            if (!NotStyle.Contains(k)) fields[k] = v?.DeepClone();
        var glow = GlowOf(e.Seg, MatIndex());
        _clipboard = new Clipboard(style, fields, (JsonObject?)glow?.DeepClone());
    }

    /// <summary>
    /// Give clips the copied clip's whole look, including effects this tool has
    /// no controls for (glow, presets and so on). Locked clips are skipped.
    /// </summary>
    public int PasteStyle(IEnumerable<string>? ids, string? coalesce = null) => Run(coalesce, () =>
    {
        if (_clipboard is null) throw new EditException("Copy a clip's style first.");
        var segs = Segs();
        var texts = Texts();
        var index = MatIndex();
        var chosen = Pick(ids, segs);
        var done = 0;
        foreach (var (sid, (_, seg)) in segs)
        {
            if (!chosen.Contains(sid) || _locks.Contains(sid)) continue;
            var mat = Json.AsStr(seg["material_id"]) is { } mid ? texts.GetValueOrDefault(mid) : null;
            var content = mat is { Count: > 0 } ? ReadContent(mat) : null;
            if (content is null) continue;
            var styles = (content["styles"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            if (styles.Count == 0)
                styles = [new JsonObject { ["range"] = new JsonArray(Json.Int(0), Json.Int(Units[1](Json.AsStr(content["text"])!))) }];
            var newStyles = new JsonArray();
            foreach (var s in styles)
            {
                var ns = (JsonObject)_clipboard.Style.DeepClone();
                if (s.ContainsKey("range")) ns["range"] = s["range"]?.DeepClone();
                newStyles.Add(ns);
            }
            content["styles"] = newStyles;
            mat!["content"] = Json.Dumps(content);
            foreach (var (k, v) in _clipboard.Fields) mat[k] = v?.DeepClone();
            WriteGlow(seg, mat, new JsonObject { ["on"] = false }, index);
            if (_clipboard.Glow is not null)
                WriteGlow(seg, mat, new JsonObject { ["on"] = true, ["effect"] = _clipboard.Glow.DeepClone() }, index);
            done++;
        }
        foreach (var g in _groups.Values) LayoutGroup(g, segs, texts);
        return done;
    });
}

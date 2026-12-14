using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Digiplay;

namespace Digiplay.Studio;

// Tip-ozel hardcode olmadan HERHANGI bir Node / [Serializable] struct icin
// reflection tabanli generic property semasi + dot-path yazici (yalniz Studio dev araci).
public static class NodeSchema
{
    static readonly HashSet<string> SkipNames = new(StringComparer.Ordinal)
    {
        "Stage", "Parent", "FirstChild", "LastChild", "NextSibling", "PrevSibling",
        "ChildCount", "IsEntered", "IsDestroyed", "Faulted", "EffectiveAlpha",
        "EffectiveOrder", "PaintOrder", "SlotContainer", "Assets", "Flow", "Client",
        "DebugSourceFile", "DebugSourceLine", "DebugCssFile", "DebugCssLine", "DebugCssClass",
        "Style", "Effects", "Material", "material", "sprites", "subEmitterOnDeath"
    };

    public static List<object> Inspect(object target, string prefix = "", int depth = 0)
    {
        var list = new List<object>();
        if (target == null || depth > 3) return list;
        var type = target.GetType();

        // 1) Public instance alanlar (struct modulleri dahil: emission, shape, noise, color, size, ...)
        var fields = type.GetFields(BindingFlags.Public | BindingFlags.Instance);
        for (int i = 0; i < fields.Length; i++)
        {
            var f = fields[i];
            if (f.IsInitOnly || f.IsLiteral || f.IsDefined(typeof(NonSerializedAttribute), false)) continue;
            if (SkipNames.Contains(f.Name)) continue;
            AddMember(list, f.Name, f.FieldType, f.GetValue(target), prefix, depth);
        }

        // 2) Public okunabilir+yazilabilir property'ler (Node.Alpha, Visible, BlendMode, LayoutBox.Width vb.)
        if (depth == 0)
        {
            var props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < props.Length; i++)
            {
                var p = props[i];
                if (!p.CanRead || !p.CanWrite || p.GetIndexParameters().Length > 0) continue;
                if (SkipNames.Contains(p.Name)) continue;
                if (p.DeclaringType == typeof(Node) && p.Name is not ("Name" or "Visible" or "Alpha" or "Rotation" or "SortingOrder" or "BlendMode" or "Interactive"))
                    continue;
                if (p.DeclaringType == typeof(LayoutBox) && p.Name is not ("Width" or "Height" or "Spacing" or "Text" or "TextSize" or "FontName" or "Layout"))
                    continue;
                object val;
                try { val = p.GetValue(target); } catch { continue; }
                AddMember(list, p.Name, p.PropertyType, val, prefix, depth);
            }
        }
        return list;
    }

    static void AddMember(List<object> list, string name, Type t, object val, string prefix, int depth)
    {
        string path = string.IsNullOrEmpty(prefix) ? name : prefix + "." + name;

        if (t == typeof(float))
            list.Add(new { name, path, kind = "float", value = val is float fv ? MathF.Round(fv, 4) : 0f });
        else if (t == typeof(int))
            list.Add(new { name, path, kind = "int", value = val is int iv ? iv : 0 });
        else if (t == typeof(bool))
            list.Add(new { name, path, kind = "bool", value = val is bool bv && bv });
        else if (t == typeof(string))
            list.Add(new { name, path, kind = "string", value = (string)(val ?? "") });
        else if (t.IsEnum)
            list.Add(new { name, path, kind = "enum", value = val?.ToString() ?? "", options = Enum.GetNames(t) });
        else if (t == typeof(Color) && val is Color c)
            list.Add(new { name, path, kind = "color", value = $"#{c.r:X2}{c.g:X2}{c.b:X2}", a = c.a });
        else if (t == typeof(Vec2) && val is Vec2 v2)
            list.Add(new { name, path, kind = "vec2", x = MathF.Round(v2.x, 3), y = MathF.Round(v2.y, 3) });
        else if (t == typeof(Vec3) && val is Vec3 v3)
            list.Add(new { name, path, kind = "vec3", x = MathF.Round(v3.x, 3), y = MathF.Round(v3.y, 3), z = MathF.Round(v3.z, 3) });
        else if (t.IsValueType && !t.IsPrimitive && val != null && depth < 2)
        {
            var children = Inspect(val, path, depth + 1);
            if (children.Count > 0)
                list.Add(new { name, path, kind = "group", typeName = t.Name, children });
        }
    }

    // "noise.strength", "shape.boxSize", "color.color", "BlendMode" gibi dot-path uzerinden
    // struct value-type zincirini bozmadan geri yazar.
    public static bool SetPath(object root, string dotPath, JsonElement val)
    {
        if (root == null || string.IsNullOrWhiteSpace(dotPath)) return false;
        var segs = dotPath.Split('.');
        return SetRecursive(root, segs, 0, val, out _);
    }

    static bool SetRecursive(object current, string[] segs, int idx, JsonElement val, out object updatedCurrent)
    {
        updatedCurrent = current;
        if (current == null || idx >= segs.Length) return false;
        var type = current.GetType();
        string seg = segs[idx];
        bool isLeaf = idx == segs.Length - 1;

        var f = type.GetField(seg, BindingFlags.Public | BindingFlags.Instance);
        if (f != null && !f.IsInitOnly)
        {
            if (isLeaf)
            {
                if (!TryConvert(val, f.FieldType, f.GetValue(current), out object converted)) return false;
                f.SetValue(current, converted);
                updatedCurrent = current;
                return true;
            }
            object sub = f.GetValue(current);
            if (sub == null) return false;
            if (!SetRecursive(sub, segs, idx + 1, val, out object newSub)) return false;
            if (f.FieldType.IsValueType) f.SetValue(current, newSub);
            updatedCurrent = current;
            return true;
        }

        var p = type.GetProperty(seg, BindingFlags.Public | BindingFlags.Instance);
        if (p != null && p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
        {
            if (isLeaf)
            {
                if (!TryConvert(val, p.PropertyType, p.GetValue(current), out object converted)) return false;
                p.SetValue(current, converted);
                updatedCurrent = current;
                return true;
            }
            object sub = p.GetValue(current);
            if (sub == null) return false;
            if (!SetRecursive(sub, segs, idx + 1, val, out object newSub)) return false;
            if (p.PropertyType.IsValueType) p.SetValue(current, newSub);
            updatedCurrent = current;
            return true;
        }
        return false;
    }

    static bool TryConvert(JsonElement el, Type t, object existing, out object result)
    {
        result = null;
        if (t == typeof(float))
        {
            if (el.ValueKind == JsonValueKind.Number) { result = el.GetSingle(); return true; }
            if (el.ValueKind == JsonValueKind.String && float.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out float fv)) { result = fv; return true; }
        }
        else if (t == typeof(int))
        {
            if (el.ValueKind == JsonValueKind.Number) { result = el.GetInt32(); return true; }
            if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out int iv)) { result = iv; return true; }
        }
        else if (t == typeof(bool))
        {
            if (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False) { result = el.GetBoolean(); return true; }
        }
        else if (t == typeof(string))
        {
            result = el.ValueKind == JsonValueKind.String ? (el.GetString() ?? "") : el.ToString();
            return true;
        }
        else if (t.IsEnum && el.ValueKind == JsonValueKind.String)
        {
            if (Enum.TryParse(t, el.GetString(), ignoreCase: true, out object ev)) { result = ev; return true; }
        }
        else if (t == typeof(Color))
        {
            byte alpha = existing is Color ec ? ec.a : (byte)255;
            string hex = el.ValueKind == JsonValueKind.String ? el.GetString() : (el.TryGetProperty("hex", out var hp) ? hp.GetString() : null);
            if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty("a", out var ap) && ap.ValueKind == JsonValueKind.Number)
                alpha = (byte)Math.Clamp(ap.GetInt32(), 0, 255);
            if (!string.IsNullOrEmpty(hex) && hex.Length == 7 && hex[0] == '#'
                && byte.TryParse(hex.Substring(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)
                && byte.TryParse(hex.Substring(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)
                && byte.TryParse(hex.Substring(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            {
                result = new Color(r, g, b, alpha);
                return true;
            }
        }
        else if (t == typeof(Vec2) && el.ValueKind == JsonValueKind.Object)
        {
            float x = el.TryGetProperty("x", out var xp) ? xp.GetSingle() : 0f;
            float y = el.TryGetProperty("y", out var yp) ? yp.GetSingle() : 0f;
            result = new Vec2(x, y);
            return true;
        }
        else if (t == typeof(Vec3) && el.ValueKind == JsonValueKind.Object)
        {
            float x = el.TryGetProperty("x", out var xp) ? xp.GetSingle() : 0f;
            float y = el.TryGetProperty("y", out var yp) ? yp.GetSingle() : 0f;
            float z = el.TryGetProperty("z", out var zp) ? zp.GetSingle() : 0f;
            result = new Vec3(x, y, z);
            return true;
        }
        return false;
    }
}

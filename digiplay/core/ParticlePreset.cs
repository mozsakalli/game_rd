using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Digiplay;

// Veri-odakli, AOT-uyumlu (System.Text.Json / reflection yok) Particle Preset modeli.
// Dosya formati: *.particle.json — Web Inspector ile canli 0ms fine-tune + Save Preset.
public sealed class ParticleLayerDef
{
    public string Name = "layer";
    public string Sprite = "";
    public BlendMode BlendMode = BlendMode.Additive;
    public int MaxParticles = 96;
    public float Rate = 10f;
    public float LifeMin = 2f, LifeMax = 5f;
    public float SizeMin = 8f, SizeMax = 32f;
    public float SpeedMin = 2f, SpeedMax = 10f;
    public float BoxW = 400f, BoxH = 120f;
    public string ColorHex = "#FFA200";
    public float MaxAlpha = 0.85f;
    public string Fade = "peak"; // "peak" | "bell" | "linear"
    public float NoiseStrength = 14f;
    public float NoiseFrequency = 0.008f;
    public float NoiseScroll = 0.9f;

    public Color ParseColor()
    {
        string s = (ColorHex ?? "#FFFFFF").Trim();
        if (s.Length == 7 && s[0] == '#'
            && byte.TryParse(s.Substring(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)
            && byte.TryParse(s.Substring(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)
            && byte.TryParse(s.Substring(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            return new Color(r, g, b, 255);
        return Color.White;
    }

    public void ApplyTo(ParticleNode p, AssetDatabase assets)
    {
        p.Name = Name;
        p.BlendMode = BlendMode;
        p.looping = true;
        p.prewarm = true;
        p.maxParticles = Math.Max(1, MaxParticles);
        p.lifetime = MinMaxValue.Random(MathF.Max(0.05f, LifeMin), MathF.Max(LifeMin, LifeMax));
        p.size = MinMaxValue.Random(MathF.Max(0.5f, SizeMin), MathF.Max(SizeMin, SizeMax));
        p.speed = MinMaxValue.Random(SpeedMin, MathF.Max(SpeedMin, SpeedMax));
        var curve = Fade switch
        {
            "bell" => Curve.Linear(0f, 0f, 0.35f, 1f, 0.7f, 1f, 1f, 0f),
            "linear" => Curve.Linear(0f, 1f, 1f, 0f),
            _ => Curve.Linear(0f, 0f, 0.45f, 1f, 1f, 0f)
        };
        p.alpha = MinMaxValue.Curved(0f, Math.Clamp(MaxAlpha, 0f, 1f), curve);
        p.color = MinMaxColor.Solid(ParseColor());
        p.emission = new EmissionModule { rateOverTime = MathF.Max(0f, Rate) };
        p.shape = new ShapeModule { type = ParticleShapeType.Box, boxSize = new Vec3(BoxW, BoxH, 0f), directionSpread = 180f };
        p.noise = new NoiseModule { strength = NoiseStrength, frequency = NoiseFrequency, scrollSpeed = NoiseScroll };
        if (assets != null && !string.IsNullOrEmpty(Sprite))
        {
            var sp = assets.LoadSprite(Sprite);
            p.sprites = sp != null ? new List<Sprite> { sp } : new List<Sprite>();
        }
    }
}

public sealed class ParticlePreset
{
    public readonly List<ParticleLayerDef> Layers = new();

    public static Node Load(AssetDatabase assets, string key)
    {
        var root = new Node { Name = "ParticlePreset" };
        if (assets == null || string.IsNullOrEmpty(key))
            return root;
        byte[] bytes = assets.ReadBlob(key);
        if (bytes == null || bytes.Length == 0)
        {
            Log.Warn("particle", $"Preset not found: {key}");
            return root;
        }
        var preset = Parse(Encoding.UTF8.GetString(bytes));
        for (int i = 0; i < preset.Layers.Count; i++)
        {
            var def = preset.Layers[i];
            var p = new ParticleNode();
            def.ApplyTo(p, assets);
#if !DE_AOT
            p.DebugSourceFile = key;
            p.DebugSourceLine = i; // katman indeksi (Web Inspector Save Preset icin)
#endif
            root.AddChild(p);
        }
        return root;
    }

    public string ToJson()
    {
        var sb = new StringBuilder(1024);
        sb.AppendLine("{");
        sb.AppendLine("  \"layers\": [");
        for (int i = 0; i < Layers.Count; i++)
        {
            var l = Layers[i];
            sb.AppendLine("    {");
            sb.Append("      \"name\": ").Append(Q(l.Name)).AppendLine(",");
            sb.Append("      \"sprite\": ").Append(Q(l.Sprite)).AppendLine(",");
            sb.Append("      \"blend\": ").Append(Q(l.BlendMode == BlendMode.Additive ? "additive" : "normal")).AppendLine(",");
            sb.Append("      \"maxParticles\": ").Append(l.MaxParticles).AppendLine(",");
            sb.Append("      \"rate\": ").Append(F(l.Rate)).AppendLine(",");
            sb.Append("      \"lifeMin\": ").Append(F(l.LifeMin)).Append(", \"lifeMax\": ").Append(F(l.LifeMax)).AppendLine(",");
            sb.Append("      \"sizeMin\": ").Append(F(l.SizeMin)).Append(", \"sizeMax\": ").Append(F(l.SizeMax)).AppendLine(",");
            sb.Append("      \"speedMin\": ").Append(F(l.SpeedMin)).Append(", \"speedMax\": ").Append(F(l.SpeedMax)).AppendLine(",");
            sb.Append("      \"boxW\": ").Append(F(l.BoxW)).Append(", \"boxH\": ").Append(F(l.BoxH)).AppendLine(",");
            sb.Append("      \"color\": ").Append(Q(l.ColorHex)).Append(", \"maxAlpha\": ").Append(F(l.MaxAlpha)).AppendLine(",");
            sb.Append("      \"fade\": ").Append(Q(l.Fade)).AppendLine(",");
            sb.Append("      \"noiseStrength\": ").Append(F(l.NoiseStrength))
              .Append(", \"noiseFrequency\": ").Append(F(l.NoiseFrequency))
              .Append(", \"noiseScroll\": ").Append(F(l.NoiseScroll)).AppendLine();
            sb.Append("    }").AppendLine(i + 1 < Layers.Count ? "," : "");
        }
        sb.AppendLine("  ]");
        sb.AppendLine("}");
        return sb.ToString();
    }

    public static ParticlePreset Parse(string json)
    {
        var res = new ParticlePreset();
        if (string.IsNullOrWhiteSpace(json)) return res;
        int arrStart = json.IndexOf('[');
        if (arrStart < 0) return res;
        int pos = arrStart + 1;
        int n = json.Length;
        while (pos < n)
        {
            int objStart = json.IndexOf('{', pos);
            if (objStart < 0) break;
            int objEnd = json.IndexOf('}', objStart + 1);
            if (objEnd < 0) break;
            res.Layers.Add(ParseLayer(json.Substring(objStart + 1, objEnd - objStart - 1)));
            pos = objEnd + 1;
        }
        return res;
    }

    static ParticleLayerDef ParseLayer(string body)
    {
        var d = new ParticleLayerDef();
        int i = 0, n = body.Length;
        while (i < n)
        {
            int k0 = body.IndexOf('"', i);
            if (k0 < 0) break;
            int k1 = body.IndexOf('"', k0 + 1);
            if (k1 < 0) break;
            string key = body.Substring(k0 + 1, k1 - k0 - 1);
            int col = body.IndexOf(':', k1 + 1);
            if (col < 0) break;
            i = col + 1;
            while (i < n && char.IsWhiteSpace(body[i])) i++;
            if (i >= n) break;

            string val;
            if (body[i] == '"')
            {
                int v1 = body.IndexOf('"', i + 1);
                if (v1 < 0) break;
                val = body.Substring(i + 1, v1 - i - 1);
                i = v1 + 1;
            }
            else
            {
                int v0 = i;
                while (i < n && body[i] != ',' && !char.IsWhiteSpace(body[i])) i++;
                val = body.Substring(v0, i - v0);
            }

            switch (key)
            {
                case "name": d.Name = val; break;
                case "sprite": d.Sprite = val; break;
                case "blend": d.BlendMode = string.Equals(val, "additive", StringComparison.OrdinalIgnoreCase) ? BlendMode.Additive : BlendMode.Normal; break;
                case "maxParticles": if (int.TryParse(val, out int mp)) d.MaxParticles = mp; break;
                case "rate": if (Pf(val, out float rt)) d.Rate = rt; break;
                case "lifeMin": if (Pf(val, out float l0)) d.LifeMin = l0; break;
                case "lifeMax": if (Pf(val, out float l1)) d.LifeMax = l1; break;
                case "sizeMin": if (Pf(val, out float s0)) d.SizeMin = s0; break;
                case "sizeMax": if (Pf(val, out float s1)) d.SizeMax = s1; break;
                case "speedMin": if (Pf(val, out float v0f)) d.SpeedMin = v0f; break;
                case "speedMax": if (Pf(val, out float v1f)) d.SpeedMax = v1f; break;
                case "boxW": if (Pf(val, out float bw)) d.BoxW = bw; break;
                case "boxH": if (Pf(val, out float bh)) d.BoxH = bh; break;
                case "color": d.ColorHex = val; break;
                case "maxAlpha": if (Pf(val, out float ma)) d.MaxAlpha = ma; break;
                case "fade": d.Fade = val; break;
                case "noiseStrength": if (Pf(val, out float ns)) d.NoiseStrength = ns; break;
                case "noiseFrequency": if (Pf(val, out float nf)) d.NoiseFrequency = nf; break;
                case "noiseScroll": if (Pf(val, out float nsc)) d.NoiseScroll = nsc; break;
            }
        }
        return d;
    }

    static bool Pf(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    static string F(float v) => v.ToString("0.####", CultureInfo.InvariantCulture);
    static string Q(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}

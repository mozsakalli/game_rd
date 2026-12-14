namespace Digiplay;

// Mevcut RenderQueue + Material + Mesh.Quad() instanced pipeline'ini dogrudan kullanan 2D sprite/fill dugumu.
// Sprite null ise beyaz quad (duz renkli Fill) olarak cizilir.
public unsafe class SpriteNode : Node
{
    public Sprite Sprite;
    public Material Material;
    public Color Color = Color.White;
    public float U0, V0, U1 = 1f, V1 = 1f;

    static Material _shared;
    static Material Shared => _shared ??= new Material();

    static Texture _white;
    internal static Texture White => _white ??= MakeWhite();

    static Texture MakeWhite()
    {
        var t = Texture.FromColor(1, 1, Color.White);
        t.Persistent = true;
        return t;
    }

    public void SetNativeSize()
    {
        if (Sprite == null)
            return;
        Width = Sprite.LogicalWidth;
        Height = Sprite.LogicalHeight;
    }

    public override void Encode(RenderQueue queue)
    {
        if (Width <= 0f || Height <= 0f)
            return;

        var spr = Sprite;
        var mat = (Material ?? Shared).ForBlend(BlendMode).ForEffects(Effects);
        if (Material == null)
            mat.MainTexture = spr?.Page ?? White;

        Mat4 model = GetWorldMatrix();
        // Pivot ofseti: Mesh.Quad() [-0.5..+0.5] merkezli -> lokal merkez (Width*(0.5-PivotX), Height*(0.5-PivotY)).
        float px = Width * (0.5f - PivotX);
        float py = Height * (0.5f - PivotY);
        if (px != 0f || py != 0f)
        {
            model.m[12] += model.m[0] * px + model.m[4] * py;
            model.m[13] += model.m[1] * px + model.m[5] * py;
            model.m[14] += model.m[2] * px + model.m[6] * py;
        }

        if (Material == null && spr != null && spr.IsRegion)
        {
            float sx = Width * (spr.W / (float)spr.OrigW);
            float sy = Height * (spr.H / (float)spr.OrigH);
            float cx = Width * ((spr.OffX + spr.W * 0.5f) / spr.OrigW - 0.5f);
            float cy = Height * ((spr.OffY + spr.H * 0.5f) / spr.OrigH - 0.5f);
            model.m[12] += model.m[0] * cx + model.m[4] * cy;
            model.m[13] += model.m[1] * cx + model.m[5] * cy;
            model.m[14] += model.m[2] * cx + model.m[6] * cy;
            model.m[0] *= sx; model.m[1] *= sx; model.m[2] *= sx;
            model.m[4] *= sy; model.m[5] *= sy; model.m[6] *= sy;
            queue.DrawMesh(Mesh.Quad(), mat, in model, Color, Color, Color, Color, default, in FxParams,
                spr.U0, spr.V0, spr.U1, spr.V1, _effectiveOrder);
            return;
        }

        if (Width != 1f)
        {
            model.m[0] *= Width; model.m[1] *= Width; model.m[2] *= Width;
        }
        if (Height != 1f)
        {
            model.m[4] *= Height; model.m[5] *= Height; model.m[6] *= Height;
        }
        queue.DrawMesh(Mesh.Quad(), mat, in model, Color, Color, Color, Color, default, in FxParams,
            U0, V0, U1, V1, _effectiveOrder);
    }
}

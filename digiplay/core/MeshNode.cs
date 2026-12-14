namespace Digiplay;

// Mevcut MeshRenderer.cs algoritmasiyla birebir 3D mesh dugumu (Gin 3D masa vb. icin).
// 2D Box dugumlerine 3D yuku bindirmeden ayni instanced RenderQueue uzerinden cizer.
public class MeshNode : Node
{
    public Mesh Mesh;
    public Sprite Sprite;
    public Color Color = Color.White;
    public CullMode CullMode = CullMode.Back;
    public bool DepthTest = true;
    public bool DepthWrite = true;
    public SortMode SortMode = SortMode.Transparent;
    public SamplerType Sampler = SamplerType.Linear;

    Material _mat;

    public override void Encode(RenderQueue queue)
    {
        var mesh = Mesh;
        if (mesh == null || mesh.IndexCount == 0)
            return;
        _mat ??= new Material();
        var spr = Sprite;
        var page = spr?.Page ?? SpriteNode.White;
        float u0 = 0f, v0 = 0f, u1 = 1f, v1 = 1f;
        bool region = spr != null && spr.IsRegion;
        if (region)
        {
            float su = (spr.U1 - spr.U0) / spr.W, sv = (spr.V1 - spr.V0) / spr.H;
            u0 = spr.U0 - spr.OffX * su; u1 = u0 + spr.OrigW * su;
            v0 = spr.V0 - spr.OffY * sv; v1 = v0 + spr.OrigH * sv;
        }
        else if (Sampler == SamplerType.Trilinear && spr?.Page != null)
            spr.Page.RequestMipmaps();

        _mat.MainTexture = page;
        Material mat;
        if (SortMode == SortMode.Opaque)
        {
            _mat.SrcBlend = BlendFactor.One;
            _mat.DstBlend = BlendFactor.Zero;
            mat = _mat.ForEffects(Effects);
        }
        else
        {
            _mat.SrcBlend = BlendFactor.One;
            _mat.DstBlend = BlendFactor.OneMinusSrcAlpha;
            mat = _mat.ForBlend(BlendMode).ForEffects(Effects);
        }
        mat.CullMode = CullMode;
        mat.DepthTest = DepthTest;
        mat.DepthWrite = DepthWrite;
        mat.SortMode = SortMode;
        mat.SamplerType = region && Sampler == SamplerType.Trilinear ? SamplerType.Linear : Sampler;
        ref var model = ref GetWorldMatrix();
        queue.DrawMesh(mesh, mat, in model, Color, Color, Color, Color, default, in FxParams, u0, v0, u1, v1, _effectiveOrder);
    }

    public override bool GetLocalBounds(out Vec2 center, out Vec2 halfSize)
    {
        center = default;
        halfSize = default;
        var m = Mesh;
        if (m == null || !m.HasBounds)
            return false;
        center = new Vec2((m.BoundsMin.x + m.BoundsMax.x) * 0.5f, (m.BoundsMin.y + m.BoundsMax.y) * 0.5f);
        halfSize = new Vec2((m.BoundsMax.x - m.BoundsMin.x) * 0.5f, (m.BoundsMax.y - m.BoundsMin.y) * 0.5f);
        return true;
    }

    // 3D AABB picking (z=0 duzlemi varsayimi 3D'de gecersiz).
    public override bool HitTest(in Ray ray, out float distance, out Vec3 point)
    {
        distance = 0f;
        point = default;
        var m = Mesh;
        if (m == null || !m.HasBounds)
            return false;
        ref var world = ref GetWorldMatrix();
        if (!Mat4.Inverse(ref world, out var inv))
            return false;
        var o = Mat4.TransformPoint(ref inv, ray.Origin);
        var d = Mat4.TransformVector(ref inv, ray.Dir);
        if (!m.RayIntersectsBounds(in o, in d, out float t))
            return false;
        var lp = o + d * t;
        point = Mat4.TransformPoint(ref world, lp);
        distance = Vec3.Distance(ray.Origin, point);
        return true;
    }
}

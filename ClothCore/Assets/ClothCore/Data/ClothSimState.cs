using System;
using Unity.Collections;
using Unity.Mathematics;

namespace ClothCore.Data
{
    public struct StretchConstraint
    {
        public int i;
        public int j;
        public float restLen;
        public float shrunkRestLen; // Büzgü/elastik hedef uzunluğu (normal kenarda restLen'e eşit)
    }

    /// <summary>
    /// Komşu iki üçgenin karşı köşeleri (k, l) arasındaki XPBD Distance Bending kısıtı.
    /// Tekilliksiz ve koşulsuz kararlıdır (büzgü/katlanmada patlamaz).
    /// </summary>
    public struct BendConstraint
    {
        public int k;
        public int l;
        public float restLen;
    }

    /// <summary>
    /// İki panelin dikiş vertex çifti.
    /// </summary>
    public struct SeamConstraint
    {
        public int i;
        public int j;
    }

    /// <summary>
    /// SoA simülasyon durumu — simülasyon döngüsünde sıfır GC alloc.
    /// </summary>
    public struct ClothSimState : IDisposable
    {
        public NativeArray<float3> pos;
        public NativeArray<float3> prevPos;
        public NativeArray<float3> vel;
        public NativeArray<float3> normals;
        public NativeArray<float> invMass;
        public NativeArray<float2> uv;
        public NativeArray<int3> triangles;

        public NativeArray<StretchConstraint> stretch;
        public NativeArray<BendConstraint> bend;
        public NativeArray<SeamConstraint> seams;

        public int VertexCount => pos.IsCreated ? pos.Length : 0;
        public int TriangleCount => triangles.IsCreated ? triangles.Length : 0;
        public bool IsCreated => pos.IsCreated;

        public void Dispose()
        {
            if (pos.IsCreated) pos.Dispose();
            if (prevPos.IsCreated) prevPos.Dispose();
            if (vel.IsCreated) vel.Dispose();
            if (normals.IsCreated) normals.Dispose();
            if (invMass.IsCreated) invMass.Dispose();
            if (uv.IsCreated) uv.Dispose();
            if (triangles.IsCreated) triangles.Dispose();
            if (stretch.IsCreated) stretch.Dispose();
            if (bend.IsCreated) bend.Dispose();
            if (seams.IsCreated) seams.Dispose();
        }
    }
}

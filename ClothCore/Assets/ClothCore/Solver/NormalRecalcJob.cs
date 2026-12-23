using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using ClothCore.Data;

namespace ClothCore.Solver
{
    /// <summary>
    /// Alan-ağırlıklı yumuşak vertex normal hesabı + dikiş hattında normal birleştirme (zero-alloc, Burst).
    /// </summary>
    [BurstCompile(FloatPrecision.Standard, FloatMode.Fast)]
    public struct NormalRecalcJob : IJob
    {
        [ReadOnly] public NativeArray<float3> pos;
        [ReadOnly] public NativeArray<int3> triangles;
        [ReadOnly] public NativeArray<SeamConstraint> seams;
        public NativeArray<float3> normals;

        public void Execute()
        {
            int vCount = pos.Length;
            for (int i = 0; i < vCount; i++)
                normals[i] = float3.zero;

            int triCount = triangles.Length;
            for (int t = 0; t < triCount; t++)
            {
                int3 tri = triangles[t];
                float3 p0 = pos[tri.x];
                float3 p1 = pos[tri.y];
                float3 p2 = pos[tri.z];
                float3 fn = math.cross(p1 - p0, p2 - p0);
                normals[tri.x] += fn;
                normals[tri.y] += fn;
                normals[tri.z] += fn;
            }

            // Dikişle birleşen vertex çiftlerinin normallerini ortaklaştır (pürüzsüz dikiş hattı)
            int seamCount = seams.Length;
            for (int s = 0; s < seamCount; s++)
            {
                SeamConstraint sc = seams[s];
                float3 na = normals[sc.i];
                float3 nb = normals[sc.j];
                // Aynı tarafa bakıyorsa ortala (ters sarımlı panellerde iptal etmeyi önle)
                if (math.dot(na, nb) >= 0f)
                {
                    float3 sum = na + nb;
                    normals[sc.i] = sum;
                    normals[sc.j] = sum;
                }
            }

            for (int i = 0; i < vCount; i++)
            {
                float3 n = normals[i];
                float lenSq = math.lengthsq(n);
                normals[i] = lenSq > 1e-12f ? n * math.rsqrt(lenSq) : new float3(0, 1, 0);
            }
        }
    }
}

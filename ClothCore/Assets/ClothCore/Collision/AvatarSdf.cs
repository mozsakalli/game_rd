using System;
using Unity.Collections;
using Unity.Mathematics;

namespace ClothCore.Collision
{
    /// <summary>
    /// 3D Signed Distance Field (SDF) grid'i.
    /// Herhangi bir 3D noktanın avatara olan işaretli mesafesini ve yüzey normalini O(1) sürede döner.
    /// </summary>
    public struct AvatarSdf : IDisposable
    {
        public NativeArray<float> grid;
        public int3 resolution;
        public float3 boundsMin;
        public float3 boundsMax;
        public float3 invCellSize;
        public float3 cellSize;

        public bool IsCreated => grid.IsCreated;

        public void Dispose()
        {
            if (grid.IsCreated) grid.Dispose();
        }

        /// <summary>
        /// Prosedürel moda mankeni için 3D SDF grid'i üretir.
        /// (Görsel manken mesh'i de aynı EvaluateMannequinDistance fonksiyonunu kullanır.)
        /// </summary>
        public static AvatarSdf BakeProceduralMannequin(int3 res)
        {
            float3 bMin = new float3(-0.55f, -0.05f, -0.35f);
            float3 bMax = new float3(0.55f, 1.80f, 0.35f);
            float3 size = bMax - bMin;
            float3 cSize = size / new float3(res - 1);

            var sdf = new AvatarSdf
            {
                grid = new NativeArray<float>(res.x * res.y * res.z, Allocator.Persistent),
                resolution = res,
                boundsMin = bMin,
                boundsMax = bMax,
                cellSize = cSize,
                invCellSize = 1f / cSize
            };

            int idx = 0;
            for (int z = 0; z < res.z; z++)
            {
                float wz = bMin.z + z * cSize.z;
                for (int y = 0; y < res.y; y++)
                {
                    float wy = bMin.y + y * cSize.y;
                    for (int x = 0; x < res.x; x++)
                    {
                        float wx = bMin.x + x * cSize.x;
                        sdf.grid[idx++] = EvaluateMannequinDistance(new float3(wx, wy, wz));
                    }
                }
            }
            return sdf;
        }

        /// <summary>
        /// Trilinear SDF örnekleme + merkezi farkla birim normal.
        /// </summary>
        public void Sample(float3 p, out float dist, out float3 normal)
        {
            dist = SampleDistance(p);
            float eps = cellSize.x * 0.6f;
            float dx = SampleDistance(p + new float3(eps, 0, 0)) - SampleDistance(p - new float3(eps, 0, 0));
            float dy = SampleDistance(p + new float3(0, eps, 0)) - SampleDistance(p - new float3(0, eps, 0));
            float dz = SampleDistance(p + new float3(0, 0, eps)) - SampleDistance(p - new float3(0, 0, eps));
            float3 g = new float3(dx, dy, dz);
            float lenSq = math.lengthsq(g);
            normal = lenSq > 1e-12f ? g * math.rsqrt(lenSq) : new float3(0, 1, 0);
        }

        public float SampleDistance(float3 p)
        {
            float3 f = (p - boundsMin) * invCellSize;
            float3 maxF = new float3(resolution - 2);
            float3 clamped = math.clamp(f, float3.zero, maxF);
            int3 i0 = (int3)clamped;
            float3 t = clamped - i0;

            int strideY = resolution.x;
            int strideZ = resolution.x * resolution.y;
            int baseIdx = i0.x + i0.y * strideY + i0.z * strideZ;

            float c000 = grid[baseIdx];
            float c100 = grid[baseIdx + 1];
            float c010 = grid[baseIdx + strideY];
            float c110 = grid[baseIdx + strideY + 1];
            float c001 = grid[baseIdx + strideZ];
            float c101 = grid[baseIdx + strideZ + 1];
            float c011 = grid[baseIdx + strideZ + strideY];
            float c111 = grid[baseIdx + strideZ + strideY + 1];

            float c00 = math.lerp(c000, c100, t.x);
            float c10 = math.lerp(c010, c110, t.x);
            float c01 = math.lerp(c001, c101, t.x);
            float c11 = math.lerp(c011, c111, t.x);

            float c0 = math.lerp(c00, c10, t.y);
            float c1 = math.lerp(c01, c11, t.y);
            float d = math.lerp(c0, c1, t.z);

            // Grid dışındaysa bounding box mesafesini ekle
            float3 outside = math.max(boundsMin - p, math.max(p - boundsMax, float3.zero));
            return d + math.length(outside);
        }

        /// <summary>
        /// Pürüzsüz analitik moda mankeni (~1.72 m boy, A-pose).
        /// Hem SDF bake hem görsel manken mesh'i bu fonksiyonu paylaşır.
        /// </summary>
        public static float EvaluateMannequinDistance(float3 p)
        {
            // X ekseninde simetrik manken
            float3 ps = new float3(math.abs(p.x), p.y, p.z);

            // Göğüs / üst gövde (elipsoid)
            float dChest = SdEllipsoid(p - new float3(0f, 1.24f, 0.01f), new float3(0.155f, 0.17f, 0.115f));
            // Bel (daha ince)
            float dWaist = SdEllipsoid(p - new float3(0f, 1.04f, 0.00f), new float3(0.118f, 0.13f, 0.092f));
            // Kalça / pelvis
            float dHips = SdEllipsoid(p - new float3(0f, 0.89f, -0.005f), new float3(0.170f, 0.145f, 0.122f));
            // Omuz hattı
            float dShoulders = SdCapsule(ps, new float3(0.0f, 1.38f, 0.0f), new float3(0.175f, 1.36f, 0.0f), 0.062f);

            float dTorso = SmoothMin(dChest, dWaist, 0.08f);
            dTorso = SmoothMin(dTorso, dHips, 0.09f);
            dTorso = SmoothMin(dTorso, dShoulders, 0.05f);

            // Boyun & Baş
            float dNeck = SdCapsule(p, new float3(0f, 1.40f, 0f), new float3(0f, 1.50f, 0f), 0.048f);
            float dHead = SdEllipsoid(p - new float3(0f, 1.61f, 0.005f), new float3(0.082f, 0.105f, 0.092f));
            float dUpper = SmoothMin(dTorso, dNeck, 0.035f);
            dUpper = SmoothMin(dUpper, dHead, 0.02f);

            // A-Pose kollar (vücuttan ~28° açık)
            float dUpperArm = SdCapsule(ps, new float3(0.18f, 1.35f, 0f), new float3(0.31f, 1.09f, -0.01f), 0.044f);
            float dForeArm = SdCapsule(ps, new float3(0.31f, 1.09f, -0.01f), new float3(0.38f, 0.84f, 0.02f), 0.034f);
            float dArm = SmoothMin(dUpperArm, dForeArm, 0.025f);
            float dBody = SmoothMin(dUpper, dArm, 0.035f);

            // Bacaklar
            float dThigh = SdCapsule(ps, new float3(0.088f, 0.85f, 0f), new float3(0.085f, 0.48f, 0f), 0.072f);
            float dCalf = SdCapsule(ps, new float3(0.085f, 0.48f, 0f), new float3(0.080f, 0.08f, -0.01f), 0.048f);
            float dLeg = SmoothMin(dThigh, dCalf, 0.03f);

            return SmoothMin(dBody, dLeg, 0.045f);
        }

        private static float SdEllipsoid(float3 p, float3 r)
        {
            float k0 = math.length(p / r);
            float k1 = math.length(p / (r * r));
            return k0 > 1e-6f ? k0 * (k0 - 1f) / math.max(k1, 1e-6f) : -math.cmin(r);
        }

        private static float SdCapsule(float3 p, float3 a, float3 b, float r)
        {
            float3 pa = p - a;
            float3 ba = b - a;
            float h = math.saturate(math.dot(pa, ba) / math.max(math.dot(ba, ba), 1e-8f));
            return math.length(pa - ba * h) - r;
        }

        private static float SmoothMin(float a, float b, float k)
        {
            float h = math.max(k - math.abs(a - b), 0f) / k;
            return math.min(a, b) - h * h * k * 0.25f;
        }
    }
}

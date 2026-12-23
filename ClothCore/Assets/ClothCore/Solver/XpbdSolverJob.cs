using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using ClothCore.Collision;
using ClothCore.Data;

namespace ClothCore.Solver
{
    /// <summary>
    /// Substepped XPBD kumaş çözücü (Matthias Müller — Small Steps in Physics Simulation).
    /// Tek job içinde 10 substep × 1 Gauss-Seidel iterasyon: düşük uzama, yüksek kararlılık.
    /// </summary>
    [BurstCompile(FloatPrecision.Standard, FloatMode.Fast)]
    public struct XpbdSolverJob : IJob
    {
        public NativeArray<float3> pos;
        public NativeArray<float3> prevPos;
        public NativeArray<float3> vel;
        [ReadOnly] public NativeArray<float> invMass;
        [ReadOnly] public NativeArray<int3> triangles;
        [ReadOnly] public NativeArray<StretchConstraint> stretch;
        [ReadOnly] public NativeArray<BendConstraint> bend;
        [ReadOnly] public NativeArray<SeamConstraint> seams;
        [ReadOnly] public AvatarSdf sdf;

        public float dt;
        public int substeps;
        public float3 gravity;
        public float stretchCompliance;
        public float bendCompliance;
        public float seamCompliance;
        public float seamMaxStep;
        public float shrinkRamp;      // 0..1 arası büzgü ramp-up
        public float airDrag;
        public float damping;
        public float friction;
        public float thickness;

        // Opsiyonel interaktif sürükleme (yumuşak yarıçaplı fırça çekişi)
        public int grabVertex;
        public float3 grabTarget;
        public float grabRadius;

        public void Execute()
        {
            if (substeps <= 0 || dt <= 0f) return;

            float h = dt / substeps;
            float invH = 1f / h;
            float invH2 = invH * invH;
            float alphaStretch = stretchCompliance * invH2;
            float alphaBend = bendCompliance * invH2;
            float alphaSeam = seamCompliance * invH2;
            float dampFactor = math.saturate(1f - damping);

            int vCount = pos.Length;
            int triCount = triangles.Length;
            int stretchCount = stretch.Length;
            int bendCount = bend.Length;
            int seamCount = seams.Length;

            for (int step = 0; step < substeps; step++)
            {
                // 1) Dış kuvvetler + pozisyon tahmini
                for (int i = 0; i < vCount; i++)
                {
                    float w = invMass[i];
                    if (w <= 0f)
                    {
                        prevPos[i] = pos[i];
                        continue;
                    }

                    float3 v = (vel[i] + gravity * h) * dampFactor;
                    vel[i] = v;
                    prevPos[i] = pos[i];
                    pos[i] = pos[i] + v * h;
                }

                // 2) Aerodinamik sürükleme (normal yönünde hava direnci)
                if (airDrag > 0f)
                {
                    for (int t = 0; t < triCount; t++)
                    {
                        int3 tri = triangles[t];
                        float3 p0 = pos[tri.x];
                        float3 p1 = pos[tri.y];
                        float3 p2 = pos[tri.z];

                        float3 n = math.cross(p1 - p0, p2 - p0);
                        float doubleArea = math.length(n);
                        if (doubleArea < 1e-7f) continue;

                        float3 nHat = n / doubleArea;
                        float3 vTri = (vel[tri.x] + vel[tri.y] + vel[tri.z]) * (1f / 3f);
                        float vN = math.dot(vTri, nHat);
                        float dragMag = math.clamp(-airDrag * (0.5f * doubleArea) * vN * h, -0.015f, 0.015f);
                        float3 dp = nHat * dragMag;

                        if (invMass[tri.x] > 0f) pos[tri.x] += dp;
                        if (invMass[tri.y] > 0f) pos[tri.y] += dp;
                        if (invMass[tri.z] > 0f) pos[tri.z] += dp;
                    }
                }

                // 3) Etkileşimli sürükleme kısıtı (yumuşak yarıçap + sınırlı adım -> patlama yok)
                if (grabVertex >= 0 && grabVertex < vCount)
                {
                    float3 gCenter = pos[grabVertex];
                    float3 delta = grabTarget - gCenter;
                    float dist = math.length(delta);
                    float maxStep = 0.012f;
                    if (dist > maxStep)
                        delta *= maxStep / dist;

                    float r = math.max(0.03f, grabRadius);
                    float rSq = r * r;
                    for (int i = 0; i < vCount; i++)
                    {
                        if (invMass[i] <= 0f) continue;
                        float dSq = math.lengthsq(pos[i] - gCenter);
                        if (dSq < rSq)
                        {
                            float wFalloff = 1f - math.sqrt(dSq) / r;
                            wFalloff = wFalloff * wFalloff * 0.45f;
                            pos[i] += delta * wFalloff;
                        }
                    }
                }

                // 4) Dikiş kısıtları (Seam constraints)
                for (int s = 0; s < seamCount; s++)
                {
                    SeamConstraint sc = seams[s];
                    float w0 = invMass[sc.i];
                    float w1 = invMass[sc.j];
                    float wSum = w0 + w1;
                    if (wSum <= 0f) continue;

                    float3 d = pos[sc.j] - pos[sc.i];
                    float len = math.length(d);
                    if (len < 1e-6f) continue;

                    float corr = len / (wSum + alphaSeam);
                    if (corr * wSum > seamMaxStep)
                        corr = seamMaxStep / wSum;

                    float3 n = d / len;
                    pos[sc.i] += n * (corr * w0);
                    pos[sc.j] -= n * (corr * w1);
                }

                // 5) Esneme + Büzgü kısıtları (Stretch XPBD)
                for (int c = 0; c < stretchCount; c++)
                {
                    StretchConstraint sc = stretch[c];
                    float w0 = invMass[sc.i];
                    float w1 = invMass[sc.j];
                    float wSum = w0 + w1;
                    if (wSum <= 0f) continue;

                    float3 d = pos[sc.j] - pos[sc.i];
                    float len = math.length(d);
                    if (len < 1e-6f) continue;

                    float targetLen = math.lerp(sc.restLen, sc.shrunkRestLen, shrinkRamp);
                    float err = len - targetLen;
                    float lambda = err / (wSum + alphaStretch);
                    float3 n = d / len;

                    pos[sc.i] += n * (lambda * w0);
                    pos[sc.j] -= n * (lambda * w1);
                }

                // 6) Bükülme kısıtları (Koşulsuz kararlı XPBD Distance Bending: k <-> l)
                for (int b = 0; b < bendCount; b++)
                {
                    BendConstraint bc = bend[b];
                    float w0 = invMass[bc.k];
                    float w1 = invMass[bc.l];
                    float wSum = w0 + w1;
                    if (wSum <= 0f) continue;

                    float3 d = pos[bc.l] - pos[bc.k];
                    float len = math.length(d);
                    if (len < 1e-6f) continue;

                    float err = len - bc.restLen;
                    float lambda = err / (wSum + alphaBend);
                    float3 n = d / len;

                    pos[bc.k] += n * (lambda * w0);
                    pos[bc.l] -= n * (lambda * w1);
                }

                // 7) Avatar SDF çarpışma + sürtünme + zemin
                for (int i = 0; i < vCount; i++)
                {
                    if (invMass[i] <= 0f) continue;

                    float3 p = pos[i];
                    sdf.Sample(p, out float dist, out float3 n);
                    if (dist < thickness)
                    {
                        float pen = thickness - dist;
                        p += n * pen;

                        // Yüzey sürtünmesi (teğetsel kaymayı azalt)
                        float3 dp = p - prevPos[i];
                        float3 dpN = math.dot(dp, n) * n;
                        float3 dpT = dp - dpN;
                        p -= dpT * friction;
                    }

                    // Zemin koruması
                    if (p.y < 0.01f)
                    {
                        p.y = 0.01f;
                    }

                    pos[i] = p;
                }

                // 8) Hız güncelleme
                for (int i = 0; i < vCount; i++)
                {
                    if (invMass[i] <= 0f)
                    {
                        vel[i] = float3.zero;
                        continue;
                    }

                    float3 v = (pos[i] - prevPos[i]) * invH;
                    // Patlama koruması
                    float vLenSq = math.lengthsq(v);
                    if (vLenSq > 25f) // max 5 m/s
                        v *= 5f * math.rsqrt(vLenSq);
                    vel[i] = v;
                }
            }
        }
    }
}

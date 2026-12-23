using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using ClothCore.Data;
using ClothCore.Arrangement;

namespace ClothCore.Meshing
{
    /// <summary>
    /// 2D PatternDoc'u homojen üçgen mesh'e (Delaunay + hex iç noktalar) ve
    /// XPBD kısıt listelerine (Stretch, Bend, Seam) dönüştürür.
    /// </summary>
    public static class PatternMesher
    {
        public static ClothSimState Build(PatternDoc doc, FabricProfile fabric)
        {
            int panelCount = doc.panels.Count;
            float ds = math.max(0.008f, doc.particleSpacing);

            // 1) Her panelin CCW sarımını garanti et ve kenar yay uzunluklarını ölç
            var edgeLengths = new float[panelCount][];
            var edgeDivisions = new int[panelCount][];
            for (int p = 0; p < panelCount; p++)
            {
                var panel = doc.panels[p];
                panel.EnsureCCW();
                int n = panel.contour.Count;
                edgeLengths[p] = new float[n];
                edgeDivisions[p] = new int[n];
                for (int e = 0; e < n; e++)
                {
                    float len = EstimateBezierLength(panel.contour, e);
                    edgeLengths[p][e] = len;
                    edgeDivisions[p][e] = math.max(2, (int)math.ceil(len / ds));
                }
            }

            // 2) Benzer uzunluktaki dikiş kenarlarını aynı segment sayısına eşitle;
            // büzgülü (uzun <-> kısa) dikişlerde ise kısa kenara aşırı nokta doldurma —
            // aşağıda oransal eşleme (proportional sewing) uygulanacak.
            for (int s = 0; s < doc.seams.Count; s++)
            {
                var seam = doc.seams[s];
                if (seam.panelA < 0 || seam.panelA >= panelCount || seam.panelB < 0 || seam.panelB >= panelCount)
                    continue;
                if (seam.edgeA < 0 || seam.edgeA >= edgeDivisions[seam.panelA].Length ||
                    seam.edgeB < 0 || seam.edgeB >= edgeDivisions[seam.panelB].Length)
                    continue;

                float lenA = math.max(1e-4f, edgeLengths[seam.panelA][seam.edgeA]);
                float lenB = math.max(1e-4f, edgeLengths[seam.panelB][seam.edgeB]);
                float ratio = lenA > lenB ? lenA / lenB : lenB / lenA;
                if (ratio <= 1.25f)
                {
                    int shared = math.max(edgeDivisions[seam.panelA][seam.edgeA], edgeDivisions[seam.panelB][seam.edgeB]);
                    edgeDivisions[seam.panelA][seam.edgeA] = shared;
                    edgeDivisions[seam.panelB][seam.edgeB] = shared;
                }
            }

            // Global mesh birleştirme tamponları
            var allPos3D = new List<float3>(4096);
            var allUV = new List<float2>(4096);
            var allTris = new List<int3>(8192);
            var allStretch = new List<StretchConstraint>(12288);
            var allBend = new List<BendConstraint>(12288);
            var allSeams = new List<SeamConstraint>(512);

            // Her panelin her kenarındaki global vertex indeks listesi (dikiş bağlamak için)
            var panelEdgeVerts = new List<int>[panelCount][];

            for (int p = 0; p < panelCount; p++)
            {
                var panel = doc.panels[p];
                int edgeCount = panel.contour.Count;
                if (edgeCount < 3)
                {
                    panelEdgeVerts[p] = Array.Empty<List<int>>();
                    continue;
                }
                int baseVert = allUV.Count;
                panelEdgeVerts[p] = new List<int>[edgeCount];

                // 3) Sınır noktalarını örnekle (CCW)
                var boundaryPts = new List<float2>(256);
                var boundaryEdgeOwner = new List<int>(256); // her sınır segmentinin ait olduğu orijinal kenar

                for (int e = 0; e < edgeCount; e++)
                {
                    int divs = edgeDivisions[p][e];
                    var ev = new List<int>(divs + 1);
                    panelEdgeVerts[p][e] = ev;

                    for (int k = 0; k < divs; k++)
                    {
                        float t = (float)k / divs;
                        float2 pt = EvalBezierEdge(panel.contour, e, t);
                        int localIdx = boundaryPts.Count;
                        boundaryPts.Add(pt);
                        boundaryEdgeOwner.Add(e);
                        ev.Add(baseVert + localIdx);
                    }
                }
                // Her kenarın bitiş noktasını bir sonraki kenarın başlangıç noktası olarak ekle
                for (int e = 0; e < edgeCount; e++)
                {
                    int nextStart = panelEdgeVerts[p][(e + 1) % edgeCount][0];
                    panelEdgeVerts[p][e].Add(nextStart);
                }

                // 4) İç noktaları eşkenar (hex) ızgara ile üret
                var panelPts = new List<float2>(boundaryPts);
                GenerateHexInteriorPoints(boundaryPts, ds, panelPts);

                // 5) 2D Delaunay üçgenleme + poligon dışı üçgenleri ele
                var localTris = TriangulatePolygon(panelPts, boundaryPts);

                // 6) 2D -> 3D sarma (Arrangement)
                ComputeBounds(boundaryPts, out float2 bMin, out float2 bMax);
                for (int i = 0; i < panelPts.Count; i++)
                {
                    float2 uv = panelPts[i];
                    allUV.Add(uv);
                    allPos3D.Add(ArrangementMapper.MapTo3D(panel, uv, bMin, bMax));
                }

                // 7) Panel içi Stretch & Bend kısıtları
                // Büzgülü sınır kenarı çiftlerini hızlı arama setine koy
                var shrinkEdgeMap = new Dictionary<long, float>();
                foreach (var kv in panel.edgeShrinkRatios)
                {
                    int eIdx = kv.Key;
                    float ratio = kv.Value;
                    var ev = panelEdgeVerts[p][eIdx];
                    for (int k = 0; k < ev.Count - 1; k++)
                    {
                        long key = MakeEdgeKey(ev[k], ev[k + 1]);
                        shrinkEdgeMap[key] = ratio;
                    }
                }

                // Kenar -> komşu üçgen haritası (Bend constraint için)
                var edgeToOpposite = new Dictionary<long, int>(localTris.Count * 2);

                for (int t = 0; t < localTris.Count; t++)
                {
                    int a = baseVert + localTris[t].x;
                    int b = baseVert + localTris[t].y;
                    int c = baseVert + localTris[t].z;

                    // Ön yüz dışarı baksın (Back panelde 3D sarım zıt olduğu için sarımı tutarlı tut)
                    if (panel.side == ArrangementSide.Back)
                        allTris.Add(new int3(a, b, c));
                    else
                        allTris.Add(new int3(a, c, b));

                    RegisterTriangleEdge(a, b, c, allUV, shrinkEdgeMap, edgeToOpposite, allStretch, allBend);
                    RegisterTriangleEdge(b, c, a, allUV, shrinkEdgeMap, edgeToOpposite, allStretch, allBend);
                    RegisterTriangleEdge(c, a, b, allUV, shrinkEdgeMap, edgeToOpposite, allStretch, allBend);
                }
            }

            // 8) Dikiş kısıtları (Oransal dikiş eşleme — uzun kenar her vertex'i kısa kenara oransal dikilir)
            for (int s = 0; s < doc.seams.Count; s++)
            {
                var seam = doc.seams[s];
                if (seam.panelA < 0 || seam.panelA >= panelCount || seam.panelB < 0 || seam.panelB >= panelCount)
                    continue;
                if (seam.edgeA < 0 || seam.edgeA >= panelEdgeVerts[seam.panelA].Length ||
                    seam.edgeB < 0 || seam.edgeB >= panelEdgeVerts[seam.panelB].Length)
                    continue;

                var vertsA = panelEdgeVerts[seam.panelA][seam.edgeA];
                var vertsB = panelEdgeVerts[seam.panelB][seam.edgeB];
                int nA = vertsA.Count;
                int nB = vertsB.Count;
                if (nA < 2 || nB < 2) continue;

                int steps = math.max(nA, nB);
                for (int k = 0; k < steps; k++)
                {
                    float t = steps > 1 ? (float)k / (steps - 1) : 0f;
                    int idxA = math.clamp((int)math.round(t * (nA - 1)), 0, nA - 1);
                    float tB = seam.flip ? (1f - t) : t;
                    int idxB = math.clamp((int)math.round(tB * (nB - 1)), 0, nB - 1);
                    int iA = vertsA[idxA];
                    int iB = vertsB[idxB];
                    if (iA != iB)
                        allSeams.Add(new SeamConstraint { i = iA, j = iB });
                }
            }

            // 9) Vertex kütlelerini üçgen alanından hesapla
            int vCount = allPos3D.Count;
            var masses = new float[vCount];
            for (int t = 0; t < allTris.Count; t++)
            {
                int3 tri = allTris[t];
                float2 p0 = allUV[tri.x];
                float2 p1 = allUV[tri.y];
                float2 p2 = allUV[tri.z];
                float area = 0.5f * math.abs((p1.x - p0.x) * (p2.y - p0.y) - (p2.x - p0.x) * (p1.y - p0.y));
                float m = area * fabric.density / 3f;
                masses[tri.x] += m;
                masses[tri.y] += m;
                masses[tri.z] += m;
            }

            // 10) NativeArray SoA paketleme
            var state = new ClothSimState
            {
                pos = new NativeArray<float3>(vCount, Allocator.Persistent),
                prevPos = new NativeArray<float3>(vCount, Allocator.Persistent),
                vel = new NativeArray<float3>(vCount, Allocator.Persistent),
                normals = new NativeArray<float3>(vCount, Allocator.Persistent),
                invMass = new NativeArray<float>(vCount, Allocator.Persistent),
                uv = new NativeArray<float2>(vCount, Allocator.Persistent),
                triangles = new NativeArray<int3>(allTris.Count, Allocator.Persistent),
                stretch = new NativeArray<StretchConstraint>(allStretch.Count, Allocator.Persistent),
                bend = new NativeArray<BendConstraint>(allBend.Count, Allocator.Persistent),
                seams = new NativeArray<SeamConstraint>(allSeams.Count, Allocator.Persistent)
            };

            for (int i = 0; i < vCount; i++)
            {
                state.pos[i] = allPos3D[i];
                state.prevPos[i] = allPos3D[i];
                state.vel[i] = float3.zero;
                state.normals[i] = new float3(0, 0, 1);
                state.uv[i] = allUV[i];
                state.invMass[i] = masses[i] > 1e-6f ? (1f / masses[i]) : 0f;
            }

            for (int i = 0; i < allTris.Count; i++) state.triangles[i] = allTris[i];
            for (int i = 0; i < allStretch.Count; i++) state.stretch[i] = allStretch[i];
            for (int i = 0; i < allBend.Count; i++) state.bend[i] = allBend[i];
            for (int i = 0; i < allSeams.Count; i++) state.seams[i] = allSeams[i];

            return state;
        }

        private static void RegisterTriangleEdge(
            int a, int b, int opp,
            List<float2> allUV,
            Dictionary<long, float> shrinkEdgeMap,
            Dictionary<long, int> edgeToOpposite,
            List<StretchConstraint> stretchList,
            List<BendConstraint> bendList)
        {
            long key = MakeEdgeKey(a, b);
            if (!edgeToOpposite.TryGetValue(key, out int prevOpp))
            {
                edgeToOpposite[key] = opp;
                float restLen = math.max(1e-4f, math.length(allUV[a] - allUV[b]));
                float shrunkLen = restLen;
                if (shrinkEdgeMap.TryGetValue(key, out float ratio))
                    shrunkLen = math.max(1e-4f, restLen * ratio);
                stretchList.Add(new StretchConstraint
                {
                    i = a,
                    j = b,
                    restLen = restLen,
                    shrunkRestLen = shrunkLen
                });
            }
            else
            {
                // Komşu iki üçgenin karşı köşeleri (prevOpp, opp) arası Distance Bending kısıtı
                float bendRest = math.max(1e-4f, math.length(allUV[prevOpp] - allUV[opp]));
                bendList.Add(new BendConstraint
                {
                    k = prevOpp,
                    l = opp,
                    restLen = bendRest
                });
            }
        }

        private static long MakeEdgeKey(int a, int b)
        {
            int lo = a < b ? a : b;
            int hi = a < b ? b : a;
            return ((long)lo << 32) | (uint)hi;
        }

        private static float2 EvalBezierEdge(List<PatternVertex> contour, int edgeIdx, float t)
        {
            var v0 = contour[edgeIdx];
            var v1 = contour[(edgeIdx + 1) % contour.Count];
            float2 p0 = v0.pos;
            float2 p3 = v1.pos;
            float2 p1 = p0 + v0.handleOut;
            float2 p2 = p3 + v1.handleIn;

            float u = 1f - t;
            float uu = u * u;
            float tt = t * t;
            return (uu * u) * p0 + (3f * uu * t) * p1 + (3f * u * tt) * p2 + (tt * t) * p3;
        }

        private static float EstimateBezierLength(List<PatternVertex> contour, int edgeIdx)
        {
            const int steps = 16;
            float len = 0f;
            float2 prev = EvalBezierEdge(contour, edgeIdx, 0f);
            for (int i = 1; i <= steps; i++)
            {
                float2 cur = EvalBezierEdge(contour, edgeIdx, (float)i / steps);
                len += math.length(cur - prev);
                prev = cur;
            }
            return len;
        }

        private static void ComputeBounds(List<float2> pts, out float2 minPt, out float2 maxPt)
        {
            minPt = new float2(float.MaxValue, float.MaxValue);
            maxPt = new float2(float.MinValue, float.MinValue);
            for (int i = 0; i < pts.Count; i++)
            {
                minPt = math.min(minPt, pts[i]);
                maxPt = math.max(maxPt, pts[i]);
            }
        }

        private static void GenerateHexInteriorPoints(List<float2> boundary, float ds, List<float2> output)
        {
            ComputeBounds(boundary, out float2 bMin, out float2 bMax);
            float dy = ds * 0.8660254f; // sqrt(3)/2
            float minDistSq = (ds * 0.52f) * (ds * 0.52f);

            int row = 0;
            for (float y = bMin.y + dy * 0.5f; y < bMax.y; y += dy, row++)
            {
                float xOffset = (row & 1) == 1 ? ds * 0.5f : 0f;
                for (float x = bMin.x + xOffset; x < bMax.x; x += ds)
                {
                    float2 p = new float2(x, y);
                    if (!IsPointInPolygon(p, boundary))
                        continue;
                    if (DistanceSqToPolygon(p, boundary) < minDistSq)
                        continue;
                    output.Add(p);
                }
            }
        }

        private static bool IsPointInPolygon(float2 p, List<float2> poly)
        {
            bool inside = false;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                float2 a = poly[i];
                float2 b = poly[j];
                bool intersect = ((a.y > p.y) != (b.y > p.y)) &&
                                 (p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y + 1e-12f) + a.x);
                if (intersect) inside = !inside;
            }
            return inside;
        }

        private static float DistanceSqToPolygon(float2 p, List<float2> poly)
        {
            float best = float.MaxValue;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                float2 a = poly[i];
                float2 b = poly[(i + 1) % n];
                float2 ab = b - a;
                float denom = math.dot(ab, ab);
                float t = denom > 1e-12f ? math.saturate(math.dot(p - a, ab) / denom) : 0f;
                float2 d = p - (a + t * ab);
                float dSq = math.dot(d, d);
                if (dSq < best) best = dSq;
            }
            return best;
        }

        /// <summary>
        /// Bowyer-Watson 2D Delaunay üçgenleme + poligon içi filtreleme.
        /// </summary>
        private static List<int3> TriangulatePolygon(List<float2> pts, List<float2> boundary)
        {
            int n = pts.Count;
            ComputeBounds(pts, out float2 bMin, out float2 bMax);
            float2 center = 0.5f * (bMin + bMax);
            float delta = math.max(bMax.x - bMin.x, bMax.y - bMin.y) * 4f + 1f;

            // Süper üçgen köşeleri (son 3 indeks)
            var workPts = new List<float2>(n + 3);
            workPts.AddRange(pts);
            int s0 = n;
            int s1 = n + 1;
            int s2 = n + 2;
            workPts.Add(new float2(center.x - delta, center.y - delta));
            workPts.Add(new float2(center.x + delta, center.y - delta));
            workPts.Add(new float2(center.x, center.y + delta * 1.5f));

            var tris = new List<int3>(n * 2 + 4) { new int3(s0, s1, s2) };
            var badTris = new List<int>(32);
            var polyEdges = new List<int2>(64);

            for (int pIdx = 0; pIdx < n; pIdx++)
            {
                float2 p = workPts[pIdx];
                badTris.Clear();

                for (int t = 0; t < tris.Count; t++)
                {
                    int3 tri = tris[t];
                    if (InCircumcircle(p, workPts[tri.x], workPts[tri.y], workPts[tri.z]))
                        badTris.Add(t);
                }

                polyEdges.Clear();
                for (int bi = 0; bi < badTris.Count; bi++)
                {
                    int3 tri = tris[badTris[bi]];
                    AddOrCancelEdge(polyEdges, tri.x, tri.y);
                    AddOrCancelEdge(polyEdges, tri.y, tri.z);
                    AddOrCancelEdge(polyEdges, tri.z, tri.x);
                }

                // Kötü üçgenleri sondan başa sil
                for (int bi = badTris.Count - 1; bi >= 0; bi--)
                {
                    int idx = badTris[bi];
                    int last = tris.Count - 1;
                    tris[idx] = tris[last];
                    tris.RemoveAt(last);
                }

                for (int ei = 0; ei < polyEdges.Count; ei++)
                {
                    int2 e = polyEdges[ei];
                    tris.Add(EnsureCCW(e.x, e.y, pIdx, workPts));
                }
            }

            // Süper üçgen köşelerini ve poligon dışındaki üçgenleri çıkar
            var result = new List<int3>(tris.Count);
            for (int t = 0; t < tris.Count; t++)
            {
                int3 tri = tris[t];
                if (tri.x >= n || tri.y >= n || tri.z >= n)
                    continue;

                float2 a = pts[tri.x];
                float2 b = pts[tri.y];
                float2 c = pts[tri.z];
                float2 centroid = (a + b + c) * (1f / 3f);

                // Konkav yaka/kol oyuntularında dışarı taşan üçgenleri ele
                if (!IsPointInPolygon(centroid, boundary))
                    continue;

                // Kenar orta noktaları da içeride/sınırda olmalı
                if (!IsPointInOrOnPolygon(0.5f * (a + b), boundary) ||
                    !IsPointInOrOnPolygon(0.5f * (b + c), boundary) ||
                    !IsPointInOrOnPolygon(0.5f * (c + a), boundary))
                    continue;

                result.Add(tri);
            }

            return result;
        }

        private static bool IsPointInOrOnPolygon(float2 p, List<float2> poly)
        {
            if (IsPointInPolygon(p, poly)) return true;
            return DistanceSqToPolygon(p, poly) < 1e-6f;
        }

        private static void AddOrCancelEdge(List<int2> edges, int a, int b)
        {
            for (int i = 0; i < edges.Count; i++)
            {
                if ((edges[i].x == b && edges[i].y == a) || (edges[i].x == a && edges[i].y == b))
                {
                    int last = edges.Count - 1;
                    edges[i] = edges[last];
                    edges.RemoveAt(last);
                    return;
                }
            }
            edges.Add(new int2(a, b));
        }

        private static int3 EnsureCCW(int a, int b, int c, List<float2> pts)
        {
            float2 pa = pts[a];
            float2 pb = pts[b];
            float2 pc = pts[c];
            float cross = (pb.x - pa.x) * (pc.y - pa.y) - (pb.y - pa.y) * (pc.x - pa.x);
            return cross >= 0f ? new int3(a, b, c) : new int3(a, c, b);
        }

        private static bool InCircumcircle(float2 p, float2 a, float2 b, float2 c)
        {
            double ax = a.x - p.x;
            double ay = a.y - p.y;
            double bx = b.x - p.x;
            double by = b.y - p.y;
            double cx = c.x - p.x;
            double cy = c.y - p.y;

            double det = (ax * ax + ay * ay) * (bx * cy - cx * by)
                       - (bx * bx + by * by) * (ax * cy - cx * ay)
                       + (cx * cx + cy * cy) * (ax * by - bx * ay);

            double orient = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
            return orient > 0.0 ? det > 1e-12 : det < -1e-12;
        }
    }
}

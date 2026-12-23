using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using ClothCore.Collision;

namespace ClothCore.UnityBridge
{
    /// <summary>
    /// AvatarSdf.EvaluateMannequinDistance sıfır-yüzeyinden Surface Nets ile
    /// pürüzsüz görsel manken Mesh'i üretir (görsel ve fizik SDF birebir eşleşir).
    /// </summary>
    public static class ProceduralMannequinMesh
    {
        public static Mesh BuildFromSdf(AvatarSdf sdf)
        {
            int3 res = sdf.resolution;
            int nx = res.x;
            int ny = res.y;
            int nz = res.z;
            int strideY = nx;
            int strideZ = nx * ny;

            int cellCount = (nx - 1) * (ny - 1) * (nz - 1);
            var cellToVert = new int[cellCount];
            for (int i = 0; i < cellCount; i++) cellToVert[i] = -1;

            var verts = new List<Vector3>(8192);
            var norms = new List<Vector3>(8192);
            var indices = new List<int>(24576);

            int CellIdx(int x, int y, int z) => x + y * (nx - 1) + z * (nx - 1) * (ny - 1);

            // 1) İşaret değiştiren her hücre için yüzey noktası oluştur
            for (int z = 0; z < nz - 1; z++)
            {
                for (int y = 0; y < ny - 1; y++)
                {
                    for (int x = 0; x < nx - 1; x++)
                    {
                        int b = x + y * strideY + z * strideZ;
                        float d000 = sdf.grid[b];
                        float d100 = sdf.grid[b + 1];
                        float d010 = sdf.grid[b + strideY];
                        float d110 = sdf.grid[b + strideY + 1];
                        float d001 = sdf.grid[b + strideZ];
                        float d101 = sdf.grid[b + strideZ + 1];
                        float d011 = sdf.grid[b + strideZ + strideY];
                        float d111 = sdf.grid[b + strideZ + strideY + 1];

                        int mask = 0;
                        if (d000 < 0f) mask |= 1;
                        if (d100 < 0f) mask |= 2;
                        if (d010 < 0f) mask |= 4;
                        if (d110 < 0f) mask |= 8;
                        if (d001 < 0f) mask |= 16;
                        if (d101 < 0f) mask |= 32;
                        if (d011 < 0f) mask |= 64;
                        if (d111 < 0f) mask |= 128;

                        if (mask == 0 || mask == 255) continue;

                        // Hücre merkezine en yakın sıfır-geçiş ortalaması
                        float3 sum = float3.zero;
                        int crossings = 0;
                        AccumEdge(d000, d100, new float3(0, 0, 0), new float3(1, 0, 0), ref sum, ref crossings);
                        AccumEdge(d010, d110, new float3(0, 1, 0), new float3(1, 1, 0), ref sum, ref crossings);
                        AccumEdge(d001, d101, new float3(0, 0, 1), new float3(1, 0, 1), ref sum, ref crossings);
                        AccumEdge(d011, d111, new float3(0, 1, 1), new float3(1, 1, 1), ref sum, ref crossings);

                        AccumEdge(d000, d010, new float3(0, 0, 0), new float3(0, 1, 0), ref sum, ref crossings);
                        AccumEdge(d100, d110, new float3(1, 0, 0), new float3(1, 1, 0), ref sum, ref crossings);
                        AccumEdge(d001, d011, new float3(0, 0, 1), new float3(0, 1, 1), ref sum, ref crossings);
                        AccumEdge(d101, d111, new float3(1, 0, 1), new float3(1, 1, 1), ref sum, ref crossings);

                        AccumEdge(d000, d001, new float3(0, 0, 0), new float3(0, 0, 1), ref sum, ref crossings);
                        AccumEdge(d100, d101, new float3(1, 0, 0), new float3(1, 0, 1), ref sum, ref crossings);
                        AccumEdge(d010, d011, new float3(0, 1, 0), new float3(0, 1, 1), ref sum, ref crossings);
                        AccumEdge(d110, d111, new float3(1, 1, 0), new float3(1, 1, 1), ref sum, ref crossings);

                        float3 localPos = crossings > 0 ? (sum / crossings) : new float3(0.5f);
                        float3 worldPos = sdf.boundsMin + (new float3(x, y, z) + localPos) * sdf.cellSize;

                        // 1 adım Newton projeksiyonu: tam SDF=0 yüzeyine oturt
                        sdf.Sample(worldPos, out float dist, out float3 n);
                        worldPos -= n * dist;

                        cellToVert[CellIdx(x, y, z)] = verts.Count;
                        verts.Add(new Vector3(worldPos.x, worldPos.y, worldPos.z));
                        norms.Add(new Vector3(n.x, n.y, n.z));
                    }
                }
            }

            // 2) İşaret değiştiren her iç kenar için 4 komşu hücreyi quad (2 üçgen) olarak bağla
            for (int z = 1; z < nz - 1; z++)
            {
                for (int y = 1; y < ny - 1; y++)
                {
                    for (int x = 1; x < nx - 1; x++)
                    {
                        int b = x + y * strideY + z * strideZ;
                        float d0 = sdf.grid[b];

                        // X kenarı (x -> x+1)
                        if (x < nx - 1)
                        {
                            float d1 = sdf.grid[b + 1];
                            if ((d0 < 0f) != (d1 < 0f))
                            {
                                EmitQuad(
                                    cellToVert[CellIdx(x, y - 1, z - 1)],
                                    cellToVert[CellIdx(x, y, z - 1)],
                                    cellToVert[CellIdx(x, y, z)],
                                    cellToVert[CellIdx(x, y - 1, z)],
                                    d0 < 0f, indices);
                            }
                        }

                        // Y kenarı (y -> y+1)
                        if (y < ny - 1)
                        {
                            float d1 = sdf.grid[b + strideY];
                            if ((d0 < 0f) != (d1 < 0f))
                            {
                                EmitQuad(
                                    cellToVert[CellIdx(x - 1, y, z - 1)],
                                    cellToVert[CellIdx(x - 1, y, z)],
                                    cellToVert[CellIdx(x, y, z)],
                                    cellToVert[CellIdx(x, y, z - 1)],
                                    d0 < 0f, indices);
                            }
                        }

                        // Z kenarı (z -> z+1)
                        if (z < nz - 1)
                        {
                            float d1 = sdf.grid[b + strideZ];
                            if ((d0 < 0f) != (d1 < 0f))
                            {
                                EmitQuad(
                                    cellToVert[CellIdx(x - 1, y - 1, z)],
                                    cellToVert[CellIdx(x, y - 1, z)],
                                    cellToVert[CellIdx(x, y, z)],
                                    cellToVert[CellIdx(x - 1, y, z)],
                                    d0 < 0f, indices);
                            }
                        }
                    }
                }
            }

            var mesh = new Mesh
            {
                name = "ProceduralMannequin",
                indexFormat = UnityEngine.Rendering.IndexFormat.UInt32
            };
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void AccumEdge(float da, float db, float3 pa, float3 pb, ref float3 sum, ref int count)
        {
            if ((da < 0f) == (db < 0f)) return;
            float t = da / (da - db);
            sum += math.lerp(pa, pb, math.saturate(t));
            count++;
        }

        private static void EmitQuad(int v0, int v1, int v2, int v3, bool flip, List<int> indices)
        {
            if (v0 < 0 || v1 < 0 || v2 < 0 || v3 < 0) return;
            if (flip)
            {
                indices.Add(v0); indices.Add(v1); indices.Add(v2);
                indices.Add(v0); indices.Add(v2); indices.Add(v3);
            }
            else
            {
                indices.Add(v0); indices.Add(v2); indices.Add(v1);
                indices.Add(v0); indices.Add(v3); indices.Add(v2);
            }
        }
    }
}

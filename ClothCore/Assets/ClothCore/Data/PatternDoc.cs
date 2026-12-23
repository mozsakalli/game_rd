using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace ClothCore.Data
{
    public enum GarmentPreset
    {
        TShirt = 0,
        GatheredSkirt = 1,
        Blank = 2
    }

    public enum ArrangementSide
    {
        Front = 0,
        Back = 1
    }

    /// <summary>
    /// 2D kalıp köşe noktası (metre cinsinden). Handle'lar sıfırsa kenar düzdür.
    /// </summary>
    [Serializable]
    public struct PatternVertex
    {
        public float2 pos;
        public float2 handleIn;   // Önceki kenarın geliş kontrol noktası (pos'a göre göreli)
        public float2 handleOut;  // Sonraki kenarın çıkış kontrol noktası (pos'a göre göreli)

        public PatternVertex(float x, float y)
        {
            pos = new float2(x, y);
            handleIn = float2.zero;
            handleOut = float2.zero;
        }

        public PatternVertex(float x, float y, float2 hIn, float2 hOut)
        {
            pos = new float2(x, y);
            handleIn = hIn;
            handleOut = hOut;
        }
    }

    /// <summary>
    /// Kapalı 2D kumaş paneli (CCW sarım sırası, metre cinsinden).
    /// </summary>
    [Serializable]
    public class PatternPanel
    {
        public string id;
        public List<PatternVertex> contour = new List<PatternVertex>();
        public ArrangementSide side = ArrangementSide.Front;
        public int layer = 0;

        // 2D editör kanvasında panel yerleşim ofseti (metre cinsinden)
        public float2 canvasPos = float2.zero;

        // 2D -> 3D sarma parametreleri (manken eksenine göre)
        public float arrangeYBottom = 0.90f;    // Panelin alt kenarının mankendeki Y yüksekliği
        public float arrangeRadius = 0.20f;     // Sarma silindiri yarıçapı (m)
        public float arrangeWrapFraction = 0.85f; // Silindir yayına sarma katsayısı [0..1]

        // Opsiyonel: kenar başına büzgü/elastik oranı (1 = normal, <1 = lastik/büzgü)
        public Dictionary<int, float> edgeShrinkRatios = new Dictionary<int, float>();

        public float GetEdgeShrink(int edgeIdx)
        {
            return edgeShrinkRatios != null && edgeShrinkRatios.TryGetValue(edgeIdx, out float r) ? r : 1f;
        }

        public void SetEdgeShrink(int edgeIdx, float ratio)
        {
            if (edgeShrinkRatios == null) edgeShrinkRatios = new Dictionary<int, float>();
            if (math.abs(ratio - 1f) < 0.005f) edgeShrinkRatios.Remove(edgeIdx);
            else edgeShrinkRatios[edgeIdx] = math.clamp(ratio, 0.35f, 1.5f);
        }

        /// <summary>
        /// Serbest çizilen poligon saat yönündeyse (signed area < 0) CCW'ye çevirir.
        /// </summary>
        public void EnsureCCW()
        {
            int n = contour.Count;
            if (n < 3) return;
            float area2 = 0f;
            for (int i = 0; i < n; i++)
            {
                float2 a = contour[i].pos;
                float2 b = contour[(i + 1) % n].pos;
                area2 += a.x * b.y - b.x * a.y;
            }
            if (area2 < 0f)
            {
                contour.Reverse();
                for (int i = 0; i < n; i++)
                {
                    var v = contour[i];
                    var tmp = v.handleIn;
                    v.handleIn = v.handleOut;
                    v.handleOut = tmp;
                    contour[i] = v;
                }
            }
        }
    }

    /// <summary>
    /// İki panel kenarı arasındaki dikiş bağlantısı.
    /// Edge indeksi i: contour[i] -> contour[(i+1) % N] kenarını temsil eder.
    /// </summary>
    [Serializable]
    public struct PatternSeam
    {
        public int panelA;
        public int edgeA;
        public int panelB;
        public int edgeB;
        public bool flip;        // Karşılıklı panellerde kenar yönleri ters akar -> true

        public PatternSeam(int panelA, int edgeA, int panelB, int edgeB, bool flip = true)
        {
            this.panelA = panelA;
            this.edgeA = edgeA;
            this.panelB = panelB;
            this.edgeB = edgeB;
            this.flip = flip;
        }
    }

    /// <summary>
    /// Kıyafetin tek gerçek kaynağı: 2D paneller + dikiş grafı + hedef mesh çözünürlüğü.
    /// </summary>
    [Serializable]
    public class PatternDoc
    {
        public string name;
        public float particleSpacing = 0.022f; // Hedef üçgen kenar uzunluğu (m) ~2.2 cm -> ~3500-5000 üçgen
        public List<PatternPanel> panels = new List<PatternPanel>();
        public List<PatternSeam> seams = new List<PatternSeam>();

        public static PatternDoc CreatePreset(GarmentPreset preset)
        {
            switch (preset)
            {
                case GarmentPreset.GatheredSkirt: return CreateGatheredSkirt();
                case GarmentPreset.Blank: return CreateBlank();
                default: return CreateTShirt();
            }
        }

        public static PatternDoc CreateBlank()
        {
            return new PatternDoc
            {
                name = "Custom Design",
                particleSpacing = 0.022f
            };
        }

        public static float2 EvalBezierEdge(List<PatternVertex> contour, int edgeIdx, float t)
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

        /// <summary>
        /// Ön + Arka panelli kolsuz üst/tişört (omuz + yan dikişler, Bezier yaka ve kol oyuntusu).
        /// Manken referansı: bel Y=1.02, göğüs Y=1.22, omuz Y=1.41, boyun Y=1.45.
        /// </summary>
        public static PatternDoc CreateTShirt()
        {
            var doc = new PatternDoc
            {
                name = "Basic Top",
                particleSpacing = 0.020f
            };

            PatternPanel BuildBodice(string id, ArrangementSide side, float neckDrop)
            {
                var p = new PatternPanel
                {
                    id = id,
                    side = side,
                    arrangeYBottom = 0.86f,
                    arrangeRadius = 0.21f,
                    arrangeWrapFraction = 0.85f
                };

                // CCW kontur (metre cinsinden, x=0 merkez, y=0 etek ucu):
                // 0: sol alt (-0.23, 0.00)
                // 1: sağ alt (+0.23, 0.00)          [edge 0: alt kenar]
                // 2: sağ koltuk altı (+0.22, 0.36)  [edge 1: sağ yan dikiş]
                // 3: sağ omuz ucu (+0.18, 0.56)     [edge 2: sağ kol oyuntusu]
                // 4: sağ yaka (+0.075, 0.585)       [edge 3: sağ omuz dikişi]
                // 5: sol yaka (-0.075, 0.585)       [edge 4: yaka oyuntusu (Bezier)]
                // 6: sol omuz ucu (-0.18, 0.56)     [edge 5: sol omuz dikişi]
                // 7: sol koltuk altı (-0.22, 0.36)  [edge 6: sol kol oyuntusu]
                //                                   [edge 7: sol yan dikiş]
                p.contour.Add(new PatternVertex(-0.23f, 0.00f));
                p.contour.Add(new PatternVertex(0.23f, 0.00f));
                p.contour.Add(new PatternVertex(0.22f, 0.36f, float2.zero, new float2(-0.04f, 0.06f)));
                p.contour.Add(new PatternVertex(0.18f, 0.56f, new float2(0.01f, -0.06f), float2.zero));
                p.contour.Add(new PatternVertex(0.075f, 0.585f, float2.zero, new float2(-0.02f, -neckDrop)));
                p.contour.Add(new PatternVertex(-0.075f, 0.585f, new float2(0.02f, -neckDrop), float2.zero));
                p.contour.Add(new PatternVertex(-0.18f, 0.56f, float2.zero, new float2(-0.01f, -0.06f)));
                p.contour.Add(new PatternVertex(-0.22f, 0.36f, new float2(0.04f, 0.06f), float2.zero));
                return p;
            }

            var front = BuildBodice("Front", ArrangementSide.Front, neckDrop: 0.095f);
            front.canvasPos = new float2(-0.30f, -0.30f);
            var back = BuildBodice("Back", ArrangementSide.Back, neckDrop: 0.035f);
            back.canvasPos = new float2(0.30f, -0.30f);
            doc.panels.Add(front);
            doc.panels.Add(back);

            // Ön ve arka paneller zıt yönlere baktığı için:
            // Ön'ün sağ kenarı (edge 1, +X) ↔ Arka'nın sol kenarı (edge 7, -X, dünya uzayında +X)
            // Ön'ün sol kenarı (edge 7, -X) ↔ Arka'nın sağ kenarı (edge 1, +X, dünya uzayında -X)
            doc.seams.Add(new PatternSeam(0, 1, 1, 7, flip: true)); // Sağ yan dikiş
            doc.seams.Add(new PatternSeam(0, 7, 1, 1, flip: true)); // Sol yan dikiş
            doc.seams.Add(new PatternSeam(0, 3, 1, 5, flip: true)); // Sağ omuz dikişi
            doc.seams.Add(new PatternSeam(0, 5, 1, 3, flip: true)); // Sol omuz dikişi

            return doc;
        }

        /// <summary>
        /// Büzgülü kloş etek: Dar bel bandı (ön+arka) + 2.1x daha geniş etek panelleri (ön+arka).
        /// Uzun kenarın kısa kenara dikilmesiyle tamamen fizikten doğal bel büzgüsü oluşur.
        /// </summary>
        public static PatternDoc CreateGatheredSkirt()
        {
            var doc = new PatternDoc
            {
                name = "Gathered Skirt",
                particleSpacing = 0.022f
            };

            PatternPanel BuildWaistband(string id, ArrangementSide side)
            {
                var p = new PatternPanel
                {
                    id = id,
                    side = side,
                    arrangeYBottom = 0.99f,
                    arrangeRadius = 0.165f,
                    arrangeWrapFraction = 0.92f
                };
                // Yarım bel çevresi ~0.39 m, yükseklik 0.06 m
                // edge 0: alt (eteğe dikilecek), edge 1: sağ yan, edge 2: üst bel, edge 3: sol yan
                p.contour.Add(new PatternVertex(-0.195f, 0.00f));
                p.contour.Add(new PatternVertex(0.195f, 0.00f));
                p.contour.Add(new PatternVertex(0.190f, 0.06f));
                p.contour.Add(new PatternVertex(-0.190f, 0.06f));
                // Bel bandı üst kenarı hafif elastik: mankenin beline sıkı oturur
                p.edgeShrinkRatios[2] = 0.92f;
                return p;
            }

            PatternPanel BuildSkirtPanel(string id, ArrangementSide side)
            {
                var p = new PatternPanel
                {
                    id = id,
                    side = side,
                    arrangeYBottom = 0.43f,
                    arrangeRadius = 0.25f,
                    arrangeWrapFraction = 0.95f
                };
                // Üst kenar genişliği 0.78 m (bel bandının 2.0 katı -> %50 doğal büzgü!)
                // Alt kenar genişliği 0.92 m (kloş açılım), boy 0.55 m
                // edge 0: alt etek ucu, edge 1: sağ yan, edge 2: üst büzgü kenarı, edge 3: sol yan
                p.contour.Add(new PatternVertex(-0.46f, 0.00f));
                p.contour.Add(new PatternVertex(0.46f, 0.00f));
                p.contour.Add(new PatternVertex(0.39f, 0.55f));
                p.contour.Add(new PatternVertex(-0.39f, 0.55f));
                // Üst kenarda hafif elastik büzgü desteği -> daha sık ve temiz pililer
                p.edgeShrinkRatios[2] = 0.52f;
                return p;
            }

            var wf = BuildWaistband("WaistFront", ArrangementSide.Front);
            wf.canvasPos = new float2(-0.52f, 0.34f);
            var wb = BuildWaistband("WaistBack", ArrangementSide.Back);
            wb.canvasPos = new float2(0.52f, 0.34f);
            var sf = BuildSkirtPanel("SkirtFront", ArrangementSide.Front);
            sf.canvasPos = new float2(-0.52f, -0.32f);
            var sb = BuildSkirtPanel("SkirtBack", ArrangementSide.Back);
            sb.canvasPos = new float2(0.52f, -0.32f);

            doc.panels.Add(wf); // 0
            doc.panels.Add(wb); // 1
            doc.panels.Add(sf); // 2
            doc.panels.Add(sb); // 3

            // Bel bandı yan dikişleri
            doc.seams.Add(new PatternSeam(0, 1, 1, 3, flip: true));
            doc.seams.Add(new PatternSeam(0, 3, 1, 1, flip: true));

            // Etek yan dikişleri
            doc.seams.Add(new PatternSeam(2, 1, 3, 3, flip: true));
            doc.seams.Add(new PatternSeam(2, 3, 3, 1, flip: true));

            // Bel bandı alt kenarı (edge 0, soldan sağa) ↔ Etek üst kenarı (edge 2, sağdan sola -> flip=true)
            doc.seams.Add(new PatternSeam(0, 0, 2, 2, flip: true));
            doc.seams.Add(new PatternSeam(1, 0, 3, 2, flip: true));

            return doc;
        }
    }
}

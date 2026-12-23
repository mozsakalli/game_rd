using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using ClothCore.Data;

namespace ClothCore.UnityBridge
{
    public enum PatternTool
    {
        Edit = 0,
        Draw = 1,
        Sew = 2
    }

    /// <summary>
    /// Sağ yarı ekranda çalışan GPU hızlandırmalı 2D Bezier kalıp ve dikiş editörü.
    /// Kendi Orthographic kamerasını ve tek dinamik Mesh'ini kullanır (URP 2D/3D tam uyumlu).
    /// </summary>
    public class PatternEditor2D
    {
        private const float WorldOffsetX = 120f;

        private static readonly Color[] SeamPalette =
        {
            new Color(0.98f, 0.78f, 0.20f, 1f),
            new Color(0.28f, 0.88f, 0.76f, 1f),
            new Color(0.98f, 0.42f, 0.68f, 1f),
            new Color(0.56f, 0.84f, 0.26f, 1f),
            new Color(0.58f, 0.52f, 0.98f, 1f),
            new Color(0.98f, 0.55f, 0.22f, 1f),
            new Color(0.32f, 0.76f, 0.98f, 1f),
            new Color(0.95f, 0.35f, 0.35f, 1f)
        };

        public PatternDoc Doc { get; private set; }
        public PatternTool ActiveTool { get; set; } = PatternTool.Edit;
        public ArrangementSide DrawSide { get; set; } = ArrangementSide.Front;
        public bool AutoLiveDrape { get; set; } = true;

        public int SelectedPanel { get; private set; } = -1;
        public int SelectedVertex { get; private set; } = -1;
        public int SelectedEdge { get; private set; } = -1;

        public Rect ViewportRect { get; private set; }
        public event Action OnPatternCommitted;

        private Camera _cam;
        private GameObject _camGo;
        private GameObject _meshGo;
        private Mesh _mesh;

        private Vector2 _pan = new Vector2(0f, 0.05f);
        private float _orthoSize = 0.78f;

        // Sürükleme durumu
        private enum DragMode { None, Vertex, HandleIn, HandleOut, Panel, Pan }
        private DragMode _dragMode = DragMode.None;
        private Vector2 _dragStartCanvas;
        private Vector2 _dragStartItemPos;
        private Vector2 _dragStartScreen;
        private bool _dirtyDuringDrag;

        // Çift tıklama algılama (kenar bölme için)
        private float _lastClickTime;
        private int _lastClickPanel = -1;
        private int _lastClickEdge = -1;

        // Draw modu geçici poligonu
        private readonly List<float2> _drawPoints = new List<float2>();

        // Sew modu ilk seçili kenar
        private int _sewPendingPanel = -1;
        private int _sewPendingEdge = -1;

        // Tek draw-call dinamik mesh tamponları
        private readonly List<Vector3> _verts = new List<Vector3>(8192);
        private readonly List<Color> _colors = new List<Color>(8192);
        private readonly List<int> _tris = new List<int>(16384);

        public PatternEditor2D(Rect viewportRect)
        {
            ViewportRect = viewportRect;
            SetupCameraAndMesh();
        }

        public void SetDoc(PatternDoc doc)
        {
            Doc = doc;
            SelectedPanel = doc != null && doc.panels.Count > 0 ? 0 : -1;
            SelectedVertex = -1;
            SelectedEdge = -1;
            _sewPendingPanel = -1;
            _sewPendingEdge = -1;
            _drawPoints.Clear();
            _dragMode = DragMode.None;
            FrameAll();
        }

        public void Dispose()
        {
            if (_meshGo != null) UnityEngine.Object.Destroy(_meshGo);
            if (_camGo != null) UnityEngine.Object.Destroy(_camGo);
        }

        public bool IsScreenPointInside(Vector2 screenPos)
        {
            if (Screen.width <= 0 || Screen.height <= 0) return false;
            float nx = screenPos.x / Screen.width;
            float ny = screenPos.y / Screen.height;
            return ViewportRect.Contains(new Vector2(nx, ny));
        }

        public void FrameAll()
        {
            if (Doc == null || Doc.panels.Count == 0)
            {
                _pan = Vector2.zero;
                _orthoSize = 0.72f;
                UpdateCamera();
                return;
            }

            float2 bMin = new float2(float.MaxValue, float.MaxValue);
            float2 bMax = new float2(float.MinValue, float.MinValue);
            for (int p = 0; p < Doc.panels.Count; p++)
            {
                var panel = Doc.panels[p];
                for (int i = 0; i < panel.contour.Count; i++)
                {
                    float2 pt = panel.contour[i].pos + panel.canvasPos;
                    bMin = math.min(bMin, pt);
                    bMax = math.max(bMax, pt);
                }
            }

            float2 center = 0.5f * (bMin + bMax);
            float2 size = bMax - bMin;
            _pan = new Vector2(center.x, center.y);
            float aspect = math.max(0.4f, (Screen.width * ViewportRect.width) / math.max(1f, Screen.height * ViewportRect.height));
            float halfH = math.max(0.35f, size.y * 0.65f);
            float halfW = math.max(0.35f, (size.x * 0.65f) / aspect);
            _orthoSize = math.max(halfH, halfW);
            UpdateCamera();
        }

        private void SetupCameraAndMesh()
        {
            _camGo = new GameObject("Pattern2DCamera");
            _cam = _camGo.AddComponent<Camera>();
            _cam.orthographic = true;
            _cam.rect = ViewportRect;
            _cam.depth = 2f;
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = new Color(0.14f, 0.15f, 0.18f, 1f);
            _cam.nearClipPlane = 0.1f;
            _cam.farClipPlane = 20f;

            _meshGo = new GameObject("Pattern2DCanvasMesh");
            _meshGo.transform.position = new Vector3(WorldOffsetX, 0f, 0f);
            var mf = _meshGo.AddComponent<MeshFilter>();
            var mr = _meshGo.AddComponent<MeshRenderer>();

            _mesh = new Mesh
            {
                name = "Pattern2DCanvas",
                indexFormat = IndexFormat.UInt32
            };
            _mesh.MarkDynamic();
            mf.sharedMesh = _mesh;

            var shader = Shader.Find("ClothCore/Pattern2DUnlit")
                         ?? Shader.Find("Sprites/Default")
                         ?? Shader.Find("Unlit/Color");
            mr.sharedMaterial = new Material(shader);
            UpdateCamera();
        }

        private void UpdateCamera()
        {
            if (_cam == null) return;
            _cam.orthographicSize = _orthoSize;
            _cam.transform.position = new Vector3(WorldOffsetX + _pan.x, _pan.y, -5f);
            _cam.transform.rotation = Quaternion.identity;
        }

        private Vector2 ScreenToCanvas(Vector2 screenPos)
        {
            Vector3 w = _cam.ScreenToWorldPoint(new Vector3(screenPos.x, screenPos.y, 5f));
            return new Vector2(w.x - WorldOffsetX, w.y);
        }

        public void Tick(bool blockInput)
        {
            if (Doc == null) return;
            if (!blockInput) HandleInput();
            RebuildCanvasMesh();
        }

        private void HandleInput()
        {
            var mouse = Mouse.current;
            var kb = Keyboard.current;
            if (mouse == null) return;

            Vector2 mPos = mouse.position.ReadValue();
            bool inside = IsScreenPointInside(mPos);
            Vector2 cPos = ScreenToCanvas(mPos);

            // Pan (sağ veya orta tık)
            if (inside && (mouse.rightButton.wasPressedThisFrame || mouse.middleButton.wasPressedThisFrame))
            {
                if (ActiveTool == PatternTool.Draw && _drawPoints.Count >= 3 && mouse.rightButton.wasPressedThisFrame)
                {
                    FinishDrawPanel();
                    return;
                }
                _dragMode = DragMode.Pan;
                _dragStartScreen = mPos;
                _dragStartItemPos = _pan;
            }
            if (_dragMode == DragMode.Pan)
            {
                if (mouse.rightButton.isPressed || mouse.middleButton.isPressed)
                {
                    Vector2 prevW = ScreenToCanvas(_dragStartScreen);
                    Vector2 curW = ScreenToCanvas(mPos);
                    _pan = _dragStartItemPos - (curW - prevW);
                    UpdateCamera();
                }
                else
                {
                    _dragMode = DragMode.None;
                }
                return;
            }

            // Zoom (fare tekerleği)
            if (inside)
            {
                float scroll = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scroll) > 0.01f)
                {
                    Vector2 before = ScreenToCanvas(mPos);
                    _orthoSize = Mathf.Clamp(_orthoSize * (scroll > 0 ? 0.90f : 1.11f), 0.12f, 2.5f);
                    UpdateCamera();
                    Vector2 after = ScreenToCanvas(mPos);
                    _pan += before - after;
                    UpdateCamera();
                }
            }

            // Klavye kısayolları
            if (kb != null)
            {
                if (kb.deleteKey.wasPressedThisFrame || kb.backspaceKey.wasPressedThisFrame)
                {
                    if (ActiveTool == PatternTool.Edit && SelectedPanel >= 0 && SelectedVertex >= 0)
                        DeleteSelectedVertex();
                }
                if (kb.escapeKey.wasPressedThisFrame)
                {
                    _drawPoints.Clear();
                    _sewPendingPanel = -1;
                    _sewPendingEdge = -1;
                }
                if (kb.enterKey.wasPressedThisFrame && ActiveTool == PatternTool.Draw && _drawPoints.Count >= 3)
                {
                    FinishDrawPanel();
                }
                if (kb.fKey.wasPressedThisFrame && SelectedPanel >= 0 && SelectedEdge >= 0)
                {
                    ToggleSelectedEdgeSeamFlip();
                }
            }

            if (!inside && _dragMode == DragMode.None) return;

            float pickRadius = _orthoSize * 0.032f;

            // Araçlara göre sol tık
            if (ActiveTool == PatternTool.Draw)
            {
                if (mouse.leftButton.wasPressedThisFrame)
                {
                    // İlk noktaya yakın tıklandıysa paneli kapat
                    if (_drawPoints.Count >= 3 && math.distance((float2)cPos, _drawPoints[0]) < pickRadius * 1.4f)
                    {
                        FinishDrawPanel();
                    }
                    else
                    {
                        _drawPoints.Add(new float2(cPos.x, cPos.y));
                    }
                }
                return;
            }

            if (ActiveTool == PatternTool.Sew)
            {
                if (mouse.leftButton.wasPressedThisFrame)
                {
                    if (HitTestEdge(cPos, pickRadius * 1.3f, out int pIdx, out int eIdx, out _))
                    {
                        if (_sewPendingPanel < 0)
                        {
                            _sewPendingPanel = pIdx;
                            _sewPendingEdge = eIdx;
                            SelectedPanel = pIdx;
                            SelectedEdge = eIdx;
                        }
                        else if (_sewPendingPanel == pIdx && _sewPendingEdge == eIdx)
                        {
                            _sewPendingPanel = -1;
                            _sewPendingEdge = -1;
                        }
                        else
                        {
                            ToggleOrAddSeam(_sewPendingPanel, _sewPendingEdge, pIdx, eIdx);
                            _sewPendingPanel = -1;
                            _sewPendingEdge = -1;
                            CommitChange();
                        }
                    }
                }
                return;
            }

            // Edit modu
            if (mouse.leftButton.wasPressedThisFrame)
            {
                _dirtyDuringDrag = false;

                // 1) Önce seçili köşenin Bezier handle'larını kontrol et
                if (SelectedPanel >= 0 && SelectedPanel < Doc.panels.Count &&
                    SelectedVertex >= 0 && SelectedVertex < Doc.panels[SelectedPanel].contour.Count)
                {
                    var panel = Doc.panels[SelectedPanel];
                    var v = panel.contour[SelectedVertex];
                    float2 vWorld = v.pos + panel.canvasPos;
                    float2 hInWorld = vWorld + v.handleIn;
                    float2 hOutWorld = vWorld + v.handleOut;

                    if (math.lengthsq(v.handleIn) > 1e-6f && math.distance((float2)cPos, hInWorld) < pickRadius)
                    {
                        _dragMode = DragMode.HandleIn;
                        _dragStartCanvas = cPos;
                        return;
                    }
                    if (math.lengthsq(v.handleOut) > 1e-6f && math.distance((float2)cPos, hOutWorld) < pickRadius)
                    {
                        _dragMode = DragMode.HandleOut;
                        _dragStartCanvas = cPos;
                        return;
                    }
                }

                // 2) Köşe noktası seç / sürükle
                if (HitTestVertex(cPos, pickRadius, out int vp, out int vi))
                {
                    SelectedPanel = vp;
                    SelectedVertex = vi;
                    SelectedEdge = -1;
                    _dragMode = DragMode.Vertex;
                    _dragStartCanvas = cPos;
                    _dragStartItemPos = Doc.panels[vp].contour[vi].pos;
                    return;
                }

                // 3) Kenar seç veya çift tıkla nokta ekle (Split Edge)
                if (HitTestEdge(cPos, pickRadius * 1.1f, out int ep, out int ei, out float et))
                {
                    float now = Time.unscaledTime;
                    bool isDoubleClick = (now - _lastClickTime) < 0.35f && _lastClickPanel == ep && _lastClickEdge == ei;
                    _lastClickTime = now;
                    _lastClickPanel = ep;
                    _lastClickEdge = ei;

                    SelectedPanel = ep;
                    SelectedEdge = ei;
                    SelectedVertex = -1;

                    if (isDoubleClick)
                    {
                        InsertVertexOnEdge(ep, ei, et);
                        CommitChange();
                    }
                    return;
                }

                // 4) Panel içi sürükle (kanvasta taşı)
                if (HitTestPanelInterior(cPos, out int pp))
                {
                    SelectedPanel = pp;
                    SelectedVertex = -1;
                    SelectedEdge = -1;
                    _dragMode = DragMode.Panel;
                    _dragStartCanvas = cPos;
                    _dragStartItemPos = Doc.panels[pp].canvasPos;
                    return;
                }

                SelectedVertex = -1;
                SelectedEdge = -1;
            }
            else if (mouse.leftButton.isPressed && _dragMode != DragMode.None)
            {
                Vector2 delta = cPos - _dragStartCanvas;
                if (delta.sqrMagnitude > 1e-7f)
                {
                    var panel = Doc.panels[SelectedPanel];
                    if (_dragMode == DragMode.Vertex && SelectedVertex >= 0)
                    {
                        var v = panel.contour[SelectedVertex];
                        v.pos = (float2)_dragStartItemPos + (float2)delta;
                        panel.contour[SelectedVertex] = v;
                        _dirtyDuringDrag = true;
                    }
                    else if (_dragMode == DragMode.HandleIn && SelectedVertex >= 0)
                    {
                        var v = panel.contour[SelectedVertex];
                        v.handleIn = (float2)cPos - (v.pos + panel.canvasPos);
                        panel.contour[SelectedVertex] = v;
                        _dirtyDuringDrag = true;
                    }
                    else if (_dragMode == DragMode.HandleOut && SelectedVertex >= 0)
                    {
                        var v = panel.contour[SelectedVertex];
                        v.handleOut = (float2)cPos - (v.pos + panel.canvasPos);
                        panel.contour[SelectedVertex] = v;
                        _dirtyDuringDrag = true;
                    }
                    else if (_dragMode == DragMode.Panel)
                    {
                        panel.canvasPos = (float2)_dragStartItemPos + (float2)delta;
                    }
                }
            }
            else if (mouse.leftButton.wasReleasedThisFrame && _dragMode != DragMode.None)
            {
                bool shouldCommit = _dirtyDuringDrag;
                _dragMode = DragMode.None;
                _dirtyDuringDrag = false;
                if (shouldCommit && AutoLiveDrape)
                    CommitChange();
            }
        }

        // --- Panel & Kalıp İşlemleri ---

        public void AddRectanglePanel(ArrangementSide side)
        {
            if (Doc == null) return;
            var p = new PatternPanel
            {
                id = $"Panel_{Doc.panels.Count + 1}",
                side = side,
                canvasPos = new float2(side == ArrangementSide.Front ? -0.32f : 0.32f, -0.25f),
                arrangeYBottom = 0.88f,
                arrangeRadius = 0.21f,
                arrangeWrapFraction = 0.85f
            };
            p.contour.Add(new PatternVertex(-0.20f, 0.00f));
            p.contour.Add(new PatternVertex(0.20f, 0.00f));
            p.contour.Add(new PatternVertex(0.20f, 0.48f));
            p.contour.Add(new PatternVertex(-0.20f, 0.48f));

            Doc.panels.Add(p);
            SelectedPanel = Doc.panels.Count - 1;
            SelectedVertex = -1;
            SelectedEdge = -1;
            CommitChange();
        }

        public void DuplicateSelectedAsOppositeSide()
        {
            if (Doc == null || SelectedPanel < 0 || SelectedPanel >= Doc.panels.Count) return;
            var src = Doc.panels[SelectedPanel];
            var copy = new PatternPanel
            {
                id = src.id + (src.side == ArrangementSide.Front ? "_Back" : "_Front"),
                side = src.side == ArrangementSide.Front ? ArrangementSide.Back : ArrangementSide.Front,
                layer = src.layer,
                canvasPos = src.canvasPos + new float2(0.55f, 0f),
                arrangeYBottom = src.arrangeYBottom,
                arrangeRadius = src.arrangeRadius,
                arrangeWrapFraction = src.arrangeWrapFraction
            };
            for (int i = 0; i < src.contour.Count; i++)
                copy.contour.Add(src.contour[i]);
            foreach (var kv in src.edgeShrinkRatios)
                copy.edgeShrinkRatios[kv.Key] = kv.Value;

            Doc.panels.Add(copy);
            SelectedPanel = Doc.panels.Count - 1;
            SelectedVertex = -1;
            SelectedEdge = -1;
            CommitChange();
        }

        public void DeleteSelectedPanel()
        {
            if (Doc == null || SelectedPanel < 0 || SelectedPanel >= Doc.panels.Count) return;
            int removed = SelectedPanel;
            Doc.panels.RemoveAt(removed);

            for (int i = Doc.seams.Count - 1; i >= 0; i--)
            {
                var s = Doc.seams[i];
                if (s.panelA == removed || s.panelB == removed)
                {
                    Doc.seams.RemoveAt(i);
                }
                else
                {
                    if (s.panelA > removed) s.panelA--;
                    if (s.panelB > removed) s.panelB--;
                    Doc.seams[i] = s;
                }
            }

            SelectedPanel = Doc.panels.Count > 0 ? math.min(removed, Doc.panels.Count - 1) : -1;
            SelectedVertex = -1;
            SelectedEdge = -1;
            CommitChange();
        }

        public void ToggleCurveOnSelectedVertex()
        {
            if (Doc == null || SelectedPanel < 0 || SelectedVertex < 0) return;
            var panel = Doc.panels[SelectedPanel];
            int n = panel.contour.Count;
            var v = panel.contour[SelectedVertex];

            if (math.lengthsq(v.handleIn) > 1e-6f || math.lengthsq(v.handleOut) > 1e-6f)
            {
                v.handleIn = float2.zero;
                v.handleOut = float2.zero;
            }
            else
            {
                float2 prev = panel.contour[(SelectedVertex - 1 + n) % n].pos;
                float2 next = panel.contour[(SelectedVertex + 1) % n].pos;
                float2 tangent = math.normalizesafe(next - prev, new float2(1, 0));
                float lenIn = math.distance(v.pos, prev) * 0.28f;
                float lenOut = math.distance(v.pos, next) * 0.28f;
                v.handleIn = -tangent * lenIn;
                v.handleOut = tangent * lenOut;
            }
            panel.contour[SelectedVertex] = v;
            CommitChange();
        }

        public void ToggleSelectedEdgeSeamFlip()
        {
            if (Doc == null || SelectedPanel < 0 || SelectedEdge < 0) return;
            for (int i = 0; i < Doc.seams.Count; i++)
            {
                var s = Doc.seams[i];
                if ((s.panelA == SelectedPanel && s.edgeA == SelectedEdge) ||
                    (s.panelB == SelectedPanel && s.edgeB == SelectedEdge))
                {
                    s.flip = !s.flip;
                    Doc.seams[i] = s;
                    CommitChange();
                    return;
                }
            }
        }

        public void CommitChange()
        {
            OnPatternCommitted?.Invoke();
        }

        private void FinishDrawPanel()
        {
            if (_drawPoints.Count < 3) return;
            float2 minPt = new float2(float.MaxValue, float.MaxValue);
            float2 maxPt = new float2(float.MinValue, float.MinValue);
            for (int i = 0; i < _drawPoints.Count; i++)
            {
                minPt = math.min(minPt, _drawPoints[i]);
                maxPt = math.max(maxPt, _drawPoints[i]);
            }
            float2 origin = new float2(0.5f * (minPt.x + maxPt.x), minPt.y);

            var panel = new PatternPanel
            {
                id = $"Custom_{Doc.panels.Count + 1}",
                side = DrawSide,
                canvasPos = origin,
                arrangeYBottom = 0.88f,
                arrangeRadius = 0.21f,
                arrangeWrapFraction = 0.85f
            };
            for (int i = 0; i < _drawPoints.Count; i++)
                panel.contour.Add(new PatternVertex(_drawPoints[i].x - origin.x, _drawPoints[i].y - origin.y));

            panel.EnsureCCW();
            Doc.panels.Add(panel);
            _drawPoints.Clear();
            SelectedPanel = Doc.panels.Count - 1;
            SelectedVertex = -1;
            SelectedEdge = -1;
            ActiveTool = PatternTool.Edit;
            CommitChange();
        }

        private void InsertVertexOnEdge(int pIdx, int eIdx, float t)
        {
            var panel = Doc.panels[pIdx];
            float2 pt = PatternDoc.EvalBezierEdge(panel.contour, eIdx, t);
            panel.contour.Insert(eIdx + 1, new PatternVertex(pt.x, pt.y));

            // Dikiş kenar indekslerini kaydır
            for (int i = 0; i < Doc.seams.Count; i++)
            {
                var s = Doc.seams[i];
                if (s.panelA == pIdx && s.edgeA > eIdx) s.edgeA++;
                if (s.panelB == pIdx && s.edgeB > eIdx) s.edgeB++;
                Doc.seams[i] = s;
            }

            SelectedVertex = eIdx + 1;
            SelectedEdge = -1;
        }

        private void DeleteSelectedVertex()
        {
            var panel = Doc.panels[SelectedPanel];
            if (panel.contour.Count <= 3) return;
            int removed = SelectedVertex;
            panel.contour.RemoveAt(removed);

            for (int i = Doc.seams.Count - 1; i >= 0; i--)
            {
                var s = Doc.seams[i];
                bool hitA = s.panelA == SelectedPanel && (s.edgeA == removed || s.edgeA >= panel.contour.Count);
                bool hitB = s.panelB == SelectedPanel && (s.edgeB == removed || s.edgeB >= panel.contour.Count);
                if (hitA || hitB)
                {
                    Doc.seams.RemoveAt(i);
                }
                else
                {
                    if (s.panelA == SelectedPanel && s.edgeA > removed) s.edgeA--;
                    if (s.panelB == SelectedPanel && s.edgeB > removed) s.edgeB--;
                    Doc.seams[i] = s;
                }
            }
            SelectedVertex = -1;
            CommitChange();
        }

        private void ToggleOrAddSeam(int pA, int eA, int pB, int eB)
        {
            for (int i = 0; i < Doc.seams.Count; i++)
            {
                var s = Doc.seams[i];
                bool same = (s.panelA == pA && s.edgeA == eA && s.panelB == pB && s.edgeB == eB) ||
                            (s.panelA == pB && s.edgeA == eB && s.panelB == pA && s.edgeB == eA);
                if (same)
                {
                    Doc.seams.RemoveAt(i);
                    return;
                }
            }
            Doc.seams.Add(new PatternSeam(pA, eA, pB, eB, flip: true));
        }

        // --- Hit Testing ---

        private bool HitTestVertex(Vector2 cPos, float radius, out int panelIdx, out int vertIdx)
        {
            float best = radius * radius;
            panelIdx = -1;
            vertIdx = -1;
            for (int p = 0; p < Doc.panels.Count; p++)
            {
                var panel = Doc.panels[p];
                for (int i = 0; i < panel.contour.Count; i++)
                {
                    float2 pt = panel.contour[i].pos + panel.canvasPos;
                    float dSq = math.lengthsq((float2)cPos - pt);
                    if (dSq < best)
                    {
                        best = dSq;
                        panelIdx = p;
                        vertIdx = i;
                    }
                }
            }
            return panelIdx >= 0;
        }

        private bool HitTestEdge(Vector2 cPos, float radius, out int panelIdx, out int edgeIdx, out float bestT)
        {
            float best = radius * radius;
            panelIdx = -1;
            edgeIdx = -1;
            bestT = 0.5f;
            const int samples = 12;

            for (int p = 0; p < Doc.panels.Count; p++)
            {
                var panel = Doc.panels[p];
                int n = panel.contour.Count;
                for (int e = 0; e < n; e++)
                {
                    float2 prev = PatternDoc.EvalBezierEdge(panel.contour, e, 0f) + panel.canvasPos;
                    for (int k = 1; k <= samples; k++)
                    {
                        float t1 = (float)k / samples;
                        float2 cur = PatternDoc.EvalBezierEdge(panel.contour, e, t1) + panel.canvasPos;
                        float2 ab = cur - prev;
                        float denom = math.dot(ab, ab);
                        float segT = denom > 1e-10f ? math.saturate(math.dot((float2)cPos - prev, ab) / denom) : 0f;
                        float dSq = math.lengthsq((float2)cPos - (prev + ab * segT));
                        if (dSq < best)
                        {
                            best = dSq;
                            panelIdx = p;
                            edgeIdx = e;
                            bestT = math.lerp((float)(k - 1) / samples, t1, segT);
                        }
                        prev = cur;
                    }
                }
            }
            return panelIdx >= 0;
        }

        private bool HitTestPanelInterior(Vector2 cPos, out int panelIdx)
        {
            for (int p = Doc.panels.Count - 1; p >= 0; p--)
            {
                var panel = Doc.panels[p];
                int n = panel.contour.Count;
                if (n < 3) continue;
                bool inside = false;
                for (int i = 0, j = n - 1; i < n; j = i++)
                {
                    float2 a = panel.contour[i].pos + panel.canvasPos;
                    float2 b = panel.contour[j].pos + panel.canvasPos;
                    if (((a.y > cPos.y) != (b.y > cPos.y)) &&
                        (cPos.x < (b.x - a.x) * (cPos.y - a.y) / (b.y - a.y + 1e-12f) + a.x))
                        inside = !inside;
                }
                if (inside)
                {
                    panelIdx = p;
                    return true;
                }
            }
            panelIdx = -1;
            return false;
        }

        // --- GPU 2D Mesh Çizimi ---

        private void RebuildCanvasMesh()
        {
            _verts.Clear();
            _colors.Clear();
            _tris.Clear();

            float px = _orthoSize * 0.0045f; // Ekran-ölçekli çizgi kalınlığı

            // 1) Ölçü ızgarası (10 cm ince, 50 cm kalın)
            DrawGrid(px);

            // 2) Panel dolguları ve kenarları
            var polyPts = new List<float2>(128);
            for (int p = 0; p < Doc.panels.Count; p++)
            {
                var panel = Doc.panels[p];
                int n = panel.contour.Count;
                if (n < 3) continue;

                polyPts.Clear();
                for (int e = 0; e < n; e++)
                {
                    for (int k = 0; k < 8; k++)
                        polyPts.Add(PatternDoc.EvalBezierEdge(panel.contour, e, k / 8f) + panel.canvasPos);
                }

                bool isSelPanel = (p == SelectedPanel);
                Color fillCol = panel.side == ArrangementSide.Front
                    ? (isSelPanel ? new Color(0.85f, 0.28f, 0.36f, 0.34f) : new Color(0.75f, 0.24f, 0.32f, 0.20f))
                    : (isSelPanel ? new Color(0.28f, 0.56f, 0.88f, 0.34f) : new Color(0.24f, 0.46f, 0.78f, 0.20f));

                EmitFilledPolygon(polyPts, fillCol);

                // Kenar çizgileri
                for (int e = 0; e < n; e++)
                {
                    Color edgeCol = isSelPanel ? new Color(0.92f, 0.94f, 0.98f, 0.92f) : new Color(0.68f, 0.72f, 0.78f, 0.80f);
                    float thick = px * 1.4f;

                    // Büzgülü kenar turuncu
                    if (math.abs(panel.GetEdgeShrink(e) - 1f) > 0.01f)
                    {
                        edgeCol = new Color(1f, 0.58f, 0.16f, 1f);
                        thick = px * 2.2f;
                    }

                    // Dikişli kenar eşleşen renk
                    int seamIdx = FindSeamIndex(p, e);
                    if (seamIdx >= 0)
                    {
                        edgeCol = SeamPalette[seamIdx % SeamPalette.Length];
                        thick = px * 2.6f;
                    }

                    // Seçili veya Sew bekleyen kenar vurgusu
                    if ((p == SelectedPanel && e == SelectedEdge) || (p == _sewPendingPanel && e == _sewPendingEdge))
                    {
                        edgeCol = Color.yellow;
                        thick = px * 3.4f;
                    }

                    float2 prev = PatternDoc.EvalBezierEdge(panel.contour, e, 0f) + panel.canvasPos;
                    for (int k = 1; k <= 12; k++)
                    {
                        float2 cur = PatternDoc.EvalBezierEdge(panel.contour, e, k / 12f) + panel.canvasPos;
                        EmitLine(prev, cur, thick, edgeCol);
                        prev = cur;
                    }
                }

                // Köşe noktaları
                for (int i = 0; i < n; i++)
                {
                    float2 pt = panel.contour[i].pos + panel.canvasPos;
                    bool isSelVert = isSelPanel && i == SelectedVertex;
                    float sz = isSelVert ? px * 4.5f : px * 3.0f;
                    Color vc = isSelVert ? Color.yellow : Color.white;
                    EmitQuad(pt, sz, vc);

                    if (isSelVert)
                    {
                        var v = panel.contour[i];
                        if (math.lengthsq(v.handleIn) > 1e-6f)
                        {
                            float2 hi = pt + v.handleIn;
                            EmitLine(pt, hi, px * 1.1f, new Color(0.35f, 0.85f, 1f, 0.9f));
                            EmitQuad(hi, px * 3.0f, new Color(0.35f, 0.85f, 1f, 1f));
                        }
                        if (math.lengthsq(v.handleOut) > 1e-6f)
                        {
                            float2 ho = pt + v.handleOut;
                            EmitLine(pt, ho, px * 1.1f, new Color(0.35f, 0.85f, 1f, 0.9f));
                            EmitQuad(ho, px * 3.0f, new Color(0.35f, 0.85f, 1f, 1f));
                        }
                    }
                }
            }

            // 3) Dikiş bağlantı çizgileri (iki dikili kenarın orta noktaları arası)
            for (int s = 0; s < Doc.seams.Count; s++)
            {
                var seam = Doc.seams[s];
                if (seam.panelA >= Doc.panels.Count || seam.panelB >= Doc.panels.Count) continue;
                var pA = Doc.panels[seam.panelA];
                var pB = Doc.panels[seam.panelB];
                if (seam.edgeA >= pA.contour.Count || seam.edgeB >= pB.contour.Count) continue;

                float2 midA = PatternDoc.EvalBezierEdge(pA.contour, seam.edgeA, 0.5f) + pA.canvasPos;
                float2 midB = PatternDoc.EvalBezierEdge(pB.contour, seam.edgeB, 0.5f) + pB.canvasPos;
                Color sc = SeamPalette[s % SeamPalette.Length];
                sc.a = 0.42f;
                EmitLine(midA, midB, px * 1.0f, sc);
            }

            // 4) Draw modu önizleme
            if (ActiveTool == PatternTool.Draw && _drawPoints.Count > 0)
            {
                Color dc = new Color(0.4f, 0.95f, 0.6f, 1f);
                for (int i = 0; i < _drawPoints.Count; i++)
                {
                    EmitQuad(_drawPoints[i], px * 3.6f, i == 0 ? Color.yellow : dc);
                    if (i > 0) EmitLine(_drawPoints[i - 1], _drawPoints[i], px * 2.0f, dc);
                }
                if (Mouse.current != null && IsScreenPointInside(Mouse.current.position.ReadValue()))
                {
                    float2 cur = ScreenToCanvas(Mouse.current.position.ReadValue());
                    EmitLine(_drawPoints[_drawPoints.Count - 1], cur, px * 1.4f, new Color(0.4f, 0.95f, 0.6f, 0.6f));
                }
            }

            _mesh.Clear();
            _mesh.SetVertices(_verts);
            _mesh.SetColors(_colors);
            _mesh.SetTriangles(_tris, 0);
            _mesh.RecalculateBounds();
        }

        private int FindSeamIndex(int panelIdx, int edgeIdx)
        {
            for (int i = 0; i < Doc.seams.Count; i++)
            {
                var s = Doc.seams[i];
                if ((s.panelA == panelIdx && s.edgeA == edgeIdx) ||
                    (s.panelB == panelIdx && s.edgeB == edgeIdx))
                    return i;
            }
            return -1;
        }

        private void DrawGrid(float px)
        {
            float aspect = math.max(0.4f, (Screen.width * ViewportRect.width) / math.max(1f, Screen.height * ViewportRect.height));
            float halfH = _orthoSize * 1.1f;
            float halfW = halfH * aspect;
            float x0 = math.floor((_pan.x - halfW) * 10f) * 0.1f;
            float x1 = math.ceil((_pan.x + halfW) * 10f) * 0.1f;
            float y0 = math.floor((_pan.y - halfH) * 10f) * 0.1f;
            float y1 = math.ceil((_pan.y + halfH) * 10f) * 0.1f;

            Color minor = new Color(1f, 1f, 1f, 0.055f);
            Color major = new Color(1f, 1f, 1f, 0.14f);

            for (float x = x0; x <= x1 + 0.001f; x += 0.1f)
            {
                bool isMajor = math.abs(math.round(x * 2f) - x * 2f) < 0.02f;
                EmitLine(new float2(x, y0), new float2(x, y1), isMajor ? px * 1.0f : px * 0.6f, isMajor ? major : minor);
            }
            for (float y = y0; y <= y1 + 0.001f; y += 0.1f)
            {
                bool isMajor = math.abs(math.round(y * 2f) - y * 2f) < 0.02f;
                EmitLine(new float2(x0, y), new float2(x1, y), isMajor ? px * 1.0f : px * 0.6f, isMajor ? major : minor);
            }
        }

        private void EmitLine(float2 a, float2 b, float halfWidth, Color col)
        {
            float2 d = b - a;
            float len = math.length(d);
            if (len < 1e-6f) return;
            float2 n = new float2(-d.y, d.x) * (halfWidth / len);

            int baseIdx = _verts.Count;
            _verts.Add(new Vector3(a.x - n.x, a.y - n.y, 0f));
            _verts.Add(new Vector3(a.x + n.x, a.y + n.y, 0f));
            _verts.Add(new Vector3(b.x + n.x, b.y + n.y, 0f));
            _verts.Add(new Vector3(b.x - n.x, b.y - n.y, 0f));
            for (int i = 0; i < 4; i++) _colors.Add(col);

            _tris.Add(baseIdx); _tris.Add(baseIdx + 1); _tris.Add(baseIdx + 2);
            _tris.Add(baseIdx); _tris.Add(baseIdx + 2); _tris.Add(baseIdx + 3);
        }

        private void EmitQuad(float2 center, float halfSize, Color col)
        {
            int baseIdx = _verts.Count;
            _verts.Add(new Vector3(center.x - halfSize, center.y - halfSize, 0f));
            _verts.Add(new Vector3(center.x + halfSize, center.y - halfSize, 0f));
            _verts.Add(new Vector3(center.x + halfSize, center.y + halfSize, 0f));
            _verts.Add(new Vector3(center.x - halfSize, center.y + halfSize, 0f));
            for (int i = 0; i < 4; i++) _colors.Add(col);

            _tris.Add(baseIdx); _tris.Add(baseIdx + 1); _tris.Add(baseIdx + 2);
            _tris.Add(baseIdx); _tris.Add(baseIdx + 2); _tris.Add(baseIdx + 3);
        }

        /// <summary>
        /// Basit ear-clipping ile konkav 2D panel dolgusu (sadece görsel önizleme).
        /// </summary>
        private void EmitFilledPolygon(List<float2> pts, Color col)
        {
            int n = pts.Count;
            if (n < 3) return;
            int baseIdx = _verts.Count;
            for (int i = 0; i < n; i++)
            {
                _verts.Add(new Vector3(pts[i].x, pts[i].y, 0f));
                _colors.Add(col);
            }

            var idx = new List<int>(n);
            for (int i = 0; i < n; i++) idx.Add(i);

            int guard = n * 4;
            while (idx.Count > 3 && guard-- > 0)
            {
                bool clipped = false;
                for (int i = 0; i < idx.Count; i++)
                {
                    int iPrev = idx[(i - 1 + idx.Count) % idx.Count];
                    int iCur = idx[i];
                    int iNext = idx[(i + 1) % idx.Count];

                    float2 a = pts[iPrev];
                    float2 b = pts[iCur];
                    float2 c = pts[iNext];
                    float cross = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
                    if (cross <= 1e-7f) continue;

                    bool anyInside = false;
                    for (int k = 0; k < idx.Count; k++)
                    {
                        int ik = idx[k];
                        if (ik == iPrev || ik == iCur || ik == iNext) continue;
                        if (PointInTri(pts[ik], a, b, c)) { anyInside = true; break; }
                    }
                    if (anyInside) continue;

                    _tris.Add(baseIdx + iPrev);
                    _tris.Add(baseIdx + iCur);
                    _tris.Add(baseIdx + iNext);
                    idx.RemoveAt(i);
                    clipped = true;
                    break;
                }
                if (!clipped) break;
            }

            if (idx.Count == 3)
            {
                _tris.Add(baseIdx + idx[0]);
                _tris.Add(baseIdx + idx[1]);
                _tris.Add(baseIdx + idx[2]);
            }
        }

        private static bool PointInTri(float2 p, float2 a, float2 b, float2 c)
        {
            float d1 = (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);
            float d2 = (p.x - c.x) * (b.y - c.y) - (b.x - c.x) * (p.y - c.y);
            float d3 = (p.x - a.x) * (c.y - a.y) - (c.x - a.x) * (p.y - a.y);
            bool hasNeg = (d1 < 0f) || (d2 < 0f) || (d3 < 0f);
            bool hasPos = (d1 > 0f) || (d2 > 0f) || (d3 > 0f);
            return !(hasNeg && hasPos);
        }
    }
}

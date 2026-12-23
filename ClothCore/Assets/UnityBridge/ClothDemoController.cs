using System.Diagnostics;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using ClothCore.Collision;
using ClothCore.Data;
using ClothCore.Meshing;
using ClothCore.Solver;

namespace ClothCore.UnityBridge
{
    /// <summary>
    /// M0 Drape Demo kontrolcüsü.
    /// Sahnedeki herhangi bir GameObject'e eklendiğinde mankeni, SDF'i, kumaş simülasyonunu
    /// ve test kontrollerini (Tişört / Büzgülü Etek + İpek / Denim / Tül) otomatik kurar.
    /// </summary>
    public class ClothDemoController : MonoBehaviour
    {
        [Header("Initial Setup")]
        [SerializeField] private GarmentPreset garmentPreset = GarmentPreset.TShirt;
        [SerializeField] private FabricPreset fabricPreset = FabricPreset.Silk;
        [SerializeField, Range(4, 16)] private int substeps = 10;
        [SerializeField] private bool showSeamGizmos = false;

        private const float SplitRatio = 0.54f;

        private AvatarSdf _sdf;
        private PatternDoc _doc;
        private PatternEditor2D _editor2D;
        private ClothSimState _sim;
        private FabricProfile _fabric;
        private Mesh _clothMesh;
        private Material _clothMaterial;
        private GameObject _mannequinGo;
        private GameObject _clothGo;

        // Zero-copy mesh vertex buffer (Position + Normal + UV0)
        [StructLayout(LayoutKind.Sequential)]
        private struct MeshVertex
        {
            public float3 pos;
            public float3 normal;
            public float2 uv;
        }
        private NativeArray<MeshVertex> _vertexBuffer;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureDemoExists()
        {
            if (FindFirstObjectByType<ClothDemoController>() == null)
            {
                var go = new GameObject("ClothDemoController");
                go.AddComponent<ClothDemoController>();
            }
        }

        private int _frameSinceReset;
        private float _smoothedFps = 60f;
        private float _lastSolverMs;
        private readonly Stopwatch _sw = new Stopwatch();

        // Basit kamera orbit & kumaş çekme
        private float _camYaw = 18f;
        private float _camPitch = 10f;
        private float _camDist = 2.45f;
        private readonly Vector3 _camTarget = new Vector3(0f, 0.98f, 0f);
        private int _grabVertex = -1;
        private float _grabDepth;

        // Sol kenarda birleşik stüdyo paneli (hem 3D hem 2D araçları)
        private Rect _hudRect = new Rect(10, 10, 248, 520);
        private Vector2 _hudScroll;

        private void Start()
        {
            Application.targetFrameRate = 60;
            SetupLightingAndCamera();
            BuildMannequin();

            _editor2D = new PatternEditor2D(new Rect(SplitRatio, 0f, 1f - SplitRatio, 1f));
            _editor2D.OnPatternCommitted += RebuildMeshFromCurrentDoc;

            LoadPreset(garmentPreset, fabricPreset);
        }

        private void OnDestroy()
        {
            if (_editor2D != null) _editor2D.Dispose();
            if (_sim.IsCreated) _sim.Dispose();
            if (_sdf.IsCreated) _sdf.Dispose();
            if (_vertexBuffer.IsCreated) _vertexBuffer.Dispose();
        }

        private void SetupLightingAndCamera()
        {
            var cam = Camera.main;
            if (cam == null)
            {
                var camGo = new GameObject("Main Camera");
                cam = camGo.AddComponent<Camera>();
                camGo.tag = "MainCamera";
            }
            // Sol yarı 3D viewport
            cam.orthographic = false;
            cam.fieldOfView = 38f;
            cam.rect = new Rect(0f, 0f, SplitRatio, 1f);
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.11f, 0.12f, 0.15f, 1f);
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 50f;
            UpdateCameraTransform();

            if (FindFirstObjectByType<Light>() == null)
            {
                var lightGo = new GameObject("Studio Directional Light");
                var l = lightGo.AddComponent<Light>();
                l.type = LightType.Directional;
                l.intensity = 1.2f;
                lightGo.transform.rotation = Quaternion.Euler(42f, -30f, 0f);
            }
        }

        private void BuildMannequin()
        {
            // 64x112x44 voxel (~315k voxel, ~15ms bake, ~1.2 MB)
            _sdf = AvatarSdf.BakeProceduralMannequin(new int3(64, 112, 44));
            var mesh = ProceduralMannequinMesh.BuildFromSdf(_sdf);

            _mannequinGo = new GameObject("Mannequin");
            var mf = _mannequinGo.AddComponent<MeshFilter>();
            var mr = _mannequinGo.AddComponent<MeshRenderer>();
            mf.sharedMesh = mesh;

            var studioShader = Shader.Find("ClothCore/ClothDoubleSided")
                               ?? Shader.Find("Universal Render Pipeline/Lit")
                               ?? Shader.Find("Standard");
            var mat = new Material(studioShader);
            var col = new Color(0.76f, 0.72f, 0.68f, 1f);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", col);
            else mat.color = col;
            if (mat.HasProperty("_Sheen")) mat.SetFloat("_Sheen", 0.12f);
            if (mat.HasProperty("_GridStrength")) mat.SetFloat("_GridStrength", 0f);
            mr.sharedMaterial = mat;
        }

        private void LoadPreset(GarmentPreset garment, FabricPreset fabric)
        {
            garmentPreset = garment;
            fabricPreset = fabric;
            _fabric = FabricProfile.FromPreset(fabric);
            _doc = PatternDoc.CreatePreset(garment);
            _editor2D?.SetDoc(_doc);
            RebuildMeshFromCurrentDoc();
        }

        private void RebuildMeshFromCurrentDoc()
        {
            if (_sim.IsCreated) _sim.Dispose();
            if (_vertexBuffer.IsCreated) _vertexBuffer.Dispose();

            _frameSinceReset = 0;
            _grabVertex = -1;

            if (_clothGo == null)
            {
                _clothGo = new GameObject("ClothGarment");
                _clothGo.AddComponent<MeshFilter>();
                var mr = _clothGo.AddComponent<MeshRenderer>();
                var clothShader = Shader.Find("ClothCore/ClothDoubleSided")
                                  ?? Shader.Find("Universal Render Pipeline/Lit");
                _clothMaterial = new Material(clothShader);
                mr.sharedMaterial = _clothMaterial;
            }

            ApplyFabricMaterial();

            if (_doc == null || _doc.panels.Count == 0)
            {
                if (_clothMesh != null) _clothMesh.Clear();
                return;
            }

            _sim = PatternMesher.Build(_doc, _fabric);
            if (_sim.VertexCount == 0 || _sim.TriangleCount == 0)
            {
                if (_clothMesh != null) _clothMesh.Clear();
                return;
            }

            _clothMesh = new Mesh
            {
                name = _doc.name,
                indexFormat = IndexFormat.UInt32
            };
            _clothMesh.MarkDynamic();

            int vCount = _sim.VertexCount;
            _vertexBuffer = new NativeArray<MeshVertex>(vCount, Allocator.Persistent);

            var layout = new[]
            {
                new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
                new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2)
            };
            _clothMesh.SetVertexBufferParams(vCount, layout);

            int triCount = _sim.TriangleCount;
            var indices = new NativeArray<int>(triCount * 3, Allocator.Temp);
            for (int t = 0; t < triCount; t++)
            {
                int3 tri = _sim.triangles[t];
                indices[t * 3] = tri.x;
                indices[t * 3 + 1] = tri.y;
                indices[t * 3 + 2] = tri.z;
            }
            _clothMesh.SetIndexBufferParams(triCount * 3, IndexFormat.UInt32);
            _clothMesh.SetIndexBufferData(indices, 0, 0, triCount * 3);
            _clothMesh.subMeshCount = 1;
            _clothMesh.SetSubMesh(0, new SubMeshDescriptor(0, triCount * 3, MeshTopology.Triangles));
            indices.Dispose();

            _clothMesh.bounds = new Bounds(new Vector3(0f, 1.0f, 0f), new Vector3(2f, 2.2f, 2f));
            _clothGo.GetComponent<MeshFilter>().sharedMesh = _clothMesh;

            UploadMeshData();
        }

        private void ApplyFabricMaterial()
        {
            if (_clothMaterial == null) return;
            var c = _fabric.baseColor;
            var col = new Color(c.x, c.y, c.z, c.w);
            if (_clothMaterial.HasProperty("_BaseColor")) _clothMaterial.SetColor("_BaseColor", col);
            else _clothMaterial.color = col;
            if (_clothMaterial.HasProperty("_Sheen")) _clothMaterial.SetFloat("_Sheen", _fabric.sheen);
        }

        private void Update()
        {
            float hudH = Mathf.Clamp(Screen.height - 20f, 240f, 640f);
            _hudRect = new Rect(10f, 10f, 248f, hudH);

            bool pointerOverHud = IsPointerOverHud();
            Handle3DInput(pointerOverHud);
            _editor2D?.Tick(pointerOverHud);

            float instFps = Time.unscaledDeltaTime > 1e-5f ? (1f / Time.unscaledDeltaTime) : 60f;
            _smoothedFps = Mathf.Lerp(_smoothedFps, instFps, 0.08f);

            if (!_sim.IsCreated || _sim.VertexCount == 0) return;

            // İlk 45 frame'de dikişleri ve büzgüyü yumuşakça sık (kumaş avatara sakin sarılır)
            float ramp = math.saturate(_frameSinceReset / 45f);
            float seamCompliance = math.lerp(0.01f, 1e-7f, ramp * ramp);
            float seamMaxStep = math.lerp(0.010f, 0.035f, ramp);
            float activeFriction = math.lerp(_fabric.friction * 0.35f, _fabric.friction, ramp);

            float3 grabWorldTarget = float3.zero;
            if (_grabVertex >= 0 && Camera.main != null && Mouse.current != null)
            {
                Vector2 mPos = Mouse.current.position.ReadValue();
                Ray ray = Camera.main.ScreenPointToRay(mPos);
                Vector3 pt = ray.GetPoint(_grabDepth);
                grabWorldTarget = new float3(pt.x, pt.y, pt.z);
            }

            _sw.Restart();

            var solverJob = new XpbdSolverJob
            {
                pos = _sim.pos,
                prevPos = _sim.prevPos,
                vel = _sim.vel,
                invMass = _sim.invMass,
                triangles = _sim.triangles,
                stretch = _sim.stretch,
                bend = _sim.bend,
                seams = _sim.seams,
                sdf = _sdf,
                dt = 1f / 60f,
                substeps = substeps,
                gravity = new float3(0f, -9.81f, 0f),
                stretchCompliance = _fabric.stretchCompliance,
                bendCompliance = _fabric.bendCompliance,
                seamCompliance = seamCompliance,
                seamMaxStep = seamMaxStep,
                shrinkRamp = ramp,
                airDrag = _fabric.airDrag,
                damping = _fabric.damping,
                friction = activeFriction,
                thickness = _fabric.thickness,
                grabVertex = _grabVertex,
                grabTarget = grabWorldTarget,
                grabRadius = 0.075f
            };

            var normalJob = new NormalRecalcJob
            {
                pos = _sim.pos,
                triangles = _sim.triangles,
                seams = _sim.seams,
                normals = _sim.normals
            };

            JobHandle h1 = solverJob.Schedule();
            JobHandle h2 = normalJob.Schedule(h1);
            h2.Complete();

            _sw.Stop();
            _lastSolverMs = (float)_sw.Elapsed.TotalMilliseconds;
            _frameSinceReset++;

            UploadMeshData();
        }

        private bool IsPointerOverHud()
        {
            if (Mouse.current == null) return false;
            Vector2 mPos = Mouse.current.position.ReadValue();
            // OnGUI Y ekseni üstten aşağıdır
            Vector2 guiPos = new Vector2(mPos.x, Screen.height - mPos.y);
            return _hudRect.Contains(guiPos);
        }

        private void UploadMeshData()
        {
            if (!_sim.IsCreated || !_vertexBuffer.IsCreated || _clothMesh == null) return;
            int vCount = _sim.VertexCount;
            for (int i = 0; i < vCount; i++)
            {
                _vertexBuffer[i] = new MeshVertex
                {
                    pos = _sim.pos[i],
                    normal = _sim.normals[i],
                    uv = _sim.uv[i]
                };
            }
            _clothMesh.SetVertexBufferData(
                _vertexBuffer, 0, 0, vCount, 0,
                MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
        }

        private void Handle3DInput(bool overHud)
        {
            var mouse = Mouse.current;
            if (mouse == null || Camera.main == null) return;

            Vector2 mPos = mouse.position.ReadValue();
            bool inLeft3D = mPos.x < Screen.width * SplitRatio;

            // Sağ tık: 3D kamera orbit (yalnız sol yarıda)
            if (inLeft3D && mouse.rightButton.isPressed)
            {
                Vector2 delta = mouse.delta.ReadValue();
                _camYaw += delta.x * 0.35f;
                _camPitch = Mathf.Clamp(_camPitch - delta.y * 0.25f, -30f, 60f);
                UpdateCameraTransform();
            }

            // Tekerlek: 3D zoom (yalnız sol yarıda)
            if (inLeft3D)
            {
                float scroll = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scroll) > 0.01f)
                {
                    _camDist = Mathf.Clamp(_camDist - scroll * 0.0015f, 0.8f, 4.0f);
                    UpdateCameraTransform();
                }
            }

            // Sol tık: kumaştan en yakın vertex'i tutup çek
            if (mouse.leftButton.wasPressedThisFrame && inLeft3D && !overHud && _sim.IsCreated && _sim.VertexCount > 0)
            {
                Ray ray = Camera.main.ScreenPointToRay(mPos);
                float3 ro = ray.origin;
                float3 rd = math.normalize((float3)ray.direction);
                float bestDistSq = 0.045f * 0.045f;
                int bestIdx = -1;
                float bestDepth = 0f;

                for (int i = 0; i < _sim.VertexCount; i++)
                {
                    float3 p = _sim.pos[i];
                    float t = math.dot(p - ro, rd);
                    if (t <= 0f) continue;
                    float3 closest = ro + rd * t;
                    float dSq = math.lengthsq(p - closest);
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestIdx = i;
                        bestDepth = t;
                    }
                }
                _grabVertex = bestIdx;
                _grabDepth = bestDepth;
            }
            else if (mouse.leftButton.wasReleasedThisFrame)
            {
                _grabVertex = -1;
            }
        }

        private void UpdateCameraTransform()
        {
            var cam = Camera.main;
            if (cam == null) return;
            Quaternion rot = Quaternion.Euler(_camPitch, _camYaw, 0f);
            cam.transform.position = _camTarget + rot * new Vector3(0f, 0f, -_camDist);
            cam.transform.LookAt(_camTarget);
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(_hudRect, GUI.skin.box);
            _hudScroll = GUILayout.BeginScrollView(_hudScroll);

            GUILayout.Label("<b>ClothCore — 3D Drape</b>");
            GUILayout.Label($"FPS: {_smoothedFps:0.0} | Solver: {_lastSolverMs:0.00} ms");
            GUILayout.Label($"Verts: {_sim.VertexCount} | Tris: {_sim.TriangleCount} | Seams: {(_doc != null ? _doc.seams.Count : 0)}");

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(garmentPreset == GarmentPreset.Blank ? "[Blank]" : "Blank"))
                LoadPreset(GarmentPreset.Blank, fabricPreset);
            if (GUILayout.Button(garmentPreset == GarmentPreset.TShirt ? "[Top]" : "Top"))
                LoadPreset(GarmentPreset.TShirt, fabricPreset);
            if (GUILayout.Button(garmentPreset == GarmentPreset.GatheredSkirt ? "[Skirt]" : "Skirt"))
                LoadPreset(GarmentPreset.GatheredSkirt, fabricPreset);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(fabricPreset == FabricPreset.Silk ? "[Silk]" : "Silk"))
                SwitchFabric(FabricPreset.Silk);
            if (GUILayout.Button(fabricPreset == FabricPreset.Denim ? "[Denim]" : "Denim"))
                SwitchFabric(FabricPreset.Denim);
            if (GUILayout.Button(fabricPreset == FabricPreset.Tulle ? "[Tulle]" : "Tulle"))
                SwitchFabric(FabricPreset.Tulle);
            GUILayout.EndHorizontal();

            if (GUILayout.Button("Re-Drape Now"))
                RebuildMeshFromCurrentDoc();

            GUILayout.Space(8);
            GUILayout.Label("<b>2D Pattern Studio</b>");

            if (_editor2D != null && _doc != null)
            {
                // Araç seçimi
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(_editor2D.ActiveTool == PatternTool.Edit ? "[Edit]" : "Edit"))
                    _editor2D.ActiveTool = PatternTool.Edit;
                if (GUILayout.Button(_editor2D.ActiveTool == PatternTool.Draw ? "[Draw]" : "Draw"))
                    _editor2D.ActiveTool = PatternTool.Draw;
                if (GUILayout.Button(_editor2D.ActiveTool == PatternTool.Sew ? "[Sew]" : "Sew"))
                    _editor2D.ActiveTool = PatternTool.Sew;
                if (GUILayout.Button("Fit"))
                    _editor2D.FrameAll();
                GUILayout.EndHorizontal();

                // Hızlı panel ekleme
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("+ Front Rect"))
                    _editor2D.AddRectanglePanel(ArrangementSide.Front);
                if (GUILayout.Button("+ Back Rect"))
                    _editor2D.AddRectanglePanel(ArrangementSide.Back);
                GUILayout.EndHorizontal();

                if (_editor2D.ActiveTool == PatternTool.Draw)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("Side:", GUILayout.Width(36));
                    if (GUILayout.Button(_editor2D.DrawSide == ArrangementSide.Front ? "[Front]" : "Front"))
                        _editor2D.DrawSide = ArrangementSide.Front;
                    if (GUILayout.Button(_editor2D.DrawSide == ArrangementSide.Back ? "[Back]" : "Back"))
                        _editor2D.DrawSide = ArrangementSide.Back;
                    GUILayout.EndHorizontal();
                    GUILayout.Label("<size=10>Click points on 2D canvas; click 1st pt or RMB/Enter to close.</size>");
                }
                else if (_editor2D.ActiveTool == PatternTool.Sew)
                {
                    GUILayout.Label("<size=10>Click Edge A then Edge B to sew (repeat to unsew).</size>");
                }

                // Seçili panel özellikleri
                if (_editor2D.SelectedPanel >= 0 && _editor2D.SelectedPanel < _doc.panels.Count)
                {
                    var panel = _doc.panels[_editor2D.SelectedPanel];
                    GUILayout.Space(4);
                    GUILayout.Label($"<b>Panel:</b> {panel.id} ({panel.side})");

                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button(panel.side == ArrangementSide.Front ? "-> Back" : "-> Front"))
                    {
                        panel.side = panel.side == ArrangementSide.Front ? ArrangementSide.Back : ArrangementSide.Front;
                        _editor2D.CommitChange();
                    }
                    if (GUILayout.Button("Mirror"))
                        _editor2D.DuplicateSelectedAsOppositeSide();
                    if (GUILayout.Button("Del"))
                        _editor2D.DeleteSelectedPanel();
                    GUILayout.EndHorizontal();

                    GUILayout.BeginHorizontal();
                    GUILayout.Label($"Y: {panel.arrangeYBottom:0.00}", GUILayout.Width(52));
                    float newY = GUILayout.HorizontalSlider(panel.arrangeYBottom, 0.25f, 1.35f);
                    if (Mathf.Abs(newY - panel.arrangeYBottom) > 0.005f)
                    {
                        panel.arrangeYBottom = newY;
                        _editor2D.CommitChange();
                    }
                    GUILayout.EndHorizontal();

                    GUILayout.BeginHorizontal();
                    GUILayout.Label($"R: {panel.arrangeRadius:0.00}", GUILayout.Width(52));
                    float newR = GUILayout.HorizontalSlider(panel.arrangeRadius, 0.13f, 0.35f);
                    if (Mathf.Abs(newR - panel.arrangeRadius) > 0.003f)
                    {
                        panel.arrangeRadius = newR;
                        _editor2D.CommitChange();
                    }
                    GUILayout.EndHorizontal();

                    if (_editor2D.SelectedVertex >= 0)
                    {
                        if (GUILayout.Button("Toggle Bezier Curve"))
                            _editor2D.ToggleCurveOnSelectedVertex();
                    }

                    if (_editor2D.SelectedEdge >= 0)
                    {
                        float curShrink = panel.GetEdgeShrink(_editor2D.SelectedEdge);
                        GUILayout.BeginHorizontal();
                        GUILayout.Label($"Gather: {curShrink:0.00}x", GUILayout.Width(76));
                        float nextShrink = GUILayout.HorizontalSlider(curShrink, 0.40f, 1.25f);
                        if (Mathf.Abs(nextShrink - curShrink) > 0.01f)
                        {
                            panel.SetEdgeShrink(_editor2D.SelectedEdge, nextShrink);
                            _editor2D.CommitChange();
                        }
                        GUILayout.EndHorizontal();

                        if (GUILayout.Button("Flip Seam Direction (F)"))
                            _editor2D.ToggleSelectedEdgeSeamFlip();
                    }
                }
            }

            GUILayout.Space(4);
            GUILayout.Label("<size=10>3D: LMB Pull | RMB Orbit | Wheel Zoom\n2D: Dbl-Click Edge Add Pt | Del Remove | RMB Pan</size>");
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void SwitchFabric(FabricPreset preset)
        {
            fabricPreset = preset;
            _fabric = FabricProfile.FromPreset(preset);
            ApplyFabricMaterial();
        }

        private void OnDrawGizmos()
        {
            if (!showSeamGizmos || !_sim.IsCreated) return;
            Gizmos.color = Color.yellow;
            for (int i = 0; i < _sim.seams.Length; i++)
            {
                var s = _sim.seams[i];
                Gizmos.DrawLine(_sim.pos[s.i], _sim.pos[s.j]);
            }
        }
    }
}

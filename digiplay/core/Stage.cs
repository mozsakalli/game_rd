using System;
using System.Collections.Generic;

namespace Digiplay;

// Dinamik sahne: Stage.SceneLayer altina takilip cikarilan standart dugum.
public class Scene : Node
{
    public Scene()
    {
        Name = GetType().Name;
    }
}

public enum CameraMode { PixelOrtho, FitPerspective }

// Sabit Stage: uygulama boyunca kalici kok.
// Katmanlar: SceneLayer (0) < DialogLayer (1000) < OverlayLayer (2000).
// Mevcut Camera + RenderQueue + CommandBuffer instanced pipeline'ini dogrudan kullanir.
public sealed class Stage
{
    public static Stage Current { get; private set; }

    public readonly Node Root;
#if !DE_AOT
    // Yalniz Studio/host araclari (F1 highlight + hata seridi): oyunun Root agacina girmez, AOT'de 0 byte.
    public readonly Node HostOverlay;
#endif

    public readonly Camera Camera = new();
    public readonly Camera OverlayCamera = new();
    public readonly CommandBuffer Commands = new();
    public readonly PointerInput Pointer;
    public readonly TweenPool Tweens = new();
    internal readonly LayoutSystem Layout = new();

    public float DesignWidth { get; private set; }
    public float DesignHeight { get; private set; }
    public float ViewportWidth { get; private set; }
    public float ViewportHeight { get; private set; }

    // Studio host destegi: oyun icin aspect-korumali viewport rect + host overlay icin ayri 1:1 PixelOrtho kamera.
    public bool SeparateOverlayCamera;
    public float OverlayWidth { get; private set; }
    public float OverlayHeight { get; private set; }
    public bool HasGameViewport;
    public int GameViewportX, GameViewportY, GameViewportW, GameViewportH;
    public float GameRectX, GameRectY, GameRectW, GameRectH;

    public CameraMode Projection { get; private set; } = CameraMode.PixelOrtho;
    public float CameraFov { get; private set; } = 60f;
    public float CameraDistance { get; private set; }
    float _rawWidth, _rawHeight;
    float _camNear = 10f, _camFar = 20000f;

    public Node CurrentScene { get; private set; }
    public int FrameCount { get; private set; }

    readonly List<Node> _readyQueue = new();
    readonly List<Node> _destroyQueue = new();
    readonly List<Node> _walkScratch = new();
    readonly List<Node> _drawList = new();

    public Stage(float designWidth = 1280f, float designHeight = 720f)
    {
        DesignWidth = designWidth;
        DesignHeight = designHeight;
        _rawWidth = designWidth;
        _rawHeight = designHeight;
        ViewportWidth = designWidth;
        ViewportHeight = designHeight;

        Camera.BackgroundColor = new Color(27, 31, 42, 255);
        Camera.SetPixelOrtho(designWidth, designHeight);

        Root = new Node { Name = "Stage", Width = designWidth, Height = designHeight };
        Root.AttachToStage(this);
#if !DE_AOT
        HostOverlay = new Node { Name = "HostOverlay", SortingOrder = 10000, Width = designWidth, Height = designHeight };
        HostOverlay.AttachToStage(this);
#endif

        Pointer = new PointerInput(this);
        Current = this;
    }

    public void UsePixelOrtho()
    {
        Projection = CameraMode.PixelOrtho;
        ApplyProjection();
    }

    // game_rd FitPerspectiveProjection karsiligi: referans cozunurlugu z=0 duzlemine
    // otomatik mesafe (z = -d) ile sigdirir; 3D kart flip/rotasyon gercek perspektifle cizilir.
    public void UseFitPerspective(float refWidth, float refHeight, float fovYDeg = 60f, float near = 10f, float far = 20000f)
    {
        if (refWidth > 0f) DesignWidth = refWidth;
        if (refHeight > 0f) DesignHeight = refHeight;
        CameraFov = fovYDeg > 1f && fovYDeg < 179f ? fovYDeg : 60f;
        _camNear = near > 0.01f ? near : 10f;
        _camFar = far > _camNear ? far : 20000f;
        Projection = CameraMode.FitPerspective;
        ApplyProjection();
    }

    public void Resize(float viewportWidth, float viewportHeight)
    {
        if (viewportWidth <= 0f || viewportHeight <= 0f)
            return;
        _rawWidth = viewportWidth;
        _rawHeight = viewportHeight;
        ApplyProjection();
    }

    void ApplyProjection()
    {
        float vw = _rawWidth > 0f ? _rawWidth : DesignWidth;
        float vh = _rawHeight > 0f ? _rawHeight : DesignHeight;

        if (Projection == CameraMode.FitPerspective)
        {
            float aspect = vh > 0f ? vw / vh : 16f / 9f;
            float needH = MathF.Max(DesignHeight, DesignWidth / aspect);
            float d = needH / (2f * MathF.Tan(CameraFov * (MathF.PI / 360f)));
            float worldW = needH * aspect;
            float worldH = needH;
            CameraDistance = d;
            ViewportWidth = worldW;
            ViewportHeight = worldH;
            Camera.SetPerspective(CameraFov, aspect, _camNear, _camFar, worldW * 0.5f, worldH * 0.5f, -d);
        }
        else
        {
            CameraDistance = 0f;
            ViewportWidth = vw;
            ViewportHeight = vh;
            Camera.SetPixelOrtho(vw, vh);
        }

        var sz = new Vec2(ViewportWidth, ViewportHeight);
        Root.Size = sz;
        if (CurrentScene != null && CurrentScene is not LayoutBox)
            CurrentScene.Size = sz;
    }

    public void SetOverlayOrtho(float logicalW, float logicalH)
    {
        if (logicalW <= 0f || logicalH <= 0f) return;
        SeparateOverlayCamera = true;
        OverlayWidth = logicalW;
        OverlayHeight = logicalH;
        OverlayCamera.SetPixelOrtho(logicalW, logicalH);
#if !DE_AOT
        HostOverlay.Size = new Vec2(logicalW, logicalH);
#endif
    }

    public void SetGameViewport(int px, int py, int pw, int ph, float lx, float ly, float lw, float lh)
    {
        HasGameViewport = pw > 0 && ph > 0;
        GameViewportX = px; GameViewportY = py; GameViewportW = pw; GameViewportH = ph;
        GameRectX = lx; GameRectY = ly; GameRectW = lw; GameRectH = lh;
    }

    // Aktif sahne/ekran degisimi: yalniz eski CurrentScene degisir; Root'a ayrica eklenen dugumlere dokunulmaz.
    public void Goto(Node next)
    {
        if (CurrentScene != null)
        {
            var old = CurrentScene;
            CurrentScene = null;
            old.DestroyImmediate();
        }
        CurrentScene = next;
        Time.sceneTime = 0f;
        if (next != null)
        {
            if (next is not LayoutBox)
                next.Size = new Vec2(ViewportWidth, ViewportHeight);
            Root.AddChild(next);
            FlushReady();
        }
    }

    internal void EnqueueReady(Node node) => _readyQueue.Add(node);
    internal void EnqueueDestroy(Node node) => _destroyQueue.Add(node);

    public void FlushReady()
    {
        int safety = 0;
        while (_readyQueue.Count > 0 && safety++ < 32)
        {
            int count = _readyQueue.Count;
            for (int i = 0; i < count; i++)
                _readyQueue[i].EnsureReady();
            _readyQueue.RemoveRange(0, count);
        }
    }

    void FlushDestroys()
    {
        if (_destroyQueue.Count == 0)
            return;
        for (int i = 0; i < _destroyQueue.Count; i++)
            _destroyQueue[i].DestroyImmediate();
        _destroyQueue.Clear();
    }

    public void Tick(float dt)
    {
        FrameCount++;
        Time.deltaTime = dt;
        Time.time += dt;
        Time.sceneTime += dt;
        Time.frameCount++;
        FlushReady();

        _walkScratch.Clear();
        CollectActive(Root, _walkScratch);
        TickPhase(_walkScratch, dt, late: false);

        FlushReady();

        Tweens.Tick(dt);

        _walkScratch.Clear();
        CollectActive(Root, _walkScratch);
        TickPhase(_walkScratch, dt, late: true);

        FlushDestroys();
        Layout.AfterUpdate();
        RemoteModule.TickAll(dt);
    }

    static void TickPhase(List<Node> list, float dt, bool late)
    {
        for (int i = 0; i < list.Count; i++)
        {
            var n = list[i];
            if (n._destroyed || n._faulted || !n._entered)
                continue;
            try
            {
                if (late) n.OnLateUpdate(dt);
                else n.OnUpdate(dt);
            }
            catch (Exception ex)
            {
                FaultGuard.RecordFault(n, late ? "OnLateUpdate" : "OnUpdate", ex);
            }
        }
    }

    static void CollectActive(Node node, List<Node> outList)
    {
        if (node == null || node._destroyed || !node.Visible)
            return;
        outList.Add(node);
        int c = node.ChildCount;
        for (int i = 0; i < c; i++)
            CollectActive(node.ChildAt(i), outList);
    }

    // Cizim ve pointer hit-test icin ortak hiyerarsi yuruyusu (cizim = tiklama).
    public IReadOnlyList<Node> ResolveDrawList()
    {
        _drawList.Clear();
        int paint = 0;
        CollectDraw(Root, 1f, 0, ref paint);
        return _drawList;
    }

    void CollectDraw(Node node, float parentAlpha, int parentOrder, ref int paint)
    {
        if (node == null || node._destroyed || !node.Visible || node._faulted)
            return;
        float ea = parentAlpha * node.Alpha;
        int eo = node.SortingSpace == SortingSpace.Absolute ? node.SortingOrder : parentOrder + node.SortingOrder;
        node._effectiveAlpha = ea;
        node._effectiveOrder = eo;
        node._paintOrder = paint++;
        _drawList.Add(node);

        int c = node.ChildCount;
        for (int i = 0; i < c; i++)
            CollectDraw(node.ChildAt(i), ea, eo, ref paint);
    }

    // Mevcut RenderQueue + Camera + CommandBuffer instanced pipeline'i ile render.
    public void Render(int framebufferWidth, int framebufferHeight)
    {
        Resources.Tick();
        Layout.AfterUpdate();
        var list = ResolveDrawList();

        var gq = Camera.Queue;
        gq.Begin();
        for (int i = 0; i < list.Count; i++)
        {
            var n = list[i];
            if (n._destroyed || n._faulted || n._effectiveAlpha <= 0f)
                continue;
            gq.GroupAlpha = n._effectiveAlpha;
            try { n.Encode(gq); }
            catch (Exception ex) { FaultGuard.RecordFault(n, "Encode", ex); }
        }
        gq.GroupAlpha = 1f;

#if !DE_AOT
        bool drawHostOverlay = SeparateOverlayCamera && Camera.Target == null && HostOverlay.Visible && HostOverlay.ChildCount > 0;
        var oq = drawHostOverlay ? OverlayCamera.Queue : null;
        if (oq != null)
        {
            oq.Begin();
            _walkScratch.Clear();
            int ovPaint = 0;
            CollectDrawInto(HostOverlay, 1f, 0, ref ovPaint, _walkScratch);
            for (int i = 0; i < _walkScratch.Count; i++)
            {
                var n = _walkScratch[i];
                if (n._destroyed || n._faulted || n._effectiveAlpha <= 0f) continue;
                oq.GroupAlpha = n._effectiveAlpha;
                try { n.Encode(oq); }
                catch (Exception ex) { FaultGuard.RecordFault(n, "Encode", ex); }
            }
            oq.GroupAlpha = 1f;
        }
#endif

        Commands.Begin();
        float r = Camera.BackgroundColor.r / 255f;
        float g = Camera.BackgroundColor.g / 255f;
        float b = Camera.BackgroundColor.b / 255f;
        float a = Camera.BackgroundColor.a / 255f;

        if (Camera.Target != null)
            Commands.BeginPassOffscreen(Camera.ClearColor, r, g, b, a, Camera.ClearDepth, 1f,
                Camera.Target.ColorAttachmentView, Camera.Target.DepthAttachmentView);
        else
            Commands.BeginPass(Camera.ClearColor, r, g, b, a, Camera.ClearDepth, 1f,
                framebufferWidth, framebufferHeight, 1, Camera.Framebuffer);

        if (HasGameViewport && Camera.Target == null)
        {
            Commands.SetViewport(GameViewportX, GameViewportY, GameViewportW, GameViewportH, originTopLeft: true);
            Commands.SetScissor(GameViewportX, GameViewportY, GameViewportW, GameViewportH, originTopLeft: true);
        }
        gq.Flush(Commands, ref Camera.ViewProj);

#if !DE_AOT
        if (oq != null)
        {
            Commands.SetViewport(0, 0, framebufferWidth, framebufferHeight, originTopLeft: true);
            Commands.SetScissor(0, 0, framebufferWidth, framebufferHeight, originTopLeft: true);
            oq.Flush(Commands, ref OverlayCamera.ViewProj);
        }
#endif

        Commands.EndPass();
        Commands.Submit();
        Sokol.Commit();
    }

    static void CollectDrawInto(Node node, float parentAlpha, int parentOrder, ref int paint, List<Node> dst)
    {
        if (node == null || node._destroyed || !node.Visible || node._faulted) return;
        float ea = parentAlpha * node.Alpha;
        int eo = node.SortingSpace == SortingSpace.Absolute ? node.SortingOrder : parentOrder + node.SortingOrder;
        node._effectiveAlpha = ea;
        node._effectiveOrder = eo;
        node._paintOrder = paint++;
        dst.Add(node);
        int c = node.ChildCount;
        for (int i = 0; i < c; i++)
            CollectDrawInto(node.ChildAt(i), ea, eo, ref paint, dst);
    }
}

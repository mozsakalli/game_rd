using System;
using System.Collections.Generic;
using System.IO;
using Digiplay;
using Digiplay.Build;

namespace Digiplay.Studio;

static class SelfTests
{
    static int _passed, _failed;

    static void Check(string name, bool cond, string detail = null)
    {
        if (cond)
        {
            _passed++;
            Console.WriteLine($"  PASS  {name}");
        }
        else
        {
            _failed++;
            Console.Error.WriteLine($"  FAIL  {name}" + (detail != null ? $" — {detail}" : ""));
        }
    }

    public static bool RunAll()
    {
        _passed = 0;
        _failed = 0;
        bool prevEcho = Log.EchoToConsole;
        Log.EchoToConsole = false;
        try
        {
            TestLifecycleAndStageScene();
            TestFaultGuardAndCircuitBreaker();
            TestPointerHitTestDragAndBubble();
            TestLayoutBoxScrollAndButton();
            TestYogaCssFlexboxSpec();
            TestBoxRenderFeatures();
            TestCssHtmlComponentAndTransition();
            TestBuildPipelineTreeShakingAtlasAndMsdf();
            TestEndToEndRoslynAndHotReload();
        }
        finally
        {
            Log.EchoToConsole = prevEcho;
        }
        Console.WriteLine($"[selftest] {_passed} PASS, {_failed} FAIL");
        return _failed == 0;
    }

    // 1) Deterministik lifecycle + sabit Stage / dinamik Scene + Dialog kaliciligi
    sealed class TraceNode : Node
    {
        public readonly List<string> Events;
        public TraceNode(string name, List<string> events) { Name = name; Events = events; }
        public override void OnEnter() => Events.Add(Name + ":Enter");
        public override void OnReady() => Events.Add(Name + ":Ready");
        public override void OnUpdate(float dt) => Events.Add(Name + ":Update");
        public override void OnLateUpdate(float dt) => Events.Add(Name + ":Late");
        public override void OnExit() => Events.Add(Name + ":Exit");
    }

    static void TestLifecycleAndStageScene()
    {
        var ev = new List<string>();
        var stage = new Stage(1280, 720);

        var dialog = stage.Root.AddChild(new TraceNode("Dlg", ev));
        stage.FlushReady();
        var s1 = new Scene { Name = "S1" };
        var n1 = s1.AddChild(new TraceNode("N1", ev));
        var n2 = n1.AddChild(new TraceNode("N2", ev));

        stage.Goto(s1);
        stage.Tick(1f / 60f);

        // Sira: Dlg Enter+Ready, sonra N1 Enter -> N2 Enter -> N1 Ready -> N2 Ready -> Update -> Late
        int iN1E = ev.IndexOf("N1:Enter");
        int iN2E = ev.IndexOf("N2:Enter");
        int iN1R = ev.IndexOf("N1:Ready");
        int iN2R = ev.IndexOf("N2:Ready");
        int iN1U = ev.IndexOf("N1:Update");
        int iN1L = ev.IndexOf("N1:Late");
        Check("Lifecycle.Order", iN1E >= 0 && iN1E < iN2E && iN2E < iN1R && iN1R < iN2R && iN2R < iN1U && iN1U < iN1L,
            string.Join(",", ev));

        // Sahne degisimi: eski sahne OnExit alir, Stage.DialogLayer altindaki Dlg yikilmaz.
        var s2 = new Scene { Name = "S2" };
        stage.Goto(s2);
        Check("Stage.SceneExitAndDialogSurvives",
            ev.Contains("N1:Exit") && ev.Contains("N2:Exit") && n1.IsDestroyed && !dialog.IsDestroyed && dialog.IsEntered);

        // Frame ortasinda guvenli Destroy
        var temp = s2.AddChild(new TraceNode("Temp", ev));
        temp.Destroy();
        Check("Lifecycle.DeferredDestroy", !temp.IsDestroyed);
        stage.Tick(1f / 60f);
        Check("Lifecycle.DeferredDestroyFlushed", temp.IsDestroyed && ev.Contains("Temp:Exit"));
    }

    // 2) FaultGuard + CircuitBreaker + yapisal Log
    sealed class CrashingNode : Node
    {
        public int Attempts;
        public override void OnUpdate(float dt)
        {
            Attempts++;
            throw new InvalidOperationException("boom");
        }
    }

    sealed class HealthyNode : Node
    {
        public int Ticks;
        public override void OnUpdate(float dt) => Ticks++;
    }

    static void TestFaultGuardAndCircuitBreaker()
    {
        Log.Clear();
        FaultGuard.ResetStats();
        FaultGuard.MaxFaultsPerNode = 3;

        var stage = new Stage(1280, 720);
        var scene = new Scene { Name = "FaultScene" };
        var bad = scene.AddChild(new CrashingNode { Name = "Bad" });
        var good = scene.AddChild(new HealthyNode { Name = "Good" });
        stage.Goto(scene);

        for (int i = 0; i < 6; i++)
            stage.Tick(1f / 60f);

        Check("FaultGuard.IsolatesAfterThreshold", bad.Faulted && bad.Attempts == 3,
            $"faulted={bad.Faulted}, attempts={bad.Attempts}");
        Check("FaultGuard.SiblingKeepsRunning", good.Ticks == 6, $"ticks={good.Ticks}");

        var tail = new LogEntry[8];
        int n = Log.Tail(tail, 8);
        bool hasIsolated = false;
        for (int i = 0; i < n; i++)
            if (tail[i].Level == LogLevel.Fault && tail[i].Context.Contains("Bad::OnUpdate"))
                hasIsolated = true;
        Check("FaultGuard.StructuredLogRecorded", hasIsolated, $"tailCount={n}");
    }

    // 3) Pointer hit-test, siralama, alpha=0, BlocksRaycast, drag vs click, bubble + e.Use()
    sealed class ClickNode : Node
    {
        public int Clicks, Downs, DragStarts, Drags;
        public bool ConsumeClick;
        public Vec3 LastWorldTotal;
        public bool ThrowOnClick;

        public override void OnPointerDown(PointerEvent e) => Downs++;
        public override void OnPointerClick(PointerEvent e)
        {
            if (ThrowOnClick) throw new Exception("click-boom");
            Clicks++;
            if (ConsumeClick) e.Use();
        }
        public override void OnDragStart(PointerEvent e) => DragStarts++;
        public override void OnDrag(PointerEvent e)
        {
            Drags++;
            LastWorldTotal = e.worldTotal;
        }
    }

    static void TestPointerHitTestDragAndBubble()
    {
        var stage = new Stage(1280, 720);
        var scene = new Scene { Name = "PtrScene" };
        stage.Goto(scene);

        // Parent + Child bubble testi
        var parent = scene.AddChild(new ClickNode { Name = "Parent", X = 100, Y = 100, Width = 200, Height = 200, Interactive = true });
        var child = parent.AddChild(new ClickNode { Name = "Child", X = 20, Y = 20, Width = 80, Height = 80, Interactive = true });

        // Child'a tikla -> her ikisi de click alir (bubble)
        stage.Pointer.Down(150, 150);
        stage.Pointer.Up(150, 150);
        Check("Pointer.BubbleBothReceive", child.Clicks == 1 && parent.Clicks == 1 && stage.Pointer.LastDownTarget == child);

        // Child e.Use() ile keser -> parent almaz
        child.ConsumeClick = true;
        stage.Pointer.Down(150, 150);
        stage.Pointer.Up(150, 150);
        Check("Pointer.UseStopsBubble", child.Clicks == 2 && parent.Clicks == 1);

        // Alpha == 0 olan ust katman tiklanmaz, alttaki kazanir
        var invisibleTop = scene.AddChild(new ClickNode
        {
            Name = "Invis", X = 100, Y = 100, Width = 200, Height = 200,
            SortingOrder = 50, Alpha = 0f, Interactive = true
        });
        stage.Pointer.Down(150, 150);
        stage.Pointer.Up(150, 150);
        Check("Pointer.AlphaZeroSkipped", invisibleTop.Clicks == 0 && child.Clicks == 3);

        // SortingOrder yuksek olan kazanir + BlocksRaycast arkayi bloklar
        var blocker = scene.AddChild(new Node
        {
            Name = "Blocker", X = 100, Y = 100, Width = 200, Height = 200,
            SortingOrder = 10, BlocksRaycast = true
        });
        stage.Pointer.Down(150, 150);
        stage.Pointer.Up(150, 150);
        Check("Pointer.BlocksRaycastStopsBehind", child.Clicks == 3 && stage.Pointer.LastDownTarget == blocker);
        blocker.Destroy();
        stage.Tick(1f / 60f);

        // Buton ici hafif kaydirma (+20,+15, hala iceride): mobilde click iptal olmaz
        int prevClicks = child.Clicks;
        stage.Pointer.Down(150, 150);
        stage.Pointer.Move(170, 165);
        stage.Pointer.Up(170, 165);
        Check("Pointer.ButtonInsideStillClicks", child.Clicks == prevClicks + 1);

        // Buton disina surukleme: click iptal olur, drag olaylari calisir
        prevClicks = child.Clicks;
        child.DragStarts = 0; child.Drags = 0;
        stage.Pointer.Down(150, 150);
        stage.Pointer.Move(152, 151); // esik alti
        stage.Pointer.Move(220, 180); // disari (+70, +30)
        stage.Pointer.Up(220, 180);
        Check("Pointer.DragVsClick",
            child.DragStarts == 1 && child.Drags == 1 && child.Clicks == prevClicks
            && MathF.Abs(child.LastWorldTotal.x - 70f) < 0.1f && MathF.Abs(child.LastWorldTotal.y - 30f) < 0.1f,
            $"ds={child.DragStarts} d={child.Drags} wt={child.LastWorldTotal}");

        // Pointer handler hata atarsa sahne cokmez, jest temiz kapanir
        var faulty = scene.AddChild(new ClickNode
        {
            Name = "FaultyBtn", X = 500, Y = 100, Width = 100, Height = 100,
            Interactive = true, ThrowOnClick = true
        });
        stage.Pointer.Down(550, 150);
        stage.Pointer.Up(550, 150);
        Check("Pointer.FaultProtected", faulty.FaultCount == 1);
    }

    // 4) LayoutBox lazy-pull, flex grow, FitScreen, ScrollBox klip + hit-test, Button
    static void TestLayoutBoxScrollAndButton()
    {
        var stage = new Stage(1000, 600);
        var scene = new Scene { Name = "LayoutScene" };
        stage.Goto(scene);

        // Lazy-pull flex grow: frame beklemeden okuma aninda cozulmeli
        var row = scene.AddChild(new HBox
        {
            Name = "Row",
            BoxSizing = FlexBoxSizing.BorderBox,
            Width = 500,
            Height = 100,
            Spacing = 10,
            Padding = new Vec4(20, 10, 20, 10) // L,T,R,B -> border-box ic genislik = 460
        });
        var fixedChild = row.AddChild(new Box { Name = "Fixed", Width = 100, Height = 80 });
        var grow1 = row.AddChild(new Box { Name = "G1", Grow = 1, Height = 80 });
        var grow2 = row.AddChild(new Box { Name = "G2", Grow = 2, Height = 80 });
        // Kalan alan: 460 - 100 - 2*10 (spacing) = 340 -> G1 = 113.33, G2 = 226.67
        Check("Layout.LazyPullFlexGrow",
            MathF.Abs(fixedChild.RectWidth - 100f) < 0.1f
            && MathF.Abs(grow1.RectWidth - (340f / 3f)) < 0.2f
            && MathF.Abs(grow2.RectWidth - (680f / 3f)) < 0.2f,
            $"f={fixedChild.RectWidth:0.##} g1={grow1.RectWidth:0.##} g2={grow2.RectWidth:0.##}");

        // FitScreen + Resize
        var rootBox = scene.AddChild(new Box { Name = "Root", FitScreen = true });
        Check("Layout.FitScreenInitial", MathF.Abs(rootBox.RectWidth - 1000f) < 0.1f && MathF.Abs(rootBox.RectHeight - 600f) < 0.1f);
        stage.Resize(800, 480);
        stage.Tick(1f / 60f);
        Check("Layout.FitScreenResized", MathF.Abs(rootBox.RectWidth - 800f) < 0.1f && MathF.Abs(rootBox.RectHeight - 480f) < 0.1f,
            $"w={rootBox.RectWidth} h={rootBox.RectHeight}");

        // ScrollBox: klip disindaki oge tiklanmaz, scroll sonrasi tiklanir
        var scroll = scene.AddChild(new ScrollBox
        {
            Name = "List",
            Layout = LayoutMode.Vertical,
            Width = 200,
            Height = 100,
            Pivot = new Vec2(0, 0),
            X = 50,
            Y = 50
        });
        int btn2Clicks = 0;
        var b1 = scroll.AddChild(new Box { Name = "Item1", Width = 200, Height = 100, Shrink = 0, Interactive = true });
        var b2 = scroll.AddChild(new Box { Name = "Item2", Width = 200, Height = 100, Shrink = 0, Interactive = true });
        b2.Clicked += _ => btn2Clicks++;
        stage.Tick(1f / 60f);

        // Item2 y=150..250 -> scroll penceresi y=50..150 disinda: tiklanmamali
        stage.Pointer.Down(150, 200);
        stage.Pointer.Up(150, 200);
        Check("Layout.ScrollClipBlocksOutside", btn2Clicks == 0);

        // ScrollOffset.y = 100 -> Item2 artik y=50..150 icinde: tiklanmali
        scroll.ScrollOffset = new Vec2(0, 100);
        stage.Pointer.Down(150, 100);
        stage.Pointer.Up(150, 100);
        Check("Layout.ScrollAfterOffsetClickable", btn2Clicks == 1);

        // Button Disabled
        b2.Disabled = true;
        stage.Pointer.Down(150, 100);
        stage.Pointer.Up(150, 100);
        Check("Layout.ButtonDisabledIgnoresClick", btn2Clicks == 1);
    }

    // 4b) Dogrudan LayoutBox uzerinde kosan Yoga CSS Flexbox spec testleri
    static void TestYogaCssFlexboxSpec()
    {
        // A) % boyutlar + flex-basis + grow + max-width freeze/redistribution
        var row = new Box { Width = 400, Height = 100, FlexDir = FlexDirection.Row };
        var a = row.AddChild(new Box { Grow = 1f, BasisVal = FlexValue.Zero, MaxWidthVal = FlexValue.Px(100) });
        var b = row.AddChild(new Box { Grow = 1f, BasisVal = FlexValue.Zero });
        row.ResolveIfDirty();
        Check("Yoga.GrowMaxWidthRedistributes",
            MathF.Abs(a.RectWidth - 100f) < 0.1f && MathF.Abs(b.RectWidth - 300f) < 0.1f,
            $"a={a.RectWidth} b={b.RectWidth}");

        // B) % boyutlar + margin: auto (saga yaslama ve ortalama)
        var pctRow = new Box { Width = 400, Height = 200, FlexDir = FlexDirection.Row, AlignItems = FlexAlign.FlexStart };
        var p1 = pctRow.AddChild(new Box { WidthVal = FlexValue.Percent(25), HeightVal = FlexValue.Percent(50) });
        var p2 = pctRow.AddChild(new Box { Width = 80, Height = 40, MarginLeftVal = FlexValue.Auto });
        pctRow.ResolveIfDirty();
        float p1Left = p1.X - p1.Pivot.x * p1.RectWidth + pctRow.Pivot.x * pctRow.RectWidth;
        float p2Left = p2.X - p2.Pivot.x * p2.RectWidth + pctRow.Pivot.x * pctRow.RectWidth;
        Check("Yoga.PercentAndMarginAuto",
            MathF.Abs(p1.RectWidth - 100f) < 0.1f && MathF.Abs(p1.RectHeight - 100f) < 0.1f
            && MathF.Abs(p1Left) < 0.1f && MathF.Abs(p2Left - 320f) < 0.1f,
            $"p1=({p1.RectWidth}x{p1.RectHeight}@{p1Left}) p2Left={p2Left}");

        // C) Native row-gap / column-gap + flex-wrap + align-content + negatif margin
        var wrap = new Box
        {
            Width = 220, Height = 150,
            FlexDir = FlexDirection.Row, FlexWrap = FlexWrap.Wrap,
            ColumnGap = 20, RowGap = 10,
            AlignItems = FlexAlign.FlexStart, AlignContent = FlexAlign.FlexStart,
        };
        var w1 = wrap.AddChild(new Box { Width = 100, Height = 30 });
        var w2 = wrap.AddChild(new Box { Width = 100, Height = 30 });
        var w3 = wrap.AddChild(new Box { Width = 100, Height = 30 });
        wrap.ResolveIfDirty();
        float w1L = w1.X - w1.Pivot.x * w1.RectWidth + wrap.Pivot.x * wrap.RectWidth;
        float w2L = w2.X - w2.Pivot.x * w2.RectWidth + wrap.Pivot.x * wrap.RectWidth;
        float w3L = w3.X - w3.Pivot.x * w3.RectWidth + wrap.Pivot.x * wrap.RectWidth;
        float w3T = w3.Y - w3.Pivot.y * w3.RectHeight + wrap.Pivot.y * wrap.RectHeight;
        Check("Yoga.NativeGapAndWrap",
            MathF.Abs(w1L) < 0.1f && MathF.Abs(w2L - 120f) < 0.1f
            && MathF.Abs(w3L) < 0.1f && MathF.Abs(w3T - 40f) < 0.1f,
            $"w1L={w1L} w2L={w2L} w3=({w3L},{w3T})");

        // D) justify-content: space-evenly
        var evRow = new Box { Width = 300, Height = 50, FlexDir = FlexDirection.Row, JustifyContent = FlexJustify.SpaceEvenly };
        var e1 = evRow.AddChild(new Box { Width = 60, Height = 20 });
        var e2 = evRow.AddChild(new Box { Width = 60, Height = 20 });
        evRow.ResolveIfDirty();
        float e1L = e1.X - e1.Pivot.x * e1.RectWidth + evRow.Pivot.x * evRow.RectWidth;
        float e2L = e2.X - e2.Pivot.x * e2.RectWidth + evRow.Pivot.x * evRow.RectWidth;
        Check("Yoga.JustifySpaceEvenly",
            MathF.Abs(e1L - 60f) < 0.1f && MathF.Abs(e2L - 180f) < 0.1f,
            $"e1L={e1L} e2L={e2L}");

        // E) position: absolute (left/right stretch + bottom-right)
        var absParent = new Box { Width = 300, Height = 200, FlexDir = FlexDirection.Row };
        var absStretch = absParent.AddChild(new Box
        {
            PositionType = FlexPosition.Absolute,
            InsetLeft = FlexValue.Px(10), InsetRight = FlexValue.Px(20),
            InsetTop = FlexValue.Px(15), Height = 40,
        });
        var absBR = absParent.AddChild(new Box
        {
            PositionType = FlexPosition.Absolute,
            InsetRight = FlexValue.Px(12), InsetBottom = FlexValue.Px(8),
            Width = 50, Height = 30,
        });
        absParent.ResolveIfDirty();
        float brL = absBR.X - absBR.Pivot.x * absBR.RectWidth + absParent.Pivot.x * absParent.RectWidth;
        float brT = absBR.Y - absBR.Pivot.y * absBR.RectHeight + absParent.Pivot.y * absParent.RectHeight;
        Check("Yoga.PositionAbsoluteInsets",
            MathF.Abs(absStretch.RectWidth - 270f) < 0.1f
            && MathF.Abs(brL - 238f) < 0.1f && MathF.Abs(brT - 162f) < 0.1f,
            $"stretchW={absStretch.RectWidth} br=({brL},{brT})");

        // F) CSS order + aspect-ratio
        var ordRow = new Box { Width = 300, Height = 100, FlexDir = FlexDirection.Row, AlignItems = FlexAlign.FlexStart };
        var o1 = ordRow.AddChild(new Box { Width = 80, AspectRatio = 2f, Order = 2 });
        var o2 = ordRow.AddChild(new Box { Width = 50, Height = 30, Order = 1 });
        ordRow.ResolveIfDirty();
        float o1L = o1.X - o1.Pivot.x * o1.RectWidth + ordRow.Pivot.x * ordRow.RectWidth;
        float o2L = o2.X - o2.Pivot.x * o2.RectWidth + ordRow.Pivot.x * ordRow.RectWidth;
        Check("Yoga.OrderAndAspectRatio",
            MathF.Abs(o2L) < 0.1f && MathF.Abs(o1L - 50f) < 0.1f && MathF.Abs(o1.RectHeight - 40f) < 0.1f,
            $"o2L={o2L} o1L={o1L} o1H={o1.RectHeight}");

        // G) CSS transform: translate(-50%, -50%) + position:absolute padding-box (padding'li parent)
        var padParent = new Box { BoxSizing = FlexBoxSizing.BorderBox, Width = 400, Height = 300, Padding = new Vec4(36, 32, 36, 30) };
        var fullBg = padParent.AddChild(new Box
        {
            PositionType = FlexPosition.Absolute,
            InsetLeft = FlexValue.Px(0), InsetTop = FlexValue.Px(0),
            WidthVal = FlexValue.Percent(100), HeightVal = FlexValue.Percent(100),
        });
        var centered = padParent.AddChild(new Box
        {
            PositionType = FlexPosition.Absolute,
            InsetLeft = FlexValue.Percent(50), InsetTop = FlexValue.Percent(50),
            Width = 100, Height = 60,
            TranslateX = FlexValue.Percent(-50), TranslateY = FlexValue.Percent(-50),
        });
        padParent.ResolveIfDirty();
        Check("Yoga.AbsolutePaddingBoxAndTranslate",
            MathF.Abs(fullBg.RectWidth - 400f) < 0.1f && MathF.Abs(fullBg.RectHeight - 300f) < 0.1f
            && MathF.Abs(centered.X) < 0.1f && MathF.Abs(centered.Y) < 0.1f,
            $"bg={fullBg.RectWidth}x{fullBg.RectHeight} center=({centered.X},{centered.Y})");

        // H) CSS box-sizing: content-box (varsayilan) vs border-box + * { box-sizing: border-box; }
        var cbBox = new Box { Width = 100, Height = 22, Padding = new Vec4(4, 4, 4, 4), Border = new Vec4(2, 2, 2, 2) };
        var bbBox = new Box { BoxSizing = FlexBoxSizing.BorderBox, Width = 100, Height = 22, Padding = new Vec4(4, 4, 4, 4), Border = new Vec4(2, 2, 2, 2) };
        cbBox.ResolveIfDirty();
        bbBox.ResolveIfDirty();
        var starUi = UiCompiler.Compile("StarTest", "Demo.UI", "<div class=\"a\"></div>", "* { box-sizing: border-box; }");
        Check("Yoga.BoxSizingContentVsBorder",
            MathF.Abs(cbBox.RectWidth - 112f) < 0.1f && MathF.Abs(cbBox.RectHeight - 34f) < 0.1f
            && MathF.Abs(bbBox.RectWidth - 100f) < 0.1f && MathF.Abs(bbBox.RectHeight - 22f) < 0.1f
            && starUi.GeneratedCode.Contains("BoxSizing = FlexBoxSizing.BorderBox;"),
            $"cb={cbBox.RectWidth}x{cbBox.RectHeight} bb={bbBox.RectWidth}x{bbBox.RectHeight}");
    }

    static void TestBoxRenderFeatures()
    {
        // A) BoxStyle Resolve + BoxLook Lerp (Faz 1-3 alanlari)
        var style = new BoxStyle
        {
            normal = new BoxStyleState
            {
                look = new BoxLook
                {
                    shadowOuterOnly = false,
                    innerShadowOffset = new Vec2(0, 2),
                    lightHeightUnit = LightHeightUnit.Px,
                    shineColor = new Color(255, 255, 255, 80),
                    shineEdge = ShineEdge.Top,
                    shineHeight = 0.5f,
                    shineEndAlpha = 0f,
                    shear = 0f,
                    taper = new Vec2(0f, 0f),
                    tail = TailCorner.None,
                    tailSize = 16f,
                }
            },
            variants = new List<BoxStyleState>
            {
                new BoxStyleState
                {
                    key = BoxStyle.PressedKey,
                    overrides = BoxLookFields.Shadow | BoxLookFields.InnerShadow | BoxLookFields.Light | BoxLookFields.Shine | BoxLookFields.Shape,
                    look = new BoxLook
                    {
                        shadowOuterOnly = true,
                        innerShadowOffset = new Vec2(2, 6),
                        lightHeightUnit = LightHeightUnit.Fraction,
                        shineColor = new Color(255, 255, 255, 160),
                        shineEdge = ShineEdge.Bottom,
                        shineHeight = 0.3f,
                        shineEndAlpha = 0.2f,
                        shear = 12f,
                        taper = new Vec2(0.1f, 0f),
                        tail = TailCorner.BottomLeft,
                        tailSize = 24f,
                    }
                }
            }
        };

        style.Resolve(0, out var normalSt);
        Check("BoxStyle.DefaultFillImageTintWhite", normalSt.look.fillImageTint.a == 255);
        style.Resolve(BoxStyle.Pressed, out var pressedSt);
        Check("BoxStyle.PressedOverrides",
            pressedSt.look.shadowOuterOnly
            && pressedSt.look.innerShadowOffset.x == 2f && pressedSt.look.innerShadowOffset.y == 6f
            && pressedSt.look.lightHeightUnit == LightHeightUnit.Fraction
            && pressedSt.look.shineEdge == ShineEdge.Bottom
            && pressedSt.look.shear == 12f
            && pressedSt.look.tail == TailCorner.BottomLeft);

        var mid = BoxLook.Lerp(in normalSt.look, in pressedSt.look, 0.5f);
        Check("BoxLook.LerpMid",
            MathF.Abs(mid.innerShadowOffset.y - 4f) < 0.01f
            && MathF.Abs(mid.shineHeight - 0.4f) < 0.01f
            && MathF.Abs(mid.shear - 6f) < 0.01f
            && MathF.Abs(mid.taper.x - 0.05f) < 0.001f
            && mid.tail == TailCorner.BottomLeft);

        // B) UiPieces.BakeRegion Tail SDF parcasi (ic > 128, dis < 128)
        byte[] r8 = new byte[512 * 128];
        UiPieces.BakeRegion(r8, 512, 0, 0);
        byte tailIn = r8[(UiPieces.TailY + 80) * 512 + UiPieces.TailX + 80];
        byte tailOut = r8[(UiPieces.TailY + 8) * 512 + UiPieces.TailX + 8];
        Check("UiPieces.TailSdfBaked", tailIn > 128 && tailOut < 128, $"in={tailIn} out={tailOut}");

        // C) CSS box-shadow inset offset -> innerShadowOffset
        var sheet = CssStyleSheet.Parse(".btn { box-shadow: inset 2px 4px 8px rgba(0, 0, 0, 0.5); }");
        var probe = new Box();
        sheet.ApplyTo(probe, "btn", null);
        Check("Css.InsetShadowOffset",
            MathF.Abs(probe.InnerShadowOffset.x - 2f) < 0.01f
            && MathF.Abs(probe.InnerShadowOffset.y - 4f) < 0.01f
            && MathF.Abs(probe.InnerShadowBlur - 8f) < 0.01f);

        // D) Yeni BorderEffects bagimsiz liste + default geriye uyumluluk
        var box = new Box();
        Check("Box.DefaultsBackCompat",
            box.SpriteFillCenter
            && box.SpriteFillMethod == SpriteFillMethod.None
            && box.SpriteFillAmount == 1f
            && box.LightHeightUnit == LightHeightUnit.Px
            && !box.ShadowOuterOnly
            && box.FillImage == null
            && box.FillImageTint.a == 255);
        box.BorderEffects.Add(new PixelEffect { Body = "VEC4 fx(VEC4 c, VEC2 uv) { return c; }" });
        Check("Box.BorderEffectsIndependent", box.BorderEffects.Count == 1 && (box.Effects == null || box.Effects.Count == 0));

        // E) CSS/HTML baglama: box-shine, box-light, box-shadow outer, box-taper, box-tail, skewX, sprite-fill, pulse/stripe, border-filter, FillImage
        var cssRich = CssStyleSheet.Parse(@"
            .card {
                border-radius: 16px;
                background-image: url('./bg.png');
                background-size: contain;
                background-position: right top;
                box-shadow: outer 0px 8px 16px rgba(0, 0, 0, 0.5);
                box-shine: rgba(255, 255, 255, 0.3) 45% bottom 0.1;
                box-light: rgba(255, 255, 255, 0.4) 80% 35% 2px 4px;
                box-taper: 12% 4%;
                box-tail: bottom-left 20px;
                transform: scale(1.05) skewX(10deg);
                filter: pulse(0.3, 2.5, 0.5, 0.25);
                border-filter: stripe(0.25, 8, 1.5, 0.6);
                sprite-fill: horizontal 65% reverse;
                sprite-fill-center: false;
            }");
        var p2 = new Box();
        cssRich.ApplyTo(p2, "card", null);
        var bs2 = cssRich.ResolveBoxStyle("card", null);
        Check("Css.BoxShineLightOuterShape",
            bs2 != null
            && bs2.normal.look.shadowOuterOnly
            && bs2.normal.look.shineEdge == ShineEdge.Bottom
            && MathF.Abs(bs2.normal.look.shineHeight - 0.45f) < 0.01f
            && MathF.Abs(bs2.normal.look.shineEndAlpha - 0.1f) < 0.01f
            && bs2.normal.look.lightHeightUnit == LightHeightUnit.Fraction
            && MathF.Abs(bs2.normal.look.lightHeight - 0.35f) < 0.01f
            && MathF.Abs(bs2.normal.look.taper.x - 0.12f) < 0.001f
            && MathF.Abs(bs2.normal.look.taper.y - 0.04f) < 0.001f
            && bs2.normal.look.tail == TailCorner.BottomLeft
            && MathF.Abs(bs2.normal.look.tailSize - 20f) < 0.01f
            && MathF.Abs(bs2.normal.look.shear - 10f) < 0.01f
            && bs2.normal.fillImageMode == ImageFillMode.Contain
            && MathF.Abs(bs2.normal.look.fillImagePosition.x - 0.5f) < 0.01f
            && MathF.Abs(bs2.normal.look.fillImagePosition.y - (-0.5f)) < 0.01f);
        Check("Css.SpriteFillProps",
            p2.SpriteFillMethod == SpriteFillMethod.Horizontal
            && MathF.Abs(p2.SpriteFillAmount - 0.65f) < 0.01f
            && p2.SpriteFillFromEnd
            && !p2.SpriteFillCenter);
        var fltPulse = cssRich.ResolveFilter("card", null);
        var bfltStripe = cssRich.ResolveBorderFilter("card", null);
        Check("Css.FilterPulseAndBorderStripe",
            fltPulse != null && fltPulse.EffectKeys.Contains("shared/effects/Pulse.fx")
            && MathF.Abs(fltPulse.FxParams.y - 0.3f) < 0.01f
            && bfltStripe != null && bfltStripe.EffectKeys.Contains("shared/effects/Stripe.fx")
            && MathF.Abs(bfltStripe.FxParams.y - 8f) < 0.01f);

        // UiCompiler codegen: background-image + border-radius -> FillImage + BorderEffects
        var compiled = UiCompiler.Compile(
            "TestCard", "TestNs",
            "<div class=\"card\"></div>",
            @"
            .card {
                border-radius: 16px;
                background-image: url('./bg.png');
                border-filter: stripe(0.25, 8, 1.5, 0.6);
            }",
            sourceDirRel: "ui");
        Check("UiCompiler.BgImageToFillImageAndBorderFx",
            compiled.GeneratedCode.Contains(".normal.fillImage = LoadSprite(")
            && compiled.GeneratedCode.Contains(".BorderEffects.Add(")
            && compiled.GeneratedCode.Contains(".BorderFxParams = "));
    }

    // 5) UiCompiler (.html + .css -> *.ui.g.cs) + UiView + KeyframeAnim + UiListPool
    sealed class SampleView : UiView
    {
        public string Nick = "Mustafa";
        public bool CanPlay = true;
        public int Clicks;
        public Label TitleLbl;
        public Box PlayBtn;
        public Box ListBox;
        public UiListPool<(string Id, string Name), Label> Pool;
        string _lastTitle;

        static readonly KeyframeClip _popIn = new("popIn",
            new KeyframeStop(0f, KeyframeMask.Opacity | KeyframeMask.Scale, opacity: 0f, scaleX: 0.5f, scaleY: 0.5f),
            new KeyframeStop(1f, KeyframeMask.Opacity | KeyframeMask.Scale, opacity: 1f, scaleX: 1f, scaleY: 1f));

        protected override void BuildUi()
        {
            TitleLbl = AddChild(new Label { Name = "title", Width = 200, Height = 30 });
            PlayBtn = AddChild(new Box { Name = "play", Width = 120, Height = 40, Interactive = true });
            PlayBtn.Clicked += _ => InvokeSafe("Play", () => Clicks++);
            ListBox = AddChild(new VBox { Name = "list", Width = 200, Height = 200 });
            Pool = new UiListPool<(string Id, string Name), Label>(
                ListBox,
                x => x.Id,
                () => new Label { Width = 180, Height = 28 },
                (row, item) => row.Text = item.Name);
            AttachAnim(PlayBtn, _popIn, 0.2f, Ease.Linear);
        }

        protected override void SyncUi()
        {
            string t = "Hello " + Nick;
            if (_lastTitle != t) { _lastTitle = t; TitleLbl.Text = t; }
            PlayBtn.Disabled = !CanPlay;
        }
    }

    static void TestCssHtmlComponentAndTransition()
    {
        // A) UiCompiler kod uretimi + component kompozisyonu + @keyframes + asset uyarisi
        const string tokens = ":root { --accent: #40c676; --pad: 16px; }";
        const string css = @"
            @keyframes popIn { 0% { opacity: 0; transform: scale(0.8); } 100% { opacity: 1; transform: scale(1); } }
            .root { display: flex; flex-direction: column; width: 400px; height: 300px; padding: var(--pad); gap: 10px; z-index: 10; }
            .scroll-area { overflow-y: scroll; height: 120px; }
            .italic-txt { font-style: italic; }
            .btn { width: 120px; height: 40px; background: linear-gradient(var(--accent), #289e56); border-radius: 8px; transition: all 150ms ease-out; animation: popIn 200ms cubic-bezier(0.34, 1.56, 0.64, 1); }
            .btn:active { transform: scale(0.95); }
            .btn:disabled { opacity: 0.3; }
        ";
        const string html = @"
            <div id=""root"" class=""root"">
              <TopBar id=""header"" />
              <img src=""ui/missing.png"" />
              <span id=""title"" class=""italic-txt"" hidden=""{IsHidden}"">Hello {Nick} ({Money:number})</span>
              <div id=""scroller"" class=""scroll-area""></div>
              <div id=""cardClick"" onclick=""OnCardClick"" onmousedown=""OnCardDown""></div>
              <button id=""playBtn"" class=""btn"" onclick=""QuickPlay"" disabled=""{!CanPlay}"">PLAY</button>
            </div>
        ";
        var known = new Dictionary<string, AssetInfo>(StringComparer.OrdinalIgnoreCase);
        var res = UiCompiler.Compile("LobbyView", "Tekel.UI", html, css, tokens, null, known);
        string code = res.GeneratedCode;
        Check("UiGen.PartialClassAndIds",
            code.Contains("public partial class LobbyView : UiView")
            && code.Contains("protected TopBar Header;")
            && code.Contains("protected ScrollBox Scroller;")
            && code.Contains("protected Box CardClick;")
            && code.Contains("protected Box PlayBtn;"));
        Check("UiGen.ComponentComposition", code.Contains("new TopBar()"));
        Check("UiGen.TypedBindingAndAction",
            code.Contains("LocFormat.Apply(Money, \"number\"")
            && code.Contains("InvokeSafe(\"OnCardClick\", OnCardClick)")
            && code.Contains("InvokeSafe(\"OnCardDown\", OnCardDown)")
            && code.Contains("InvokeSafe(\"QuickPlay\", QuickPlay)")
            && code.Contains("Visible = !_v")
            && code.Contains("SortingOrder = 10;")
            && code.Contains("TextSkew = 0.22f;")
            && code.Contains("Disabled = _v"));
        Check("UiGen.KeyframesAndTransition",
            code.Contains("KeyframeClip _kf0 = new(\"popIn\"")
            && code.Contains("Ease.OutBack")
            && code.Contains("transition = 0.15f"));
        Check("UiGen.MissingAssetWarning",
            res.Warnings.Count > 0 && res.Warnings[0].Contains("ui/missing.png"));

        // B) Runtime UiView + KeyframeAnim (Slow-Mo + Replay) + UiListPool (kimlik bazli)
        KeyframePlayer.TimeScale = 1f;
        KeyframePlayer.Paused = false;
        var stage = new Stage(800, 600);
        var scene = new Scene { Name = "UiScene" };
        var view = scene.AddChild(new SampleView { FitScreen = true });
        stage.Goto(scene);

        // Ilk frame (t=0): @keyframes baslangic degeri flash olmadan uygulanir
        Check("UiView.KeyframeInitialApplied",
            MathF.Abs(view.PlayBtn.Alpha - 0f) < 0.01f && MathF.Abs(view.PlayBtn.ScaleX - 0.5f) < 0.01f,
            $"a={view.PlayBtn.Alpha} sx={view.PlayBtn.ScaleX}");

        // CSS animation-fill-mode: none (delay'de 0% uygulanmaz) vs both (delay'de 0% uygulanir)
        var fadeClip = new KeyframeClip("fade",
            new KeyframeStop(0f, KeyframeMask.Opacity, opacity: 0f),
            new KeyframeStop(1f, KeyframeMask.Opacity, opacity: 1f));
        var boxNone = new Box { Alpha = 1f };
        var boxBoth = new Box { Alpha = 1f };
        var pNone = new KeyframePlayer();
        var pBoth = new KeyframePlayer();
        pNone.Play(fadeClip, 0.2f, Ease.Linear, delay: 0.3f, fillMode: AnimFillMode.None);
        pBoth.Play(fadeClip, 0.2f, Ease.Linear, delay: 0.3f, fillMode: AnimFillMode.Both);
        pNone.Step(boxNone, 0f);
        pBoth.Step(boxBoth, 0f);
        Check("Keyframe.FillModeDelayNoneVsBoth",
            MathF.Abs(boxNone.Alpha - 1f) < 0.01f && MathF.Abs(boxBoth.Alpha) < 0.01f,
            $"none={boxNone.Alpha} both={boxBoth.Alpha}");

        // Ilk gercek kare (agir yukleme spike'i 0.1s): animasyonun basini yutmaz, t=0 ekrana cizilir
        stage.Tick(0.1f);
        Check("UiView.KeyframeFirstFrameSpikeProtected",
            MathF.Abs(view.PlayBtn.Alpha - 0f) < 0.01f, $"a={view.PlayBtn.Alpha}");

        // Sonraki normal 50 FPS karelerle 0.1 sn sonra (sure 0.2 sn, linear) -> %50 = alpha 0.5, scale 0.75
        for (int i = 0; i < 5; i++) stage.Tick(0.02f);
        Check("UiView.KeyframeMidpoint",
            MathF.Abs(view.PlayBtn.Alpha - 0.5f) < 0.02f && MathF.Abs(view.PlayBtn.ScaleX - 0.75f) < 0.02f,
            $"a={view.PlayBtn.Alpha} sx={view.PlayBtn.ScaleX}");

        // ReplayAnimations -> basa doner
        view.ReplayAnimations();
        Check("UiView.ReplayResetsAnim", MathF.Abs(view.PlayBtn.Alpha - 0f) < 0.01f);

        // Slow-Mo (0.5x): ilk kare prime + 0.1 sn tick -> 0.05 sn ilerler -> %25
        KeyframePlayer.TimeScale = 0.5f;
        stage.Tick(0.016f);
        for (int i = 0; i < 5; i++) stage.Tick(0.02f);
        KeyframePlayer.TimeScale = 1f;
        Check("UiView.SlowMoTimeScale", MathF.Abs(view.PlayBtn.Alpha - 0.25f) < 0.02f, $"a={view.PlayBtn.Alpha}");

        // UiListPool: ayni key'li satir korunur, silinen duser
        view.Pool.Sync(new[] { ("t1", "Table 1"), ("t2", "Table 2") });
        var row0 = view.Pool.RowAt(0);
        view.Pool.Sync(new[] { ("t1", "Table 1 VIP") });
        stage.Tick(0.016f);
        Check("UiView.ListPoolKeyedReuse",
            view.Pool.Count == 1 && ReferenceEquals(view.Pool.RowAt(0), row0) && row0.Text == "Table 1 VIP");
    }

    // 6) BuildPipeline: asset bagimlilik agaci (tree-shaking), akilli atlas plani, MTSDF font bake + incremental cache + Assets.g.cs
    static void TestBuildPipelineTreeShakingAtlasAndMsdf()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "dp_build_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            string src = Path.Combine(tmp, "src");
            string lobbyDir = Path.Combine(src, "features", "lobby");
            string tableDir = Path.Combine(src, "features", "table");
            Directory.CreateDirectory(Path.Combine(lobbyDir, "sprites"));
            Directory.CreateDirectory(tableDir);
            Directory.CreateDirectory(Path.Combine(src, "shared", "sprites"));
            Directory.CreateDirectory(Path.Combine(src, "shared", "fonts"));

            // 4 PNG olustur: lobby_only (64x64), shared_icon (32x32), big_bg (1024x1024), experimental_unused (64x64)
            File.WriteAllBytes(Path.Combine(lobbyDir, "sprites", "lobby_only.png"), PngWriter.Encode(new byte[64 * 64 * 4], 64, 64, false));
            File.WriteAllBytes(Path.Combine(src, "shared", "sprites", "shared_icon.png"), PngWriter.Encode(new byte[32 * 32 * 4], 32, 32, false));
            File.WriteAllBytes(Path.Combine(src, "shared", "sprites", "big_bg.png"), PngWriter.Encode(new byte[1024 * 1024 * 4], 1024, 1024, false));
            File.WriteAllBytes(Path.Combine(src, "shared", "sprites", "experimental_unused.png"), PngWriter.Encode(new byte[64 * 64 * 4], 64, 64, false));

            // 2 ekran HTML'i (goreli ./sprites/ ve ortak shared/sprites/ kullaniyor)
            File.WriteAllText(Path.Combine(lobbyDir, "Lobby.html"),
                "<div class=\"s\"><img src=\"./sprites/lobby_only.png\" /><img src=\"shared/sprites/shared_icon.png\" /><img src=\"shared/sprites/big_bg.png\" /></div>");
            File.WriteAllText(Path.Combine(tableDir, "Table.html"),
                "<div class=\"s\"><img src=\"shared/sprites/shared_icon.png\" /></div>");

            // Gercek TTF varsa (Windows sistem fontu) MTSDF bake + incremental cache test et
            string sysFont = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
            bool hasTtf = File.Exists(sysFont);
            if (hasTtf)
            {
                File.Copy(sysFont, Path.Combine(src, "shared", "fonts", "main.ttf"));
                File.WriteAllText(Path.Combine(tmp, "digiplay.json"),
                    "{ \"name\": \"Test\", \"fonts\": { \"main\": \"shared/fonts/main.ttf\" }, \"atlasMaxSingleSize\": 512 }");
            }

            var r1 = BuildPipeline.Run(tmp, releaseMode: true);
            var plan = r1.AtlasPlan;

            Check("Build.UnusedExcludedFromRelease",
                plan.ExcludedUnused.Contains("shared/sprites/experimental_unused.png") && plan.ExcludedUnused.Count == 1,
                string.Join(",", plan.ExcludedUnused));
            Check("Build.BigBgStandalone",
                plan.Standalone.Contains("shared/sprites/big_bg.png"),
                string.Join(",", plan.Standalone));
            Check("Build.SmartAtlasCommonAndScreen",
                plan.Groups.TryGetValue("common", out var common) && common.Contains("shared/sprites/shared_icon.png")
                && plan.Groups.TryGetValue("lobby", out var lob) && lob.Contains("features/lobby/sprites/lobby_only.png"));

            string genCs = File.ReadAllText(r1.GeneratedAssetsCsPath);
            Check("Build.AssetsGCsGenerated",
                genCs.Contains("Features_Lobby_Sprites_LobbyOnly") && genCs.Contains("Shared_Sprites_SharedIcon"));

            if (hasTtf)
            {
                Check("Build.MsdfFontBaked", r1.BakedFonts == 1 && r1.CachedFonts == 0,
                    $"baked={r1.BakedFonts} cached={r1.CachedFonts}");

                // 2. calisma: degisiklik yok -> cache'ten atlanmali (BakedFonts == 0, CachedFonts == 1)
                var r2 = BuildPipeline.Run(tmp, releaseMode: true);
                Check("Build.MsdfFontIncrementalCache", r2.BakedFonts == 0 && r2.CachedFonts == 1,
                    $"baked={r2.BakedFonts} cached={r2.CachedFonts}");

                // Codec ile geri okuma dogrulamasi
                var fontBytes = File.ReadAllBytes(Path.Combine(tmp, "library", "artifacts", "shared", "fonts", "main.ttf.font"));
                var tableBytes = File.ReadAllBytes(Path.Combine(tmp, "library", "artifacts", "shared", "fonts", "main.ttf.sprites"));
                var decodedTable = AssetCodec.Read(tableBytes, null) as SpriteTable;
                var decodedFont = AssetCodec.Read(fontBytes, null) as Font;
                Check("Build.MsdfCodecRoundtrip",
                    SpriteTable.IsTable(tableBytes)
                    && decodedTable != null && decodedTable.Regions.Count > 90
                    && decodedFont != null && decodedFont.GlyphCount > 90,
                    $"regions={decodedTable?.Regions.Count} glyphs={decodedFont?.GlyphCount}");
            }
        }
        finally
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
        }
    }

    // 7) Uctan uca: pilot TekelOkey projesi -> BuildPipeline + UiCompiler -> In-Process Roslyn -> ALC Hot-Reload
    static void TestEndToEndRoslynAndHotReload()
    {
        string gameDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "games", "ginrummy"));
        if (!Directory.Exists(gameDir))
        {
            Check("E2E.GinRummyProjectFound", false, gameDir);
            return;
        }

        var stage = new Stage(1280, 720);
        using var host = new HotReloadHost(gameDir, stage);

        bool ok1 = host.CompileAndLoad();
        Check("E2E.RoslynCompileAndAlcLoad", ok1 && stage.CurrentScene != null, host.LastError);

        // Async sheet.png decode tamamlanana kadar pompala ve gercek dokunun geldigini dogrula
        for (int i = 0; i < 60 && host.Assets.PendingCount > 0; i++)
        {
            System.Threading.Thread.Sleep(10);
            host.Assets.Tick(8, 0.016f);
        }
        var defFont = Fonts.Default;
        var primaryFont = Fonts.Resolve("primary");
        var boldFont = Fonts.Resolve("bold");
        var lightFont = Fonts.Resolve("light");
        Check("E2E.MsdfSheetDecoded",
            host.Assets.PendingCount == 0 && defFont != null && defFont.Page != null
            && defFont.Page.Width > 64 && defFont.Page.HasPieces,
            $"pending={host.Assets.PendingCount} w={defFont?.Page?.Width} pieces={defFont?.Page?.HasPieces}");
        Check("E2E.MultiFontAllLoadedDistinct",
            primaryFont != null && boldFont != null && lightFont != null
            && !ReferenceEquals(primaryFont, lightFont)
            && !ReferenceEquals(boldFont, lightFont)
            && primaryFont.Page != null && boldFont.Page != null && lightFont.Page != null,
            $"p={primaryFont?.Page?.Width} b={boldFont?.Page?.Width} l={lightFont?.Page?.Width}");

        var fbIcon = host.Assets.LoadSprite("shared/icons/facebook.svg");
        Check("E2E.MsdfIconAtlasLoaded",
            fbIcon != null && fbIcon.IsRegion && fbIcon.Kind == RegionKind.Sdf
            && fbIcon.W > 10 && fbIcon.LogicalWidth > 10 && fbIcon.Page != null && fbIcon.Page.Width > 32,
            $"reg={fbIcon?.IsRegion} kind={fbIcon?.Kind}");

        stage.Tick(1f / 60f);
        var screen = stage.CurrentScene?.ChildCount > 0 ? stage.CurrentScene.ChildAt(0) as UiView : null;
        Check("E2E.LobbyScreenMountedWithChildren", screen != null && screen.ChildCount > 0);

        // 2. derleme + sicak reload: LobbyScreen'e gecip reload'ta Login'e dusmedigini ve ayni BoardClient'i korudugunu dogrula
        var savedClient = (stage.CurrentScene as Digiplay.Board.LoginScreenBase)?.Client;
        var lobbyType = stage.CurrentScene?.GetType().Assembly.GetType("GinRummy.UI.LobbyScreen");
        if (lobbyType != null && savedClient != null)
            stage.Goto((Node)Activator.CreateInstance(lobbyType, new object[] { savedClient }));
        lobbyType = null; // eski ALC referansi birak

        bool ok2 = host.CompileAndLoad();
        var afterLobby = stage.CurrentScene as Digiplay.Board.LobbyScreenBase;
        Check("E2E.HotReloadSecondPass", ok2 && host.ReloadCount == 2 && stage.CurrentScene != null, host.LastError);
        Check("E2E.HotReloadPreservesScreenAndClient",
            afterLobby != null
            && afterLobby.GetType().FullName == "GinRummy.UI.LobbyScreen"
            && ReferenceEquals(afterLobby.Client, savedClient),
            $"scene={stage.CurrentScene?.GetType().FullName} sameClient={ReferenceEquals(afterLobby?.Client, savedClient)}");

        // 8) Otomatik SyncUi (Invalidate yok), Reusable Props + <slot />, Build-Time Tema
        TestAutoSyncReusableAndBuildTimeTheme();
        // 9) Tween havuzu + Net
        TestTweenAndNet();
        // 10) Remote Module (.pak + tree-shaking + izole load + fault auto-unload)
        TestRemoteModulePakAndFaultIsolation();
        // 11) DevHost AI RPC
        TestDevRpc();
        // 12) Digiplay Studio: DevicePresets + ProjectScaffolder E2E
        TestStudioPresetsAndScaffolder();
        // 13) Digiplay.Board: Digitoy.Common M.Codec + WsClient wire + TimeSync + BoardClient.On/Node.Listen
        TestBoardClientAndCodec();
    }

    static void TestAutoSyncReusableAndBuildTimeTheme()
    {
        // A) Otomatik SyncUi: Invalidate() cagirmadan sadece alani degistirince sonraki Tick'te guncellenir
        var stage = new Stage(800, 600);
        var scene = new Scene { Name = "AutoSyncScene" };
        var view = scene.AddChild(new SampleView { FitScreen = true });
        stage.Goto(scene);
        view.Nick = "AutoUpdated";
        view.CanPlay = false;
        stage.Tick(1f / 60f);
        Check("UiView.AutoSyncWithoutInvalidate",
            view.TitleLbl.Text == "Hello AutoUpdated" && view.PlayBtn.Disabled);

        // B) Reusable component: prop gecirimi (sabit + reaktif) ve <slot />
        var modalRes = UiCompiler.Compile("Modal", "Demo.UI",
            "<div class=\"m\"><div class=\"body\"><slot /></div></div>", "");
        Check("UiGen.SlotContainerGenerated",
            modalRes.GeneratedCode.Contains("public override Box SlotContainer => _slotHost ?? this;"));

        var hostRes = UiCompiler.Compile("HostScreen", "Demo.UI",
            "<Modal id=\"dlg\" Title=\"Shop\" Count=\"{ItemCount}\"><span>Inside</span></Modal>", "");
        string hc = hostRes.GeneratedCode;
        Check("UiGen.ReusablePropsAndSlotChild",
            hc.Contains(".Title = \"Shop\";")
            && hc.Contains(".Count = _v")
            && hc.Contains(".SlotContainer.AddChild("));

        // C) Build-Time Tema: activeTheme="xmas" -> xmas tokens.css + xmas gorseli varsayilani ezer; ramazan hic girmez
        string tmp = Path.Combine(Path.GetTempPath(), "dp_theme_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(tmp, "src", "shared", "sprites"));
            Directory.CreateDirectory(Path.Combine(tmp, "src", "features", "home"));
            Directory.CreateDirectory(Path.Combine(tmp, "src", "themes", "xmas", "shared", "sprites"));
            Directory.CreateDirectory(Path.Combine(tmp, "src", "themes", "ramazan", "shared", "sprites"));

            File.WriteAllText(Path.Combine(tmp, "digiplay.json"),
                "{ \"name\": \"ThemeGame\", \"activeTheme\": \"xmas\" }");
            File.WriteAllText(Path.Combine(tmp, "src", "shared", "tokens.css"), ":root { --bg: #112233; }");
            File.WriteAllText(Path.Combine(tmp, "src", "themes", "xmas", "tokens.css"), ":root { --bg: #aa1122; }");
            File.WriteAllText(Path.Combine(tmp, "src", "themes", "ramazan", "tokens.css"), ":root { --bg: #00ff00; }");

            File.WriteAllText(Path.Combine(tmp, "src", "features", "home", "home-view.html"),
                "<!DOCTYPE html>\n<html><head>\n" +
                "<link rel=\"stylesheet\" href=\"../../shared/tokens.css\" />\n" +
                "<link rel=\"stylesheet\" href=\"./home-style.css\" />\n" +
                "<style>.p > img { width: 64px; height: 64px; }</style>\n" +
                "</head><body><div class=\"p\"><img src=\"shared/sprites/bg.png\" /></div></body></html>");
            File.WriteAllText(Path.Combine(tmp, "src", "features", "home", "home-style.css"),
                "@import \"./extra.css\";\n.p { background: var(--bg); }");
            File.WriteAllText(Path.Combine(tmp, "src", "features", "home", "extra.css"),
                "@import \"./home-style.css\";\n.p { padding: 12px; }");
            File.WriteAllText(Path.Combine(tmp, "src", "features", "home", "Home.cs"),
                "using Digiplay;\nnamespace ThemeGame.UI;\n[UiTemplate(\"./home-view.html\")]\npublic partial class Home { }\n");

            // Varsayilan bg (64x64), xmas override bg (128x128), ramazan ozel (32x32 -> hic girmemeli)
            File.WriteAllBytes(Path.Combine(tmp, "src", "shared", "sprites", "bg.png"), PngWriter.Encode(new byte[64 * 64 * 4], 64, 64, false));
            File.WriteAllBytes(Path.Combine(tmp, "src", "themes", "xmas", "shared", "sprites", "bg.png"), PngWriter.Encode(new byte[128 * 128 * 4], 128, 128, false));
            File.WriteAllBytes(Path.Combine(tmp, "src", "themes", "ramazan", "shared", "sprites", "lantern.png"), PngWriter.Encode(new byte[32 * 32 * 4], 32, 32, false));

            var rep = BuildPipeline.Run(tmp, releaseMode: true);
            string homeCs = File.ReadAllText(Path.Combine(tmp, "library", "generated", "Home.ui.g.cs"));
            var scanned = DependencyGraph.ScanAssets(
                Path.Combine(tmp, "src"),
                Path.Combine(tmp, "src", "themes", "xmas"));

            // #aa1122 = (170, 17, 34, 255) + @import padding + inline <style> .p > img width: 64px
            Check("Theme.BuildTimeCssOverride", homeCs.Contains("new Color(170, 17, 34, 255)"));
            Check("Html.FullDocLinkStyleAndCircularImport",
                homeCs.Contains("PadLeftVal = FlexValue.Px(12f);")
                && homeCs.Contains("WidthVal = FlexValue.Px(64f);")
                && !homeCs.Contains("Name = \"head\"")
                && !homeCs.Contains("Name = \"body\""));
            Check("Theme.BuildTimeAssetOverrideAndIsolation",
                scanned.TryGetValue("shared/sprites/bg.png", out var bgInfo)
                && bgInfo.Width == 128
                && bgInfo.FullPath.Contains("xmas")
                && !scanned.ContainsKey("shared/sprites/lantern.png"),
                $"w={bgInfo?.Width} path={bgInfo?.FullPath}");

            // D) Standart HTML/CSS varsayilanlari + Flex metin hizalama
            var defRes = UiCompiler.Compile("StdTest", "Demo.UI",
                "<div id=\"plain\">Hi</div><button id=\"okBtn\">OK</button><div id=\"rowC\" class=\"rc\">Center</div><div id=\"colE\" class=\"ce\">Bottom</div>",
                ".rc { display: flex; justify-content: center; align-items: center; } .ce { display: flex; flex-direction: column; justify-content: flex-end; align-items: center; }");
            string dc = defRes.GeneratedCode;
            Check("HtmlDefaults.DivBlockAnd16pxAndNoEllipsis",
                dc.Contains("_n0.FlexDir = FlexDirection.Column;")
                && dc.Contains("_n0.TextSize = 16f;")
                && dc.Contains("_n0.TextEllipsis = false;"));
            Check("HtmlDefaults.ButtonCenteredText",
                dc.Contains("_n1.TextAlign = TextAlign.Center;")
                && dc.Contains("_n1.TextAlignV = LayoutAlign.Center;"));
            Check("HtmlDefaults.FlexRowAlignsText",
                dc.Contains("_n2.TextAlign = TextAlign.Center;")
                && dc.Contains("_n2.TextAlignV = LayoutAlign.Center;"));
            Check("HtmlDefaults.FlexColAlignsText",
                dc.Contains("_n3.TextAlign = TextAlign.Center;")
                && dc.Contains("_n3.TextAlignV = LayoutAlign.End;"));

            // E) Standart HTML inline RichText (<b>, <span class>, <br>, <a href>) -> tek Label + ic RichText
            var richRes = UiCompiler.Compile("RichView", "Demo.UI",
                "<p id=\"msg\">Win <b>{Gold:number}</b> <span class=\"gold\">Gold</span><br/><a href=\"terms\">Rules</a></p>",
                ".gold { color: #f5c846; font-size: 20px; font-style: italic; }");
            string rc = richRes.GeneratedCode;
            Check("HtmlRichText.CompiledToSingleLabel",
                rc.Contains("<b>") && rc.Contains("<color=#F5C846FF><size=20><i>Gold</i></size></color>")
                && rc.Contains("\\n<link=terms>Rules</link>")
                && !rc.Contains("_n1")); // ekstra child node yaratilmadi
        }
        finally
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
        }
    }

    // 9) TweenPool (ease, delay, yoyo, Then zinciri, Destroy iptali, OnDone fault izolasyonu) + Net
    static void TestTweenAndNet()
    {
        var stage = new Stage(800, 600);
        var scene = new Scene { Name = "TweenScene" };
        stage.Goto(scene);

        var n = scene.AddChild(new Node { Name = "Mover", X = 0f, Y = 0f });
        bool done1 = false, done2 = false;
        var h1 = n.TweenX(100f, 0.2f).Ease(Ease.Linear).OnDone(() => done1 = true);
        var h2 = n.TweenY(50f, 0.2f).Ease(Ease.Linear).OnDone(() => done2 = true);
        h1.Then(h2);

        stage.Tick(0.1f);
        Check("Tween.MidpointAndChainWaits",
            MathF.Abs(n.X - 50f) < 0.5f && MathF.Abs(n.Y - 0f) < 0.01f && !done1 && h1.IsActive);

        stage.Tick(0.1f);
        Check("Tween.FirstDoneWakesSecond",
            MathF.Abs(n.X - 100f) < 0.1f && done1 && !h1.IsActive && h2.IsActive);

        stage.Tick(0.2f);
        Check("Tween.ChainCompleted",
            MathF.Abs(n.Y - 50f) < 0.1f && done2 && !h2.IsActive);

        // Yoyo 2 tur: 0 -> 100 -> 0
        var yNode = scene.AddChild(new Node { Name = "Yoyo", X = 0f });
        yNode.TweenX(100f, 0.1f).Ease(Ease.Linear).Loops(2, yoyo: true);
        stage.Tick(0.1f);
        float peak = yNode.X;
        stage.Tick(0.1f);
        Check("Tween.YoyoReturnsToStart", MathF.Abs(peak - 100f) < 0.1f && MathF.Abs(yNode.X - 0f) < 0.1f,
            $"peak={peak} end={yNode.X}");

        // Hedef Destroy olunca tween sessizce iptal edilir
        var temp = scene.AddChild(new Node { Name = "Temp" });
        var ht = temp.TweenAlpha(0f, 1f);
        temp.Destroy();
        stage.Tick(0.05f);
        stage.Tick(0.05f);
        Check("Tween.CancelledOnTargetDestroy", !ht.IsActive);

        // OnDone icindeki exception FaultGuard ile izole edilir
        var fNode = scene.AddChild(new Node { Name = "FaultyTween" });
        fNode.TweenX(10f, 0.05f).OnDone(() => throw new InvalidOperationException("tween-boom"));
        stage.Tick(0.1f);
        Check("Tween.OnDoneFaultProtected", fNode.FaultCount == 1);

        // Net: HttpRequest header + method kurulumu
        var req = new HttpRequest { Method = "POST", Url = "https://example.com/api" };
        req.Header("X-Token", "abc");
        Check("Net.HttpRequestReady", req.Method == "POST" && req.Url == "https://example.com/api");
    }

    // 10) Remote Module: .pak build (tree-shaking), izole load/unload, fault durumunda host korumasi + auto-unload
    static void TestRemoteModulePakAndFaultIsolation()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "dp_mod_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            // A) Saglikli WelcomeOffer modulu (.html + .css + .cs + 1 kullanilan + 1 kullanilmayan PNG)
            string offerDir = Path.Combine(tmp, "WelcomeOffer");
            Directory.CreateDirectory(Path.Combine(offerDir, "src", "sprites"));

            File.WriteAllText(Path.Combine(offerDir, "digiplay.json"), "{ \"name\": \"WelcomeOffer\" }");
            File.WriteAllBytes(Path.Combine(offerDir, "src", "sprites", "gift.png"), PngWriter.Encode(new byte[32 * 32 * 4], 32, 32, false));
            File.WriteAllBytes(Path.Combine(offerDir, "src", "sprites", "unused_draft.png"), PngWriter.Encode(new byte[32 * 32 * 4], 32, 32, false));
            File.WriteAllText(Path.Combine(offerDir, "src", "OfferPopup.html"),
                "<link rel=\"stylesheet\" href=\"./OfferPopup.css\" />\n<div id=\"popup\" class=\"pop\"><img src=\"./sprites/gift.png\" /><span>{Title}</span><button id=\"buyBtn\" onclick=\"Buy\">BUY</button></div>");
            File.WriteAllText(Path.Combine(offerDir, "src", "OfferPopup.css"),
                ".pop { width: 300px; height: 200px; background: #223344; border-radius: 12px; }");
            File.WriteAllText(Path.Combine(offerDir, "src", "OfferPopup.cs"), @"
                using Digiplay;
                namespace WelcomeOffer.UI;
                [UiTemplate(""./OfferPopup.html"")]
                public partial class OfferPopup {
                    public string Title = ""Welcome Pack!"";
                    public int Bought;
                    void Buy() { Bought++; Title = ""Purchased!""; }
                }");
            File.WriteAllText(Path.Combine(offerDir, "src", "Entry.cs"), @"
                using Digiplay;
                using WelcomeOffer.UI;
                namespace WelcomeOffer;
                public sealed class OfferEntry : IModuleEntry {
                    public Node CreateRoot(AssetDatabase assets) => new OfferPopup { Name = ""OfferRoot"" };
                }");

            string pakPath = Path.Combine(tmp, "welcome_offer.pak");
            var packRes = ModulePacker.BuildPak(offerDir, pakPath);
            Check("Module.PakBuiltWithTreeShaking",
                packRes.Success && File.Exists(pakPath) && packRes.IncludedAssets == 1 && packRes.ExcludedUnusedAssets == 1,
                string.Join(" | ", packRes.Errors));

            var stage = new Stage(1280, 720);
            var hostScene = new Scene { Name = "HostGame" };
            var hostNode = hostScene.AddChild(new HealthyNode { Name = "HostLogic" });
            stage.Goto(hostScene);

            var mod = RemoteModule.Load(pakPath, stage.Root);
            stage.Tick(1f / 60f);
            Check("Module.LoadedIntoDialogLayer",
                mod.IsLoaded && mod.Name == "WelcomeOffer" && mod.Root != null && stage.Root.ChildCount == 2,
                mod.Error);

            mod.Unload();
            Check("Module.UnloadedCleanly", !mod.IsLoaded && stage.Root.ChildCount == 1);

            // B) Patlayan BadOffer modulu -> FaultGuard + RemoteModule.TickAll otomatik izole & Unload eder, host devam eder
            string badDir = Path.Combine(tmp, "BadOffer");
            Directory.CreateDirectory(Path.Combine(badDir, "src"));
            File.WriteAllText(Path.Combine(badDir, "digiplay.json"), "{ \"name\": \"BadOffer\" }");
            File.WriteAllText(Path.Combine(badDir, "src", "BadEntry.cs"), @"
                using System;
                using Digiplay;
                namespace BadOffer;
                sealed class CrashNode : Node {
                    public override void OnUpdate(float dt) => throw new InvalidOperationException(""remote-boom"");
                }
                public sealed class BadEntry : IModuleEntry {
                    public Node CreateRoot(AssetDatabase assets) => new CrashNode { Name = ""BadRoot"" };
                }");

            string badPak = Path.Combine(tmp, "bad_offer.pak");
            var badPack = ModulePacker.BuildPak(badDir, badPak);
            Check("Module.BadPakBuilt", badPack.Success, string.Join(" | ", badPack.Errors));

            FaultGuard.MaxFaultsPerNode = 3;
            int ticksBefore = hostNode.Ticks;
            var badMod = RemoteModule.Load(badPak, stage.Root);
            for (int i = 0; i < 5; i++)
                stage.Tick(1f / 60f);

            Check("Module.FaultedAutoUnloadedAndHostAlive",
                badMod.Faulted && !badMod.IsLoaded && stage.Root.ChildCount == 1
                && hostNode.Ticks == ticksBefore + 5);
        }
        finally
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
        }
    }

    // 11) DevRpc: node.tree, render.describe, input.tap, log.tail
    static void TestDevRpc()
    {
        var stage = new Stage(800, 600);
        var scene = new Scene { Name = "RpcScene" };
        int taps = 0;
        var btn = scene.AddChild(new Box { Name = "TapMe", Width = 120, Height = 50, X = 100, Y = 100, Pivot = new Vec2(0, 0), Text = "GO", Interactive = true });
        btn.Clicked += _ => taps++;
        stage.Goto(scene);
        stage.Tick(1f / 60f);

        var rpc = new DevRpc(stage);

        string treeJson = rpc.HandleJson("{\"cmd\":\"node.tree\"}");
        Check("Rpc.NodeTree", treeJson.Contains("\"ok\":true") && treeJson.Contains("\"TapMe\""));

        string descJson = rpc.HandleJson("{\"cmd\":\"render.describe\"}");
        Check("Rpc.RenderDescribe", descJson.Contains("\"ok\":true") && descJson.Contains("\"GO\"") && descJson.Contains("\"interactive\":true"));

        string tapJson = rpc.HandleJson("{\"cmd\":\"input.tap\",\"args\":{\"x\":150,\"y\":125}}");
        Check("Rpc.InputTapHitsBox", tapJson.Contains("\"missed\":false") && tapJson.Contains("TapMe") && taps == 1, tapJson);

        Log.Info("rpc-test", "hello-rpc");
        string logJson = rpc.HandleJson("{\"cmd\":\"log.tail\",\"args\":{\"count\":5}}");
        Check("Rpc.LogTail", logJson.Contains("\"ok\":true") && logJson.Contains("hello-rpc"));
    }

    // 12) Digiplay Studio: DevicePresets + ProjectScaffolder E2E (yeni proje uret -> Roslyn -> ALC yukle)
    static void TestStudioPresetsAndScaffolder()
    {
        var iphone = DevicePresets.All[DevicePresets.FindIndex("iPhone 15 Pro")];
        iphone.Resolve(portrait: true, 1280, 720, out float pw, out float ph);
        iphone.Resolve(portrait: false, 1280, 720, out float lw, out float lh);
        Check("Studio.DevicePresetAndOrientation", pw == 393 && ph == 852 && lw == 852 && lh == 393);

        string tmp = Path.Combine(Path.GetTempPath(), "dp_scaffold_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            ProjectScaffolder.CreateProject(tmp, "DemoArcade");
            var stage = new Stage(1280, 720);
            using var host = new HotReloadHost(tmp, stage);
            bool ok = host.CompileAndLoad();
            Check("Studio.ScaffoldNewProjectAndCompile",
                ok && host.ProjectName == "DemoArcade" && host.EntryTypeFullName == "DemoArcade.GameEntry" && stage.CurrentScene != null,
                host.LastError);

            // F1 Element Inspector + F2 Console testi
            using var shell = new StudioShell(stage, tmp);
            var testScene = new Scene { Name = "InspScene" };
            var target = testScene.AddChild(new Box { Name = "HeroCard", X = 120, Y = 120, Width = 200, Height = 100, Pivot = new Vec2(0, 0), Text = "VIP" });
            stage.Goto(testScene);
            stage.Tick(1f / 60f);

            shell.ToggleInspect();
            bool picked = shell.TryInspectTap(180, 160);
            Check("Studio.ElementInspectorPicksNode", picked && ReferenceEquals(shell.InspectedNode, target));

            shell.ToggleConsole();
            Check("Studio.ConsoleDrawerToggles", shell.ConsoleOpen);
        }
        finally
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
        }
    }

    // 13) Digiplay.Board: M.Codec + WsClient wire roundtrip + TimeSync + BoardClient.On / Node.Listen auto-unsubscribe
    static void TestBoardClientAndCodec()
    {
        // A) Digitoy.Common M.Codec + WsClient wire framing roundtrip
        using var ws = new Digiplay.Board.WsClient();
        var authReq = new M.AuthRequest { GameId = 1, Token = "dev-123" };
        byte[] wire = ws.EncodeRequest(42, M.Endpoint.AuthLogin, authReq);
        Check("Board.CodecEncodeRequest", wire != null && wire.Length > 10);

        // Sunucu cevabi simule et: [reqId=42][AuthResult]
        var srvCodec = new M.Codec(isClient: false);
        srvCodec.BeginEncoding();
        srvCodec.Encode(42L);
        srvCodec.EncodeObject(M.AuthResult.Success("tok-xyz", 9001));
        var seg = srvCodec.GetBuffer();
        bool decOk = ws.DecodePacket(seg.Array, seg.Offset, seg.Count, out long? rid, out object payload);
        var authRes = payload as M.AuthResult;
        Check("Board.CodecDecodeAuthResult",
            decOk && rid == 42 && authRes != null && authRes.Ok && authRes.PlayerId == 9001 && authRes.Token == "tok-xyz");

        // B) TimeSync
        var ts = new Digiplay.Board.TimeSync();
        long fakeServer = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 300;
        ts.Sync(fakeServer);
        Check("Board.TimeSyncOffset", ts.IsSynced && Math.Abs(ts.Offset - 300) <= 2);

        // C) BoardClient tipli On<TEvent> + Node.Listen otomatik unsubscribe + FaultGuard korumasi
        using var client = new Digiplay.Board.BoardClient();
        var stage = new Stage(800, 600);
        var scene = new Scene { Name = "BoardScene" };
        var n1 = scene.AddChild(new Node { Name = "ListenerNode" });
        stage.Goto(scene);

        int received = 0;
        Digiplay.Board.NodeBoardExtensions.Listen<M.AuthResult>(n1, client, r => received += (int)r.PlayerId);
        client.On<M.AuthResult>(_ => throw new InvalidOperationException("handler-boom"));

        client.DispatchEvent(M.AuthResult.Success("t", 7));
        Check("Board.TypedEventAndFaultIsolation", received == 7);

        // Node destroy olunca Listen otomatik dusurulur (event leak = 0)
        n1.Destroy();
        stage.Tick(1f / 60f);
        client.DispatchEvent(M.AuthResult.Success("t", 10));
        Check("Board.NodeListenAutoUnsubscribesOnDestroy", received == 7);

        // D) PlayerStore & TableStore push guncellemeleri + otomatik TimeSync
        long srvNow = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 120;
        var ps = new M.PlayerState { PlayerId = 55, Nick = "OkeyMaster", CurrentTableId = 777, ServerTime = srvNow };
        ps.Inventory["coin"] = new M.InventoryItem { Amount = 4500 };
        client.DispatchEvent(ps);
        Check("Board.PlayerStorePushAndTimeSync",
            client.Player.PlayerId == 55 && client.Player.Nick == "OkeyMaster"
            && client.Player.CurrentTableId == 777 && client.Player.ItemAmount("coin") == 4500
            && client.Time.IsSynced && Math.Abs(client.Time.Offset - 120) <= 2);

        bool tableEvt = false;
        client.Table.OnStateChanged += _ => tableEvt = true;
        client.DispatchEvent(new M.TableState { TableId = 777, Phase = M.TablePhase.Playing });
        Check("Board.TableStorePush",
            tableEvt && client.Table.InTable && client.Table.Current.TableId == 777 && client.Table.Current.Phase == M.TablePhase.Playing);

        // E) ServerDirectory JSON parse + gateway failover
        var dir = new Digiplay.Board.ServerDirectory();
        bool parsed = dir.ApplyJson("{\"gateways\":[\"node0.digitoy.co\",\"node1.digitoy.co\"],\"seeds\":[\"https://api.digitoy.co\"]}");
        Check("Board.ServerDirectoryParseAndFailover",
            parsed && dir.CurrentWebSocketUrl() == "ws://node0.digitoy.co/api/websocket/connect"
            && dir.MarkUnreachable()
            && dir.CurrentWebSocketUrl() == "ws://node1.digitoy.co/api/websocket/connect"
            && !dir.MarkUnreachable());

        // F) CSV Localization (RFC-4180 cok satirli + tirnak + modül scope) + data-loc + LoadSprite
        const string hostCsv = "key,en,tr\ncommon.ok,OK,TAMAM\nwelcome,\"Hello, \"\"VIP\"\"\nLine 2\",\"Merhaba, \"\"VIP\"\"\nSatir 2\"\n";
        const string modCsv = "key,en,tr\noffer.title,Special Pack,Ozel Paket\n";
        var hostTab = LocaleCsv.Parse(hostCsv);
        var modTab = LocaleCsv.Parse(modCsv);
        Localize.ClearScopes();
        Localize.Language = "en";
        Localize.AddScope(hostTab);
        Check("Locale.CsvParseMultilineAndQuotes",
            Localize.Get("common.ok") == "OK" && Localize.Get("welcome") == "Hello, \"VIP\"\nLine 2");

        Localize.Language = "tr";
        Check("Locale.LanguageSwitch", Localize.Get("common.ok") == "TAMAM" && Localize.Get("welcome").StartsWith("Merhaba, \"VIP\""));

        Localize.AddScope(modTab, highPriority: true);
        Check("Locale.ModuleScopeAdded", Localize.Get("offer.title") == "Ozel Paket" && Localize.Get("common.ok") == "TAMAM");
        Localize.RemoveScope(modTab);
        Check("Locale.ModuleScopeRemovedCleanly", Localize.Get("offer.title").StartsWith("[MISSING:"));
        Localize.ClearScopes();
        Localize.Language = null;

        var locKeys = new HashSet<string>(StringComparer.Ordinal) { "login.retry" };
        var locUi = UiCompiler.Compile("LocTest", "Demo.UI",
            "<div class=\"bg\"><img src=\"ui/logo.png\" /><button data-loc=\"login.retry\">RETRY</button><span data-loc=\"bad.key\">X</span></div>",
            ".bg { background-image: url(\"ui/bg.png\"); }",
            knownLocKeys: locKeys);
        Check("UiGen.DataLocAndSpriteLoad",
            locUi.GeneratedCode.Contains("Localize.Get(\"login.retry\")")
            && locUi.GeneratedCode.Contains("LoadSprite(\"ui/logo.png\")")
            && locUi.GeneratedCode.Contains("LoadSprite(\"ui/bg.png\")")
            && locUi.Warnings.Exists(w => w.Contains("bad.key")));

        var cssFull = UiCompiler.Compile("FullCssTest", "Demo.UI",
            "<div class=\"root\"><img class=\"bg\" src=\"a.png\" /><span class=\"ver\">v1</span></div>",
            ".root { width: 100%; height: 100%; overflow: hidden; } .bg { position: absolute; left: 0; top: 0; width: 100%; height: 100%; } .ver { position: absolute; right: 18px; bottom: 10px; }");
        Check("Css.FullSizeAndAbsRightBottom",
            cssFull.GeneratedCode.Contains("_n0.WidthVal = FlexValue.Percent(100f);")
            && cssFull.GeneratedCode.Contains("_n0.HeightVal = FlexValue.Percent(100f);")
            && cssFull.GeneratedCode.Contains("_n1.PositionType = FlexPosition.Absolute;")
            && cssFull.GeneratedCode.Contains("_n2.InsetRight = FlexValue.Px(18f);")
            && cssFull.GeneratedCode.Contains("_n2.InsetBottom = FlexValue.Px(10f);"));

        // G) FitPerspective otomatik z + farkli aspect + perspektif pointer hit-test
        var pStage = new Stage(1280, 720);
        pStage.UseFitPerspective(1280, 720, 60f);
        pStage.Resize(2532, 1170); // iPhone genis landscape (~2.16 aspect)
        bool wideOk = pStage.CameraDistance > 500f && MathF.Abs(pStage.ViewportHeight - 720f) < 1f && pStage.ViewportWidth > 1500f;
        pStage.Resize(1024, 768); // iPad 4:3 -> yatay 1280 korunur, dikey genisler (960)
        bool tallOk = MathF.Abs(pStage.ViewportWidth - 1280f) < 1f && MathF.Abs(pStage.ViewportHeight - 960f) < 1f;
        var pScene = new Scene();
        int pClicks = 0;
        var pRoot = pScene.AddChild(new Box { FitScreen = true, Layout = LayoutMode.Vertical, AlignChildren = LayoutAlign.Center, JustifyChildren = LayoutJustify.Center });
        var pBtn = pRoot.AddChild(new Box { Width = 200, Height = 80, Interactive = true });
        pBtn.Clicked += _ => pClicks++;
        pStage.Goto(pScene);
        pStage.Tick(1f / 60f);
        pStage.Pointer.Down(640, 480);
        pStage.Pointer.Up(640, 480);
        Check("Camera.FitPerspectiveAutoZAndPicking", wideOk && tallOk && pClicks == 1,
            $"wide={wideOk} tall={tallOk} clicks={pClicks} vw={pStage.ViewportWidth:F1} vh={pStage.ViewportHeight:F1} d={pStage.CameraDistance:F1}");

        // H) Dev Inspector kaynak haritasi (HTML satir no + CSS class satir no)
        var srcUi = UiCompiler.Compile("SrcMapTest", "Demo.UI",
            "<div class=\"wrap\">\n  <button class=\"btn fb-btn\">GO</button>\n</div>",
            ".wrap { width: 100%; }\n\n.fb-btn { width: 200px; }\n",
            htmlSourcePath: "src/Demo.html",
            cssSourcePath: "src/Demo.css");
        Check("UiGen.DebugSourceLocationMapped",
            srcUi.GeneratedCode.Contains("DebugSourceFile = \"src/Demo.html\"")
            && srcUi.GeneratedCode.Contains("DebugSourceLine = 2;")
            && srcUi.GeneratedCode.Contains("DebugCssClass = \"btn fb-btn\"")
            && srcUi.GeneratedCode.Contains("DebugCssFile = \"src/Demo.css\"")
            && srcUi.GeneratedCode.Contains("DebugCssLine = 3;"));

        // I) Authored CssRuleEditor + HtmlSourceEditor (runtime deger sizmaz)
        string edTmp = Path.Combine(Path.GetTempPath(), "dp_ed_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(edTmp);
        try
        {
            string cssPath = Path.Combine(edTmp, "Test.css");
            File.WriteAllText(cssPath, ".a {\n  width: 100%;\n  color: var(--gold);\n}\n\n.fb-icon {\n  width: 28px;\n  color: #ffffff;\n}\n");
            var r0 = CssRuleEditor.ReadRule(cssPath, "fb-icon");
            bool readOk = r0 != null && r0.Line == 6 && r0.Props.Count == 2 && r0.Props[0].Value == "28px";
            CssRuleEditor.WriteRule(cssPath, "fb-icon",
                new Dictionary<string, string> { ["width"] = "34px", ["margin-top"] = "4px" },
                new[] { "color" });
            var r1 = CssRuleEditor.ReadRule(cssPath, "fb-icon");
            var rA = CssRuleEditor.ReadRule(cssPath, "a");
            Check("Inspector.CssRuleEditorReadWrite",
                readOk && r1 != null && r1.Props.Count == 2
                && r1.Props[0].Name == "width" && r1.Props[0].Value == "34px"
                && r1.Props[1].Name == "margin-top" && r1.Props[1].Value == "4px"
                && rA != null && rA.Props[0].Value == "100%" && rA.Props[1].Value == "var(--gold)");

            string htmlPath = Path.Combine(edTmp, "Test.html");
            File.WriteAllText(htmlPath, "<div>\n  <span class=\"a\">{A}</span>\n  <span class=\"b\">{B}</span>\n</div>\n");
            HtmlSourceEditor.Apply(htmlPath, 3, HtmlSourceEditor.ActionKind.MoveUp);
            string afterUp = File.ReadAllText(htmlPath);
            HtmlSourceEditor.Apply(htmlPath, 2, HtmlSourceEditor.ActionKind.Duplicate);
            string afterDup = File.ReadAllText(htmlPath);
            HtmlSourceEditor.Apply(htmlPath, 3, HtmlSourceEditor.ActionKind.Delete);
            string afterDel = File.ReadAllText(htmlPath);
            Check("Inspector.HtmlSourceEditorMoveDupDel",
                afterUp.IndexOf("{B}", StringComparison.Ordinal) < afterUp.IndexOf("{A}", StringComparison.Ordinal)
                && afterDup.Split("{B}").Length == 3
                && afterDel == afterUp);

            var pp = new ParticlePreset();
            pp.Layers.Add(new ParticleLayerDef { Name = "glitter", Sprite = "a.png", Rate = 12f, ColorHex = "#FFB900", NoiseStrength = 18f });
            var pp2 = ParticlePreset.Parse(pp.ToJson());
            Check("Particle.PresetParseRoundtrip",
                pp2.Layers.Count == 1 && pp2.Layers[0].Name == "glitter"
                && MathF.Abs(pp2.Layers[0].Rate - 12f) < 0.01f
                && pp2.Layers[0].ColorHex == "#FFB900"
                && MathF.Abs(pp2.Layers[0].NoiseStrength - 18f) < 0.01f);

            // J) Generic NodeSchema (tip-ozel kod olmadan ParticleNode/herhangi Node okuma & dot-path yazma)
            var testPn = new ParticleNode { Name = "TestFx" };
            var schema = NodeSchema.Inspect(testPn);
            bool set1 = NodeSchema.SetPath(testPn, "noise.strength", System.Text.Json.JsonDocument.Parse("42.5").RootElement);
            bool set2 = NodeSchema.SetPath(testPn, "emission.rateOverTime", System.Text.Json.JsonDocument.Parse("25").RootElement);
            bool set3 = NodeSchema.SetPath(testPn, "color.color", System.Text.Json.JsonDocument.Parse("\"#FF00AA\"").RootElement);
            bool set4 = NodeSchema.SetPath(testPn, "BlendMode", System.Text.Json.JsonDocument.Parse("\"Additive\"").RootElement);
            Check("Studio.GenericNodeSchemaReadWrite",
                schema.Count > 10 && set1 && set2 && set3 && set4
                && MathF.Abs(testPn.noise.strength - 42.5f) < 0.01f
                && MathF.Abs(testPn.emission.rateOverTime - 25f) < 0.01f
                && testPn.color.color.r == 255 && testPn.color.color.g == 0 && testPn.color.color.b == 170
                && testPn.BlendMode == BlendMode.Additive);

            var ancUi = UiCompiler.Compile("AncTest", "Demo.UI",
                "<div class=\"c\"></div>",
                ".c { position: absolute; left: 50%; top: 50%; transform: translate(-50%, -50%); margin-left: -120px; margin-top: 40px; }");
            Check("Css.PercentAnchorAndTranslate",
                ancUi.GeneratedCode.Contains("_n0.PositionType = FlexPosition.Absolute;")
                && ancUi.GeneratedCode.Contains("_n0.InsetLeft = FlexValue.Percent(50f);")
                && ancUi.GeneratedCode.Contains("_n0.InsetTop = FlexValue.Percent(50f);")
                && ancUi.GeneratedCode.Contains("_n0.MarginLeftVal = FlexValue.Px(-120f);")
                && ancUi.GeneratedCode.Contains("_n0.MarginTopVal = FlexValue.Px(40f);"));

            var inlUi = UiCompiler.Compile("InlTest", "Demo.UI",
                "<div style=\"width: 100%; height: 100%; background: radial-gradient(#78009c, #1c0129); border-radius: 12px;\"></div>", "");
            Check("Css.InlineStyleBoxLook",
                inlUi.GeneratedCode.Contains("_n0.Style = _s0;")
                && inlUi.GeneratedCode.Contains("GradientType.Radial")
                && inlUi.GeneratedCode.Contains("new Vec4(12f, 12f, 12f, 12f)"));

            // K) Predefined layer / FitScreen olmadan dogrudan Stage.Goto(Box) + %100 viewport resize takibi
            var vStage = new Stage(1280, 720);
            var vRoot = new Box { Name = "DirectScreen", AlignSelf = LayoutAlignSelf.Stretch, Grow = 1f };
            vStage.Goto(vRoot);
            vStage.Tick(1f / 60f);
            vRoot.GetLocalBounds(out _, out var h0);
            bool initOk = MathF.Abs(h0.x * 2f - 1280f) < 1f && MathF.Abs(h0.y * 2f - 720f) < 1f;
            vStage.Resize(1920, 1080);
            vStage.Tick(1f / 60f);
            vRoot.GetLocalBounds(out _, out var h1);
            bool resOk = MathF.Abs(h1.x * 2f - 1920f) < 1f && MathF.Abs(h1.y * 2f - 1080f) < 1f;
            Check("Layout.RootPercentTracksViewportResize", initOk && resOk,
                $"init={initOk} res={resOk} w={h1.x * 2f} h={h1.y * 2f}");

            // K2) Visible false <-> true gecisinde parent flex kutusu yeniden dizilir
            var visStage = new Stage(400, 300);
            var col = new Box { Width = 300, Height = 200, Layout = LayoutMode.Vertical, Spacing = 10 };
            var errLbl = col.AddChild(new Box { Width = 200, Height = 20, Visible = false });
            var btnRow = col.AddChild(new Box { Width = 200, Height = 50 });
            visStage.Goto(col);
            visStage.Tick(0.016f);
            float btnYHidden = btnRow.Y;
            errLbl.Visible = true;
            visStage.Tick(0.016f);
            float btnYShown = btnRow.Y;
            Check("Layout.VisibleToggleRelayouts",
                btnYShown > btnYHidden + 25f && errLbl.Y < btnRow.Y,
                $"hiddenY={btnYHidden} shownY={btnYShown} errY={errLbl.Y}");

            // L) Tag + descendant + direct-child (>) + merged inline left/translate destegi
            var descUi = UiCompiler.Compile("DescTest", "Demo.UI",
                "<div class=\"logo-container\"><img src=\"a.png\" style=\"left: 200px\" /><img src=\"c.png\" style=\"transform: translate(-50%, -50%)\" /><div><img src=\"b.png\" /></div></div>",
                ".logo-container img { position: absolute; opacity: 0.8; }\n.logo-container > img { width: 200px; }\n");
            Check("Css.TagAndDescendantSelectors",
                descUi.GeneratedCode.Contains("_n1.PositionType = FlexPosition.Absolute;")
                && descUi.GeneratedCode.Contains("_n1.WidthVal = FlexValue.Px(200f);")
                && descUi.GeneratedCode.Contains("_n1.InsetLeft = FlexValue.Px(200f);")
                && !descUi.GeneratedCode.Contains("_n2.Pivot = new Vec2(0f, 0f);") // translate(-50%,-50%) -> default (0.5, 0.5)
                && descUi.GeneratedCode.Contains("_n4.PositionType = FlexPosition.Absolute;")
                && !descUi.GeneratedCode.Contains("_n4.WidthVal = FlexValue.Px(200f);"));

            // M) Locale UTF-8 karakterleri (Turkce/aksanli + ekstra sembol) FontBaker charset'ine dahil edilir
            var mergedCp = FontBaker.ParseCharset(FontBaker.DefaultCharset, new int[] { '₺', 'ğ', 'ş', 'İ', '¡' });
            Check("FontBaker.IncludesLocaleCodepoints",
                mergedCp.Contains('₺') && mergedCp.Contains('ğ') && mergedCp.Contains('ş') && mergedCp.Contains('İ') && mergedCp.Contains('¡'));

            // N) RuntimePlatform + dev taklit (iOS / Android / Auto)
            var prevOv = Platform.Override;
            Platform.Override = null;
            bool natOk = Platform.Current == Platform.Native && Platform.IsDesktop;
            Platform.Override = RuntimePlatform.IOS;
            bool iosOk = Platform.IsIOS && Platform.IsMobile && !Platform.IsAndroid;
            Platform.Override = RuntimePlatform.Android;
            bool andOk = Platform.IsAndroid && Platform.IsMobile && !Platform.IsIOS;
            Platform.Override = prevOv;
            Check("Platform.NativeAndOverride", natOk && iosOk && andOk);

            // O) AppInfo surum okuma + GameSettings semver ForceUpdate & Privacy kontrolu
            AppInfo.Set("GinRummy", "5.0.6", "1", "com.digitoygames.ginrummyextra");
            var gs = new Digiplay.Board.GameSettings();
            gs.ParseFromSettingsJson("{\"ios_force_version\":\"5.1.0\",\"android_force_version\":\"4.9.0\",\"maintenance\":true,\"policy_version\":20261201}");
            var pSave = Platform.Override;
            Platform.Override = RuntimePlatform.IOS;
            bool fuIos = gs.ShouldForceUpdate();
            Platform.Override = RuntimePlatform.Android;
            bool fuAnd = gs.ShouldForceUpdate();
            AppInfo.VersionOverride = "4.8.0";
            bool fuAndOld = gs.ShouldForceUpdate();
            AppInfo.VersionOverride = null;
            Platform.Override = pSave;
            Check("GameSettings.SemverForceUpdate", fuIos && !fuAnd && fuAndOld && gs.Maintenance && gs.PolicyVersion == 20261201);

            // P) LobbyFormat + PlayerStore envanter snapshot
            Check("Lobby.FormatShortAndCountdown",
                Digiplay.Board.LobbyFormat.ShortNumber(1_250_000) == "1.25M"
                && Digiplay.Board.LobbyFormat.ShortNumber(48_500) == "48.5K"
                && Digiplay.Board.LobbyFormat.ShortNumber(950) == "950"
                && Digiplay.Board.LobbyFormat.Countdown(3725) == "01:02:05");
        }
        finally
        {
            try { Directory.Delete(edTmp, true); } catch { }
        }
    }
}

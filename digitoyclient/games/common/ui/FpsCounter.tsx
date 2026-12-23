import { useEffect, useRef, useState } from "preact/hooks";

interface BatchStat {
  i: number;
  count: number;
  reason: string;
  label: string;
  scissor?: boolean;
  roundClip?: boolean;
  fx?: boolean;
}

interface FrameStats {
  platform?: string;
  fps: number;
  drawCalls: number;
  instances: number;
  jsMs: number;
  cssMs: number;
  yogaMs: number;
  trMs: number;
  renderMs: number;
  totalMs: number;
  logicalW?: number;
  logicalH?: number;
  batches: BatchStat[];
}

interface DigitoyDebugApi {
  setFrameStatsEnabled?: (on: boolean) => void;
  getFrameStats?: () => Omit<FrameStats, "fps">;
}

function getDebugApi(): DigitoyDebugApi | undefined {
  return (globalThis as unknown as { digitoy?: DigitoyDebugApi }).digitoy;
}

function fmt(n: number | undefined): string {
  return typeof n === "number" ? n.toFixed(2) : "0.00";
}

// 500ms pencerede ortalama FPS olcer; dokununca/tiklayinca Frame Profiler + Batch Inspector acar.
// Panel kapaliyken C++ batch yakalama kapali kalir (0 overhead).
export function FpsCounter() {
  const ref = useRef<HTMLDivElement>(null);
  const fpsRef = useRef<number>(0);
  const [open, setOpen] = useState(false);
  const [stats, setStats] = useState<FrameStats | null>(null);
  const [copied, setCopied] = useState(false);

  useEffect(() => {
    let rafId = 0;
    let frames = 0;
    let last = Date.now();

    const tick = () => {
      frames++;
      const now = Date.now();
      const dt = now - last;
      if (dt >= 500) {
        const fps = Math.round((frames * 1000) / dt);
        fpsRef.current = fps;
        if (ref.current) ref.current.textContent = `${fps} FPS`;
        frames = 0;
        last = now;
      }
      rafId = requestAnimationFrame(tick);
    };

    rafId = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(rafId);
  }, []);

  const captureCleanFrame = () => {
    const api = getDebugApi();
    setOpen(false);
    api?.setFrameStatsEnabled?.(true);
    // 2 rAF bekle: profiler paneli tamamen gizlendikten sonra saf oyun frame'ini yakala
    requestAnimationFrame(() => {
      requestAnimationFrame(() => {
        const raw = api?.getFrameStats?.();
        api?.setFrameStatsEnabled?.(false);
        if (raw) {
          setStats({ ...raw, fps: fpsRef.current });
        } else {
          setStats({
            platform: "Web",
            fps: fpsRef.current,
            drawCalls: 0,
            instances: 0,
            jsMs: 0,
            cssMs: 0,
            yogaMs: 0,
            trMs: 0,
            renderMs: 0,
            totalMs: 0,
            batches: [],
          });
        }
        setOpen(true);
      });
    });
  };

  const copyJson = () => {
    if (!stats) return;
    const json = JSON.stringify(stats, null, 2);
    if (typeof navigator !== "undefined" && navigator.clipboard?.writeText) {
      void navigator.clipboard.writeText(json);
    }
    console.log("[FRAME_STATS]", json);
    setCopied(true);
    setTimeout(() => setCopied(false), 1200);
  };

  return (
    <>
      <div
        ref={ref}
        class="fps-counter"
        onClick={() => (open ? setOpen(false) : captureCleanFrame())}
      >
        -- FPS
      </div>

      {open && (
        <div class="col prof-panel">
          <div class="row prof-head">
            <div class="prof-title">
              Frame Profiler ({stats?.platform || "Web"}) — {stats?.fps ?? 0} FPS
            </div>
            <div class="row prof-actions">
              <button class="sm secondary" onClick={captureCleanFrame}>
                Refresh
              </button>
              <button class="sm primary" onClick={copyJson}>
                {copied ? "Copied!" : "Copy JSON"}
              </button>
              <button class="sm ghost" onClick={() => setOpen(false)}>
                Close
              </button>
            </div>
          </div>

          {stats && (
            <div class="prof-metrics">
              DC: {stats.drawCalls} | Inst: {stats.instances} | Total: {fmt(stats.totalMs)}ms
              {" | "}JS: {fmt(stats.jsMs)} | CSS: {fmt(stats.cssMs)} | Yoga: {fmt(stats.yogaMs)}
              {" | "}Tr: {fmt(stats.trMs)} | Render: {fmt(stats.renderMs)}
            </div>
          )}

          <div class="col prof-list">
            {stats?.batches && stats.batches.length > 0 ? (
              stats.batches.map((b) => (
                <div class="row prof-row" key={b.i}>
                  <div class="prof-b-idx">#{b.i} [{b.count}]</div>
                  <div class="prof-b-reason">{b.reason}</div>
                  <div class="prof-b-label">
                    {b.label}
                    {b.roundClip ? " (rclip)" : b.scissor ? " (clip)" : ""}
                    {b.fx ? " (fx)" : ""}
                  </div>
                </div>
              ))
            ) : (
              <div class="muted">Batch details available on native digitoyclient</div>
            )}
          </div>
        </div>
      )}
    </>
  );
}

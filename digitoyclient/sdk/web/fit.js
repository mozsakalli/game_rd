// Desktop Chrome icin FitProjection uyumu (native digitoyclient bunu C++'ta u_vp ile sifir maliyetle yapar).
if (!window.__digitoyNative) {
  const meta = document.querySelector('meta[name="design-size"]');
  const parts = meta && meta.content ? meta.content.toLowerCase().split('x') : null;
  if (parts && parts.length === 2) {
    const dw = Number(parts[0]);
    const dh = Number(parts[1]);
    if (dw > 0 && dh > 0) {
      const fit = () => {
        const s = Math.min(window.innerWidth / dw, window.innerHeight / dh);
        document.documentElement.style.zoom = String(s);
      };
      window.addEventListener('resize', fit);
      fit();
    }
  }
}

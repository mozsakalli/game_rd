// Web-only <model-viewer> shim (data-target="web" -> native .pak'a 0 bayt girer).
// Chrome, Edge, Firefox, Safari (macOS/iOS) icin sifir bagimlilikli WebGL2 glTF 2.0 (.glb) renderer.
(function () {
  if (typeof window === "undefined" || window.__digitoyNative || !window.customElements) return;
  if (customElements.get("model-viewer")) return;

  const VS = `#version 300 es
  precision highp float;
  layout(location=0) in vec3 a_pos;
  layout(location=1) in vec3 a_nrm;
  layout(location=2) in vec2 a_uv;
  uniform mat4 u_mvp;
  uniform mat4 u_model;
  out vec3 v_wnrm;
  out vec3 v_wpos;
  out vec2 v_uv;
  void main() {
    gl_Position = u_mvp * vec4(a_pos, 1.0);
    v_wpos = (u_model * vec4(a_pos, 1.0)).xyz;
    v_wnrm = normalize((u_model * vec4(a_nrm, 0.0)).xyz);
    v_uv = a_uv;
  }`;

  const FS = `#version 300 es
  precision highp float;
  uniform sampler2D u_tex;
  uniform vec4 u_baseColor;
  uniform vec4 u_lightDir;
  uniform vec4 u_camPos;
  in vec3 v_wnrm;
  in vec3 v_wpos;
  in vec2 v_uv;
  out vec4 frag_color;
  void main() {
    vec4 base = texture(u_tex, v_uv) * u_baseColor;
    vec3 N = normalize(v_wnrm);
    vec3 L = normalize(u_lightDir.xyz);
    vec3 V = normalize(u_camPos.xyz - v_wpos);
    float ndl = max(dot(N, L), 0.0);
    float hemi = 0.35 + 0.30 * (N.y * 0.5 + 0.5);
    vec3 H = normalize(L + V);
    float spec = pow(max(dot(N, H), 0.0), 28.0) * 0.55;
    float rim = pow(1.0 - max(dot(N, V), 0.0), 3.0) * u_lightDir.w;
    vec3 col = base.rgb * (hemi + ndl * 0.78) + vec3(1.0, 0.96, 0.85) * (spec + rim);
    frag_color = vec4(col, base.a);
  }`;

  function mul(a, b) {
    const r = new Float32Array(16);
    for (let c = 0; c < 4; c++)
      for (let row = 0; row < 4; row++)
        r[c * 4 + row] = a[row] * b[c * 4] + a[4 + row] * b[c * 4 + 1] + a[8 + row] * b[c * 4 + 2] + a[12 + row] * b[c * 4 + 3];
    return r;
  }
  function persp(fovDeg, asp, zn, zf) {
    const o = new Float32Array(16), f = 1 / Math.tan(fovDeg * 0.5 * Math.PI / 180);
    o[0] = f / Math.max(asp, 0.01); o[5] = f;
    o[10] = (zf + zn) / (zn - zf); o[11] = -1; o[14] = (2 * zf * zn) / (zn - zf);
    return o;
  }
  function lookAt(eye, tgt) {
    let fx = tgt[0] - eye[0], fy = tgt[1] - eye[1], fz = tgt[2] - eye[2];
    const fl = Math.hypot(fx, fy, fz) || 1; fx /= fl; fy /= fl; fz /= fl;
    let sx = -fz, sy = 0, sz = fx;
    const sl = Math.hypot(sx, sy, sz) || 1; sx /= sl; sy /= sl; sz /= sl;
    const ux = sy * fz - sz * fy, uy = sz * fx - sx * fz, uz = sx * fy - sy * fx;
    const o = new Float32Array(16);
    o[0] = sx; o[4] = sy; o[8] = sz;
    o[1] = ux; o[5] = uy; o[9] = uz;
    o[2] = -fx; o[6] = -fy; o[10] = -fz; o[15] = 1;
    o[12] = -(sx * eye[0] + sy * eye[1] + sz * eye[2]);
    o[13] = -(ux * eye[0] + uy * eye[1] + uz * eye[2]);
    o[14] = (fx * eye[0] + fy * eye[1] + fz * eye[2]);
    return o;
  }
  function rotY(r) { const o = new Float32Array(16), c = Math.cos(r), s = Math.sin(r); o[0]=c; o[5]=1; o[8]=s; o[2]=-s; o[10]=c; o[15]=1; return o; }
  function rotX(r) { const o = new Float32Array(16), c = Math.cos(r), s = Math.sin(r); o[0]=1; o[5]=c; o[9]=-s; o[6]=s; o[10]=c; o[15]=1; return o; }
  function scaleTr(sc, tx, ty, tz) { const o = new Float32Array(16); o[0]=sc; o[5]=sc; o[10]=sc; o[12]=tx; o[13]=ty; o[14]=tz; o[15]=1; return o; }

  function parseGlb(buf) {
    const dv = new DataView(buf);
    if (dv.getUint32(0, true) !== 0x46546C67) return null;
    let off = 12, json = null, bin = null;
    while (off + 8 <= buf.byteLength) {
      const len = dv.getUint32(off, true), typ = dv.getUint32(off + 4, true);
      off += 8;
      if (typ === 0x4E4F534A) json = JSON.parse(new TextDecoder().decode(new Uint8Array(buf, off, len)));
      else if (typ === 0x004E4942) bin = new Uint8Array(buf, off, len);
      off += len;
    }
    if (!json || !bin) return null;
    const readAcc = (idx) => {
      const acc = json.accessors[idx], bv = json.bufferViews[acc.bufferView];
      const base = bin.byteOffset + (bv.byteOffset || 0) + (acc.byteOffset || 0);
      const comps = acc.type === "VEC3" ? 3 : acc.type === "VEC2" ? 2 : 1;
      if (acc.componentType === 5126) return new Float32Array(bin.buffer, base, acc.count * comps);
      if (acc.componentType === 5125) return new Uint32Array(bin.buffer, base, acc.count * comps);
      if (acc.componentType === 5123) return new Uint16Array(bin.buffer, base, acc.count * comps);
      return null;
    };
    const minP = [1e9, 1e9, 1e9], maxP = [-1e9, -1e9, -1e9];
    const meshes = [];
    for (const m of (json.meshes || [])) {
      for (const pr of (m.primitives || [])) {
        const pos = readAcc(pr.attributes.POSITION);
        if (!pos) continue;
        const nrm = pr.attributes.NORMAL != null ? readAcc(pr.attributes.NORMAL) : null;
        const uv = pr.attributes.TEXCOORD_0 != null ? readAcc(pr.attributes.TEXCOORD_0) : null;
        const idxRaw = pr.indices != null ? readAcc(pr.indices) : null;
        const indices = idxRaw ? new Uint32Array(idxRaw) : Uint32Array.from({ length: pos.length / 3 }, (_, i) => i);
        for (let i = 0; i < pos.length; i += 3) {
          for (let k = 0; k < 3; k++) { minP[k] = Math.min(minP[k], pos[i + k]); maxP[k] = Math.max(maxP[k], pos[i + k]); }
        }
        const mat = pr.material != null && json.materials ? json.materials[pr.material] : null;
        const bc = (mat && mat.pbrMetallicRoughness && mat.pbrMetallicRoughness.baseColorFactor) || [1, 1, 1, 1];
        meshes.push({ pos, nrm, uv, indices, baseColor: bc });
      }
    }
    const center = [0.5 * (minP[0] + maxP[0]), 0.5 * (minP[1] + maxP[1]), 0.5 * (minP[2] + maxP[2])];
    const ext = Math.max(maxP[0] - minP[0], maxP[1] - minP[1], maxP[2] - minP[2]);
    return { meshes, center, normScale: ext > 1e-4 ? 1.8 / ext : 1 };
  }

  class ModelViewerEl extends HTMLElement {
    connectedCallback() {
      this.style.display = this.style.display || "block";
      this.style.overflow = "hidden";
      const cv = document.createElement("canvas");
      cv.style.width = "100%"; cv.style.height = "100%"; cv.style.display = "block";
      this.appendChild(cv);
      const gl = cv.getContext("webgl2", { alpha: true, antialias: true, premultipliedAlpha: false });
      if (!gl) return;
      const sh = (t, s) => { const o = gl.createShader(t); gl.shaderSource(o, s); gl.compileShader(o); return o; };
      const prog = gl.createProgram();
      gl.attachShader(prog, sh(gl.VERTEX_SHADER, VS));
      gl.attachShader(prog, sh(gl.FRAGMENT_SHADER, FS));
      gl.linkProgram(prog);
      const wTex = gl.createTexture();
      gl.bindTexture(gl.TEXTURE_2D, wTex);
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array([255, 255, 255, 255]));

      let model = null, gpuMeshes = [], raf = 0;
      const src = this.getAttribute("src");
      if (src) {
        fetch(src).then(r => r.arrayBuffer()).then(buf => {
          model = parseGlb(buf);
          if (!model) return;
          gpuMeshes = model.meshes.map(m => {
            const vao = gl.createVertexArray(); gl.bindVertexArray(vao);
            const bindAttr = (loc, arr, sz) => {
              const b = gl.createBuffer(); gl.bindBuffer(gl.ARRAY_BUFFER, b);
              gl.bufferData(gl.ARRAY_BUFFER, arr, gl.STATIC_DRAW);
              gl.enableVertexAttribArray(loc); gl.vertexAttribPointer(loc, sz, gl.FLOAT, false, 0, 0);
            };
            bindAttr(0, m.pos, 3);
            bindAttr(1, m.nrm || new Float32Array(m.pos.length), 3);
            bindAttr(2, m.uv || new Float32Array((m.pos.length / 3) * 2), 2);
            const ib = gl.createBuffer(); gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, ib);
            gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, m.indices, gl.STATIC_DRAW);
            return { vao, count: m.indices.length, baseColor: m.baseColor };
          });
        });
      }

      const start = performance.now();
      const draw = (now) => {
        if (!this.isConnected) return;
        const dpr = window.devicePixelRatio || 1;
        const w = Math.max(2, Math.round(cv.clientWidth * dpr)), h = Math.max(2, Math.round(cv.clientHeight * dpr));
        if (cv.width !== w || cv.height !== h) { cv.width = w; cv.height = h; }
        gl.viewport(0, 0, w, h);
        gl.clearColor(0, 0, 0, 0);
        gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
        if (model && gpuMeshes.length) {
          gl.enable(gl.DEPTH_TEST); gl.enable(gl.CULL_FACE);
          gl.useProgram(prog);
          const tSec = (now - start) * 0.001;
          let ry = this.hasAttribute("auto-rotate") ? tSec * 42 : 0;
          ry += parseFloat(this.getAttribute("rotation-y") || "0") || 0;
          const rx = parseFloat(this.getAttribute("rotation-x") || "0") || 0;
          const dist = Math.max(1.2, parseFloat(this.getAttribute("camera-distance") || "3.5") || 3.5);
          const eye = [0, 0.35, dist];
          const vp = mul(persp(38, w / h, 0.1, 50), lookAt(eye, [0, 0, 0]));
          const mNorm = scaleTr(model.normScale, -model.center[0] * model.normScale, -model.center[1] * model.normScale, -model.center[2] * model.normScale);
          const mMat = mul(mul(rotY(ry * Math.PI / 180), rotX(rx * Math.PI / 180)), mNorm);
          const mvp = mul(vp, mMat);
          gl.uniformMatrix4fv(gl.getUniformLocation(prog, "u_mvp"), false, mvp);
          gl.uniformMatrix4fv(gl.getUniformLocation(prog, "u_model"), false, mMat);
          gl.uniform4f(gl.getUniformLocation(prog, "u_lightDir"), 0.55, 0.85, 0.65, 0.42);
          gl.uniform4f(gl.getUniformLocation(prog, "u_camPos"), eye[0], eye[1], eye[2], 1);
          gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, wTex);
          for (const gm of gpuMeshes) {
            gl.uniform4fv(gl.getUniformLocation(prog, "u_baseColor"), gm.baseColor);
            gl.bindVertexArray(gm.vao);
            gl.drawElements(gl.TRIANGLES, gm.count, gl.UNSIGNED_INT, 0);
          }
        }
        raf = requestAnimationFrame(draw);
      };
      raf = requestAnimationFrame(draw);
      this._stop = () => cancelAnimationFrame(raf);
    }
    disconnectedCallback() { if (this._stop) this._stop(); }
  }
  customElements.define("model-viewer", ModelViewerEl);
})();

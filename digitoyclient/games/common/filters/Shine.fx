// Diyagonal parlama bandi (iki katmanli Gaussian: parlak beyaz cekirdek + yumusak halo).
// Batch'i bozmaz: tum parametreler per-instance (FXP) veya global (TIME).
//   FXP.x = periyot (saniye, 0 = 5.0; negatif = sagdan sola gecer; ilk %20 gecer, %80 bekler)
//   FXP.y = bant yari genisligi (0 = 0.20)
//   FXP.z = yogunluk (0 = kapali -> no-op)
//   FXP.w = egim (0 = dikey |, + = / sag-ustten sol-alta, - = \ sol-ustten sag-alta)
VEC4 fx(VEC4 c, VEC2 uv) {
  FLOAT period = FXP.x != 0.0 ? abs(FXP.x) : 5.0;
  FLOAT p = fract(TIME.z / period) * 5.0 - 0.5;
  FLOAT phase = FXP.x < 0.0 ? (1.0 - p) : p;
  FLOAT halfW = FXP.y > 0.0 ? FXP.y : 0.20;
  FLOAT d = (uv.x - uv.y * FXP.w + max(FXP.w, 0.0)) / (1.0 + abs(FXP.w)) - phase;
  FLOAT u = d / halfW;
  FLOAT u2 = u * u;
  FLOAT halo = exp(-3.5 * u2);
  FLOAT core = exp(-18.0 * u2);
  FLOAT w = SATURATE(halo * FXP.z * 0.55 + core * min(FXP.z * 2.0, 0.92));
  return VEC4(mix(c.rgb, VEC3(1.0, 1.0, 1.0), w), c.a);
}

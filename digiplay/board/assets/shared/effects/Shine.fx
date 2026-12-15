// Diyagonal parlama bandi. Batch'i bozmaz: tum parametreler per-instance (FXP)
// veya global (TIME); shader/pipeline degismez.
//   FXP.x = periyot (saniye, 0 = 5.0; dongunun ilk %20'sinde gecer, kalan %80 bekler)
//   FXP.y = bant yari genisligi (0 = 0.20)
//   FXP.z = yogunluk (0 = kapali -> no-op)
//   FXP.w = egim (uv.y'nin x'e katkisi; 0 = dikey bant)
VEC4 fx(VEC4 c, VEC2 uv) {
  FLOAT period = FXP.x > 0.0 ? FXP.x : 5.0;
  FLOAT phase = fract(TIME.z / period) * 5.0 - 0.5;
  FLOAT halfW = FXP.y > 0.0 ? FXP.y : 0.20;
  FLOAT d = (uv.x + uv.y * FXP.w) / (1.0 + abs(FXP.w)) - phase;
  FLOAT band = 1.0 - SATURATE(abs(d) / halfW);
  band = band * band * FXP.z;
  return VEC4(c.rgb + band * c.a, c.a);
}

// Hareketli egik seritler (Stripe). Batch'i bozmaz: tum parametreler per-instance (FXP) veya global (TIME).
//   FXP.x = hiz (periyot/saniye, 0 = 1.0)
//   FXP.y = tekrar sayisi (kutu boyunca bant adedi, 0 = 6.0)
//   FXP.z = yogunluk (0 = kapali -> no-op)
//   FXP.w = egim (uv.y'nin x'e katkisi; 0 = dikey serit, 1 = 45 derece)
VEC4 fx(VEC4 c, VEC2 uv) {
  FLOAT speed = FXP.x != 0.0 ? FXP.x : 1.0;
  FLOAT count = FXP.y > 0.0 ? FXP.y : 6.0;
  FLOAT p = (uv.x + uv.y * FXP.w) * count - TIME.x * speed;
  FLOAT f = abs(fract(p) - 0.5);
  FLOAT e = max(FWIDTH(p) * 0.75, 0.02);
  FLOAT band = 1.0 - smoothstep(0.25 - e, 0.25 + e, f);
  return VEC4(c.rgb + band * FXP.z * c.a, c.a);
}

// Nefes alan parlaklik (Pulse). Batch'i bozmaz: tum parametreler per-instance (FXP) veya global (TIME).
//   FXP.x = periyot (saniye, 0 = 2.0)
//   FXP.y = yogunluk (0 = kapali -> no-op)
//   FXP.z = aktif oran (0 = 1.0 kesintisiz; 0.5 = dongunun ilk yarisinda nefes alir, kalaninda bekler)
//   FXP.w = faz kaymasi (0..1)
VEC4 fx(VEC4 c, VEC2 uv) {
  FLOAT period = FXP.x > 0.0 ? FXP.x : 2.0;
  FLOAT active = FXP.z > 0.0 ? SATURATE(FXP.z) : 1.0;
  FLOAT u = fract(TIME.x / period + FXP.w) / active;
  FLOAT wave = u <= 1.0 ? (0.5 - 0.5 * cos(u * 6.2831853)) : 0.0;
  FLOAT add = wave * FXP.y * c.a;
  return VEC4(c.rgb + add, c.a);
}

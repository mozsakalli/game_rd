using Unity.Mathematics;
using ClothCore.Data;

namespace ClothCore.Arrangement
{
    /// <summary>
    /// 2D kalıp panellerini simülasyon başlangıcında avatarın etrafındaki
    /// kaba 3D silindir yüzeylerine sarar (poke-through olmadan dikişe hazır konum).
    /// </summary>
    public static class ArrangementMapper
    {
        /// <summary>
        /// Bir 2D panel noktasını avatarın ön (+Z) veya arka (-Z) silindir yayına yerleştirir.
        /// </summary>
        public static float3 MapTo3D(PatternPanel panel, float2 uv, float2 boundsMin, float2 boundsMax)
        {
            float width = math.max(0.05f, boundsMax.x - boundsMin.x);
            float centerX = 0.5f * (boundsMin.x + boundsMax.x);
            float relX = uv.x - centerX;
            float relY = uv.y - boundsMin.y;

            // Yarım daireyi aşmayacak şekilde silindir açısı hesapla
            float maxArcAngle = math.PI * 0.46f * panel.arrangeWrapFraction;
            float rawAngle = relX / math.max(0.05f, panel.arrangeRadius);
            float angle = math.clamp(rawAngle, -maxArcAngle, maxArcAngle);

            // Geniş panellerde (ör. büzgülü etek) yay dolunca yarıçapı hafif açarak iç içe geçmeyi önle
            float excess = math.max(0f, math.abs(rawAngle) - maxArcAngle);
            float r = panel.arrangeRadius + excess * 0.04f;

            // Front (+Z): x sağa (+X), Back (-Z): x sola (-X)
            float x = math.sin(angle) * r;
            float z = math.cos(angle) * r;
            if (panel.side == ArrangementSide.Back)
            {
                x = -x;
                z = -z;
            }

            // Gövde ön-arka elipsi (manken Z ekseninde X'ten biraz daha ince)
            z *= 0.85f;
            float y = panel.arrangeYBottom + relY;

            return new float3(x, y, z);
        }
    }
}

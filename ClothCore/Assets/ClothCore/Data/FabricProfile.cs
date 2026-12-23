using System;
using Unity.Mathematics;

namespace ClothCore.Data
{
    public enum FabricPreset
    {
        Silk = 0,
        Denim = 1,
        Tulle = 2
    }

    /// <summary>
    /// Kumaş mekanik ve görsel fizik parametreleri.
    /// XPBD compliance değeri küçüldükçe kumaş sertleşir (0 = tam rijit).
    /// </summary>
    [Serializable]
    public struct FabricProfile
    {
        public string name;
        public float stretchCompliance;   // Esneme yumuşaklığı (m/N)
        public float bendCompliance;      // Bükülme yumuşaklığı (ipek yüksek, denim düşük)
        public float density;             // Alan yoğunluğu (kg/m^2)
        public float airDrag;             // Hava direnci (normal yönünde)
        public float friction;            // Avatar yüzey sürtünmesi [0..1]
        public float thickness;           // Çarpışma ofset kalınlığı (m)
        public float damping;             // Hız sönümleme [0..1]
        public float4 baseColor;          // Varsayılan kumaş rengi
        public float sheen;               // Kumaş parıltı/sheen katsayısı

        public static FabricProfile FromPreset(FabricPreset preset)
        {
            switch (preset)
            {
                case FabricPreset.Denim:
                    return new FabricProfile
                    {
                        name = "Denim",
                        stretchCompliance = 1e-7f,
                        bendCompliance = 0.015f,
                        density = 0.42f,
                        airDrag = 0.12f,
                        friction = 0.72f,
                        thickness = 0.008f,
                        damping = 0.018f,
                        baseColor = new float4(0.16f, 0.27f, 0.46f, 1f),
                        sheen = 0.12f
                    };
                case FabricPreset.Tulle:
                    return new FabricProfile
                    {
                        name = "Tulle",
                        stretchCompliance = 2e-6f,
                        bendCompliance = 0.35f,
                        density = 0.05f,
                        airDrag = 0.75f,
                        friction = 0.30f,
                        thickness = 0.006f,
                        damping = 0.025f,
                        baseColor = new float4(0.95f, 0.76f, 0.85f, 0.90f),
                        sheen = 0.45f
                    };
                case FabricPreset.Silk:
                default:
                    return new FabricProfile
                    {
                        name = "Silk",
                        stretchCompliance = 5e-7f,
                        bendCompliance = 2.0f,
                        density = 0.11f,
                        airDrag = 0.45f,
                        friction = 0.45f,
                        thickness = 0.005f,
                        damping = 0.015f,
                        baseColor = new float4(0.78f, 0.14f, 0.24f, 1f),
                        sheen = 0.75f
                    };
            }
        }
    }
}

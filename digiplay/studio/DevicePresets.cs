namespace Digiplay.Studio;

public readonly struct DevicePreset
{
    public readonly string Name;
    public readonly int Width;  // 0 = Free (pencere boyutunu izle)
    public readonly int Height;

    public DevicePreset(string name, int width, int height)
    {
        Name = name;
        Width = width;
        Height = height;
    }

    public bool IsFree => Width <= 0 || Height <= 0;

    public void Resolve(bool portrait, float windowW, float windowH, out float w, out float h)
    {
        if (IsFree)
        {
            w = windowW;
            h = windowH;
            return;
        }
        bool isNatPortrait = Height > Width;
        if (portrait == isNatPortrait) { w = Width; h = Height; }
        else { w = Height; h = Width; }
    }
}

public static class DevicePresets
{
    public static readonly DevicePreset[] All =
    {
        new("Free", 0, 0),
        new("HD 16:9", 1280, 720),
        new("iPhone 15 Pro", 393, 852),
        new("iPhone SE", 375, 667),
        new("iPad", 1024, 768)
    };

    public static int FindIndex(string name)
    {
        if (string.IsNullOrEmpty(name)) return 0;
        for (int i = 0; i < All.Length; i++)
            if (string.Equals(All[i].Name, name, System.StringComparison.OrdinalIgnoreCase))
                return i;
        return 0;
    }
}

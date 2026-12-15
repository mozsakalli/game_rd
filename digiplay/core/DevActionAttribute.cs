using System;

namespace Digiplay;

// Gelistirme ortaminda (Web Studio / DevRpc) sahnedeki gercek akis/model durumlarini
// tek tikla tetiklemek icin metot isaretleyici. AOT release build'de cagrilmaz (0 maliyet).
[AttributeUsage(AttributeTargets.Method, Inherited = true)]
public sealed class DevActionAttribute : Attribute
{
    public readonly string Label;
    public DevActionAttribute(string label = null) => Label = label;
}

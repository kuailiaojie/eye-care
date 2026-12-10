using System;

namespace EyeCare.Services;

/// <summary>纯 Gamma 曲线计算；显示器原始 ICC 曲线的读取、恢复归各后端所有。</summary>
public static class GammaRampCurve
{
    public static ushort[] Build(ushort[]? original, double r, double g, double b)
    {
        var ramp = new ushort[256 * 3];
        bool useOriginal = original != null && original.Length == ramp.Length && original[255] > 0;
        for (int i = 0; i < 256; i++)
        {
            double baseR = useOriginal ? original![i] : i * 257.0;
            double baseG = useOriginal ? original![256 + i] : i * 257.0;
            double baseB = useOriginal ? original![512 + i] : i * 257.0;
            ramp[i] = (ushort)Math.Clamp((int)Math.Round(baseR * r), 0, 65535);
            ramp[256 + i] = (ushort)Math.Clamp((int)Math.Round(baseG * g), 0, 65535);
            ramp[512 + i] = (ushort)Math.Clamp((int)Math.Round(baseB * b), 0, 65535);
        }
        return ramp;
    }

    public static ushort[] CreateLinear() => Build(null, 1.0, 1.0, 1.0);
}

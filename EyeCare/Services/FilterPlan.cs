using System;
using EyeCare.Models;

namespace EyeCare.Services;

/// <summary>同一时刻的滤镜输出快照。后端只负责应用，不再读取全局设置或环境。</summary>
public readonly record struct FilterPlan(
    byte OverlayBlueAlpha,
    byte OverlayDimAlpha,
    bool GammaEnabled,
    double GammaRed,
    double GammaGreen,
    double GammaBlue,
    bool UseHardwareBrightness,
    double HardwareBrightness,
    bool SmoothTransition)
{
    public static FilterPlan Create(AppSettings settings, bool fullscreenActive, bool bypassActive, DateTime? now = null)
    {
        bool paused = settings.PauseOnFullscreen && fullscreenActive;
        bool blueEnabled = settings.BlueLightEnabled && !paused &&
            !(settings.AppBypassEnabled && bypassActive);
        int kelvin = Math.Clamp(DayNightSchedule.GetEffectiveColorTemperature(settings, now), 1000, 10000);

        // 保留 Overlay 的末端 alpha 截断，不能用 Gamma 的强度截断改变存量设置行为。
        double temperatureFactor = kelvin <= 6500
            ? 1.0 - (kelvin - 1000.0) / 5500.0 * 0.75
            : 0.25 - (kelvin - 6500.0) / 3500.0 * 0.25;
        byte blueAlpha = blueEnabled && settings.FilterMode == FilterMode.Overlay
            ? (byte)Math.Clamp(temperatureFactor * settings.FilterStrength * 255.0, 0, 255)
            : (byte)0;
        byte dimAlpha = settings.BrightnessEnabled && !paused
            ? (byte)Math.Clamp((1.0 - settings.Brightness) * 255.0, 0, 255)
            : (byte)0;

        bool gammaEnabled = blueEnabled && settings.FilterMode == FilterMode.GammaRamp;
        double r = 1.0, g = 1.0, b = 1.0;
        if (gammaEnabled)
        {
            // Tanner Helland 黑体近似。保留既有通道归一化、强度插值与最低倍率。
            double t = kelvin / 100.0;
            double red = t <= 66 ? 255.0 : 329.698727446 * Math.Pow(t - 60, -0.1332047592);
            double green = t <= 66
                ? 99.4708025861 * Math.Log(t) - 161.1195681661
                : 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
            double blue = t > 66 ? 255.0
                : t <= 19 ? 0.0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
            double strength = Math.Clamp(settings.FilterStrength, 0.0, 1.0);
            r = 1.0 - (1.0 - Math.Clamp(red / 255.0, 0.05, 1.0)) * strength;
            g = 1.0 - (1.0 - Math.Clamp(green / 255.0, 0.05, 1.0)) * strength;
            b = 1.0 - (1.0 - Math.Clamp(blue / 255.0, 0.05, 1.0)) * strength;
        }

        return new FilterPlan(blueAlpha, dimAlpha, gammaEnabled, r, g, b,
            settings.DdcCiBrightnessEnabled && settings.BrightnessEnabled && !paused,
            settings.Brightness, settings.SmoothTransitionEnabled);
    }
}

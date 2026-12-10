using System.Text.Json;
using System.Text.Json.Serialization;
using EyeCare.Models;
using EyeCare.Services;

int failed = 0;
int passed = 0;
void Test(string name, Action body)
{
    try { body(); passed++; Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"FAIL {name}: {ex.GetBaseException().Message}"); }
}
void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"expected {expected}, actual {actual}");
}
void Near(double expected, double actual, double tolerance = 0.000001)
{
    if (!double.IsFinite(actual) || Math.Abs(expected - actual) > tolerance)
        throw new InvalidOperationException($"expected {expected} ± {tolerance}, actual {actual}");
}

FilterPlan Plan(AppSettings s, bool fullscreen = false, bool bypass = false, DateTime? now = null)
    => FilterPlan.Create(s, fullscreen, bypass, now ?? new DateTime(2026, 12, 10, 12, 0, 0));
ushort[] Ramp(ushort[]? original, double r, double g, double b)
    => GammaRampCurve.Build(original, r, g, b);

Test("叠加层模式只生成琥珀遮罩，不启用 Gamma", () =>
{
    var s = new AppSettings { ColorTemperature = 4500, FilterStrength = 0.5, BrightnessEnabled = true, Brightness = 0.85 };
    var p = Plan(s);
    Equal((byte)66, (byte)p.OverlayBlueAlpha);
    Equal((byte)38, (byte)p.OverlayDimAlpha);
    Equal(false, (bool)p.GammaEnabled);
    Near(1.0, (double)p.GammaRed);
    Near(1.0, (double)p.GammaGreen);
    Near(1.0, (double)p.GammaBlue);
    Equal(true, (bool)p.UseHardwareBrightness);
    Near(0.85, (double)p.HardwareBrightness);
});
Test("Gamma 模式只生成通道衰减，软件亮度仍独立", () =>
{
    var p = Plan(new AppSettings { FilterMode = FilterMode.GammaRamp, ColorTemperature = 1000, FilterStrength = 1.0, BrightnessEnabled = true, Brightness = 0.5 });
    Equal((byte)0, (byte)p.OverlayBlueAlpha);
    Equal((byte)127, (byte)p.OverlayDimAlpha);
    Equal(true, (bool)p.GammaEnabled);
    Near(1.0, (double)p.GammaRed);
    Near(0.2663545845364998, (double)p.GammaGreen);
    Near(0.05, (double)p.GammaBlue);
});
Test("全屏暂停蓝光、软件亮度与硬件背光", () =>
{
    foreach (var mode in new[] { FilterMode.Overlay, FilterMode.GammaRamp })
    {
        var p = Plan(new AppSettings { FilterMode = mode, BrightnessEnabled = true, DdcCiBrightnessEnabled = true }, fullscreen: true);
        Equal((byte)0, (byte)p.OverlayBlueAlpha);
        Equal((byte)0, (byte)p.OverlayDimAlpha);
        Equal(false, (bool)p.GammaEnabled);
        Equal(false, (bool)p.UseHardwareBrightness);
    }
});
Test("关闭全屏暂停后全屏不阻止过滤", () =>
{
    var p = Plan(new AppSettings { PauseOnFullscreen = false }, fullscreen: true);
    Equal((byte)66, (byte)p.OverlayBlueAlpha);
});
Test("应用避让仅暂停蓝光，不暂停亮度", () =>
{
    foreach (var mode in new[] { FilterMode.Overlay, FilterMode.GammaRamp })
    {
        var p = Plan(new AppSettings { FilterMode = mode, BrightnessEnabled = true }, bypass: true);
        Equal((byte)0, (byte)p.OverlayBlueAlpha);
        Equal((byte)38, (byte)p.OverlayDimAlpha);
        Equal(false, (bool)p.GammaEnabled);
    }
});
Test("关闭白名单设置后前台命中不绕过过滤", () =>
{
    var p = Plan(new AppSettings { AppBypassEnabled = false }, bypass: true);
    Equal((byte)66, (byte)p.OverlayBlueAlpha);
});
Test("关闭蓝光不会关闭独立亮度", () =>
{
    var p = Plan(new AppSettings { BlueLightEnabled = false, BrightnessEnabled = true });
    Equal((byte)0, (byte)p.OverlayBlueAlpha);
    Equal(false, (bool)p.GammaEnabled);
    Equal((byte)38, (byte)p.OverlayDimAlpha);
});
Test("硬件背光只有功能和亮度开关同时开启才应用", () =>
{
    var disabled = Plan(new AppSettings { BrightnessEnabled = false });
    Equal(false, (bool)disabled.UseHardwareBrightness);
    var softwareOnly = Plan(new AppSettings { BrightnessEnabled = true, DdcCiBrightnessEnabled = false });
    Equal(false, (bool)softwareOnly.UseHardwareBrightness);
    Equal((byte)38, (byte)softwareOnly.OverlayDimAlpha);
});
Test("Overlay 保留末端 alpha 截断而非提前截断强度", () =>
{
    var p = Plan(new AppSettings { ColorTemperature = 6500, FilterStrength = 2.0, BrightnessEnabled = true, Brightness = -1 });
    Equal((byte)127, (byte)p.OverlayBlueAlpha);
    Equal((byte)255, (byte)p.OverlayDimAlpha);
});
Test("Gamma 强度在插值前限定为零至一", () =>
{
    var zero = Plan(new AppSettings { FilterMode = FilterMode.GammaRamp, FilterStrength = -1 });
    Near(1, (double)zero.GammaBlue);
    Equal(true, (bool)zero.GammaEnabled);
    var full = Plan(new AppSettings { FilterMode = FilterMode.GammaRamp, ColorTemperature = 1000, FilterStrength = 2 });
    Near(0.05, (double)full.GammaBlue);
});
Test("色温两端均安全截断", () =>
{
    var warm = Plan(new AppSettings { ColorTemperature = -100, FilterStrength = 1 });
    var cold = Plan(new AppSettings { ColorTemperature = 20000, FilterStrength = 1 });
    Equal((byte)255, (byte)warm.OverlayBlueAlpha);
    Equal((byte)0, (byte)cold.OverlayBlueAlpha);
});
Test("昼夜过渡对两个后端使用同一有效色温", () =>
{
    var s = new AppSettings { AutoDayNight = true, DayColorTemperature = 6500, NightColorTemperature = 3500, FilterStrength = 1 };
    var day = Plan(s, now: new DateTime(2026, 12, 10, 12, 0, 0));
    var night = Plan(s, now: new DateTime(2026, 12, 10, 23, 0, 0));
    var sunset = Plan(s, now: new DateTime(2026, 12, 10, 17, 30, 0));
    Equal((byte)63, (byte)day.OverlayBlueAlpha);
    Equal((byte)168, (byte)night.OverlayBlueAlpha);
    Equal((byte)115, (byte)sunset.OverlayBlueAlpha);
    s.FilterMode = FilterMode.GammaRamp;
    var gamma = Plan(s, now: new DateTime(2026, 12, 10, 23, 0, 0));
    Near(0.552, (double)gamma.GammaBlue, 0.001);
});
Test("策略为值快照，后续设置变化不改写已生成输出", () =>
{
    var s = new AppSettings();
    var before = Plan(s);
    s.BlueLightEnabled = false;
    s.SmoothTransitionEnabled = false;
    Equal((byte)66, (byte)before.OverlayBlueAlpha);
    Equal(true, (bool)before.SmoothTransition);
});
Test("Gamma 基于 ICC 曲线缩放且不修改原数组", () =>
{
    var original = new ushort[768];
    original[128] = 30000;
    original[255] = 60000;
    original[384] = 20000;
    original[640] = 10000;
    var ramp = Ramp(original, 0.5, 0.25, 0.1);
    Equal(768, ramp.Length);
    Equal((ushort)15000, ramp[128]);
    Equal((ushort)5000, ramp[384]);
    Equal((ushort)1000, ramp[640]);
    Equal((ushort)30000, original[128]);
});
Test("Gamma 缺失或无效原曲线使用线性回退", () =>
{
    foreach (ushort[]? original in new ushort[]?[] { null, new ushort[3], new ushort[768] })
    {
        var ramp = Ramp(original, 1, 0.5, 0.25);
        Equal((ushort)0, ramp[0]);
        Equal((ushort)32896, ramp[128]);
        Equal((ushort)32768, ramp[511]);
        Equal((ushort)16384, ramp[767]);
    }
});
Test("Gamma 曲线缩放限制 ushort 输出并使用银行家舍入", () =>
{
    var ramp = Ramp(null, 2, -1, 0.5);
    Equal((ushort)65535, ramp[255]);
    Equal((ushort)0, ramp[511]);
    Equal((ushort)128, ramp[513]);
});
Test("标准 Gamma 曲线的全部通道均线性且端点正确", () =>
{
    var ramp = GammaRampCurve.CreateLinear();
    Equal(768, ramp.Length);
    Equal((ushort)0, ramp[0]);
    Equal((ushort)65535, ramp[255]);
    Equal((ushort)32896, ramp[384]);
    Equal((ushort)65535, ramp[767]);
});

// 既有行为基线：真实生产时间表及 JSON 字符串枚举契约。
Test("昼夜边界与过渡值保持兼容", () =>
{
    var s = new AppSettings { AutoDayNight = true, DayColorTemperature = 6500, NightColorTemperature = 3500 };
    foreach (var row in new[] { (5, 59, 3500), (6, 0, 3500), (6, 30, 5000), (7, 0, 6500), (17, 0, 6500), (17, 30, 5000), (18, 0, 3500) })
        Equal(row.Item3, DayNightSchedule.GetEffectiveColorTemperature(s, new DateTime(2026, 12, 10, row.Item1, row.Item2, 0)));
});
Test("存量 JSON 的字符串枚举与未实现兼容字段保持可读", () =>
{
    var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
    var s = JsonSerializer.Deserialize<AppSettings>("{\"FilterMode\":\"GammaRamp\",\"CurrentProfile\":\"Custom\",\"AutoBrightness\":true,\"WorkIntervalMinutes\":180}", options)!;
    Equal(FilterMode.GammaRamp, s.FilterMode);
    Equal(SceneProfile.Custom, s.CurrentProfile);
    Equal(true, s.AutoBrightness);
    Equal(180, s.WorkIntervalMinutes);
});

Console.WriteLine($"Behavior tests: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

using System.Reflection;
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

Test("休息状态：关闭提醒优先显示关闭，即使计时器仍保留休息状态", () =>
{
    var status = BreakStatusSnapshot.Create(
        new AppSettings { BreakReminderEnabled = false },
        elapsedWorkSeconds: 42, remainingBreakSeconds: 12, onBreak: true,
        fullscreenActive: true, userAway: true);
    Equal(BreakRunState.Disabled, status.State);
    Equal(true, status.IsOnBreak);
    Equal(42, status.ElapsedWorkSeconds);
    Equal(0, status.ProgressPercent);
    Equal(12, status.RemainingBreakSeconds);
});
Test("休息状态：进行中的休息优先于全屏与离开状态", () =>
{
    var status = BreakStatusSnapshot.Create(new AppSettings(), 40, 17, onBreak: true,
        fullscreenActive: true, userAway: true);
    Equal(BreakRunState.OnBreak, status.State);
    Equal(100, status.ProgressPercent);
    Equal(17, status.RemainingBreakSeconds);
});
Test("休息状态：全屏暂停保留已工作时间且进度归零", () =>
{
    var status = BreakStatusSnapshot.Create(new AppSettings { WorkIntervalMinutes = 1 }, 30, 0,
        onBreak: false, fullscreenActive: true, userAway: false);
    Equal(BreakRunState.PausedFullscreen, status.State);
    Equal(30, status.ElapsedWorkSeconds);
    Equal(60, status.WorkIntervalSeconds);
    Equal(0, status.ProgressPercent);
});
Test("休息状态：关闭全屏暂停设置时继续按工作进度显示", () =>
{
    var status = BreakStatusSnapshot.Create(new AppSettings { PauseOnFullscreen = false, WorkIntervalMinutes = 1 }, 30, 0,
        onBreak: false, fullscreenActive: true, userAway: false);
    Equal(BreakRunState.Working, status.State);
    Equal(50, status.ProgressPercent);
});
Test("休息状态：智能暂停仅在开启时响应离开事实", () =>
{
    var paused = BreakStatusSnapshot.Create(new AppSettings { SmartPause = true }, 10, 0,
        onBreak: false, fullscreenActive: false, userAway: true);
    var working = BreakStatusSnapshot.Create(new AppSettings { SmartPause = false }, 10, 0,
        onBreak: false, fullscreenActive: false, userAway: true);
    Equal(BreakRunState.PausedAway, paused.State);
    Equal(BreakRunState.Working, working.State);
});
Test("休息状态：工作进度按目标间隔截断到零至百", () =>
{
    var negative = BreakStatusSnapshot.Create(new AppSettings { WorkIntervalMinutes = 1 }, -5, 0,
        onBreak: false, fullscreenActive: false, userAway: false);
    var over = BreakStatusSnapshot.Create(new AppSettings { WorkIntervalMinutes = 1 }, 90, 0,
        onBreak: false, fullscreenActive: false, userAway: false);
    Equal(0, negative.ElapsedWorkSeconds);
    Equal(0, negative.ProgressPercent);
    Equal(100, over.ProgressPercent);
});

Test("休息状态：全屏优先于离开，快照不随后续设置改变", () =>
{
    var settings = new AppSettings { WorkIntervalMinutes = 1 };
    var status = BreakStatusSnapshot.Create(settings, 30, -1, onBreak: false,
        fullscreenActive: true, userAway: true);
    settings.PauseOnFullscreen = false;
    settings.WorkIntervalMinutes = 2;
    Equal(BreakRunState.PausedFullscreen, status.State);
    Equal(false, status.IsOnBreak);
    Equal(60, status.WorkIntervalSeconds);
    Equal(0, status.RemainingBreakSeconds);
});

// 同步调用真实 Timer 回调，避免等待墙钟或为测试新增生产入口；不启动 Timer 或写入用户设置。
void TickSeconds(BreakReminderService service, int seconds = 1)
{
    var tick = typeof(BreakReminderService).GetMethod("Tick", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("找不到休息计时回调");
    for (int i = 0; i < seconds; i++)
        tick.Invoke(service, new object?[] { null });
}

Test("休息服务：工作、预告、短休息完成与统计事件形成完整周期", () =>
{
    var settings = new SettingsService();
    settings.Data.WorkIntervalMinutes = 1;
    settings.Data.ShortBreakSeconds = 5;
    settings.Data.LongBreakEnabled = false;
    using var service = new BreakReminderService(settings, () => false, () => false);
    int workTicks = 0, notices = 0, minutes = 0, completed = 0, started = 0, updates = 0;
    bool? finished = null;
    var countdown = new List<int>();
    service.WorkTick += (elapsed, interval) => { workTicks++; Equal(60, interval); Equal(workTicks, elapsed); };
    service.PreBreakNotice += seconds => { notices++; Equal(30, seconds); };
    service.MinuteWorked += () => minutes++;
    service.BreakStarted += isLong => { started++; Equal(false, isLong); };
    service.BreakTick += countdown.Add;
    service.BreakCompleted += () => completed++;
    service.BreakFinished += value => finished = value;
    service.StatusChanged += status => { updates++; Equal(service.GetStatusSnapshot(), status); };

    TickSeconds(service, 60);
    Equal(60, workTicks);
    Equal(1, notices);
    Equal(1, minutes);
    Equal(1, started);
    Equal(BreakRunState.OnBreak, service.GetStatusSnapshot().State);
    Equal(5, service.GetStatusSnapshot().RemainingBreakSeconds);
    TickSeconds(service, 5);
    Equal("4,3,2,1,0", string.Join(",", countdown));
    Equal(1, completed);
    Equal(true, finished);
    Equal(65, updates);
    Equal(BreakRunState.Working, service.GetStatusSnapshot().State);
    Equal(0, service.ElapsedWorkSeconds);
});
Test("休息服务：提醒关闭时快照不读取全屏或 idle 环境", () =>
{
    var settings = new SettingsService();
    settings.Data.BreakReminderEnabled = false;
    int fullscreenReads = 0, idleReads = 0;
    using var service = new BreakReminderService(settings,
        () => { fullscreenReads++; return true; },
        () => { idleReads++; return true; });
    Equal(BreakRunState.Disabled, service.GetStatusSnapshot().State);
    Equal(0, fullscreenReads);
    Equal(0, idleReads);
});
Test("休息服务：暂停仍通知状态，恢复后沿用已有工作计时", () =>
{
    var settings = new SettingsService();
    bool fullscreen = false, away = false;
    using var service = new BreakReminderService(settings, () => fullscreen, () => away);
    var updates = new List<BreakStatusSnapshot>();
    service.StatusChanged += updates.Add;
    TickSeconds(service);
    fullscreen = away = true;
    TickSeconds(service);
    Equal(BreakRunState.PausedFullscreen, updates[^1].State);
    Equal(1, updates[^1].ElapsedWorkSeconds);
    fullscreen = false;
    TickSeconds(service);
    Equal(BreakRunState.PausedAway, updates[^1].State);
    Equal(1, updates[^1].ElapsedWorkSeconds);
    settings.Data.SmartPause = false;
    TickSeconds(service);
    Equal(BreakRunState.Working, updates[^1].State);
    Equal(2, updates[^1].ElapsedWorkSeconds);
    settings.Data.BreakReminderEnabled = false;
    TickSeconds(service);
    Equal(BreakRunState.Disabled, updates[^1].State);
    Equal(2, updates[^1].ElapsedWorkSeconds);
    settings.Data.BreakReminderEnabled = true;
    TickSeconds(service);
    Equal(3, updates[^1].ElapsedWorkSeconds);
    Equal(6, updates.Count);
});
Test("休息服务：手动休息跨全屏与提醒关闭继续，跳过只通知一次", () =>
{
    var settings = new SettingsService();
    settings.Data.ShortBreakSeconds = 10;
    using var service = new BreakReminderService(settings, () => true, () => true);
    int updates = 0, skipped = 0, completed = 0;
    bool? finished = null;
    service.StatusChanged += _ => updates++;
    service.BreakSkipped += () => skipped++;
    service.BreakCompleted += () => completed++;
    service.BreakFinished += value => finished = value;
    service.StartBreakNow();
    Equal(BreakRunState.OnBreak, service.GetStatusSnapshot().State);
    Equal(1, updates);
    TickSeconds(service);
    Equal(9, service.GetStatusSnapshot().RemainingBreakSeconds);
    settings.Data.BreakReminderEnabled = false;
    TickSeconds(service);
    var disabled = service.GetStatusSnapshot();
    Equal(BreakRunState.Disabled, disabled.State);
    Equal(true, disabled.IsOnBreak);
    Equal(8, disabled.RemainingBreakSeconds);
    settings.Data.BreakReminderEnabled = true;
    TickSeconds(service);
    Equal(7, service.GetStatusSnapshot().RemainingBreakSeconds);
    service.SkipBreak();
    Equal(false, service.IsOnBreak);
    Equal(0, service.GetStatusSnapshot().RemainingBreakSeconds);
    Equal(1, skipped);
    Equal(0, completed);
    Equal(false, finished);
    Equal(5, updates);
    service.SkipBreak();
    Equal(1, skipped);
    Equal(5, updates);
});
Test("休息服务：推迟与重置即时发布，休息期间推迟不生效", () =>
{
    var settings = new SettingsService();
    using var service = new BreakReminderService(settings, () => false, () => false);
    TickSeconds(service, 90);
    var updates = new List<BreakStatusSnapshot>();
    service.StatusChanged += updates.Add;
    service.SnoozeWork(1);
    Equal(30, updates[^1].ElapsedWorkSeconds);
    service.SnoozeWork(1);
    Equal(0, updates[^1].ElapsedWorkSeconds);
    TickSeconds(service);
    service.ResetWorkTimer();
    Equal(0, updates[^1].ElapsedWorkSeconds);
    service.StartBreakNow();
    int beforeSnooze = updates.Count;
    service.SnoozeWork(1);
    Equal(beforeSnooze, updates.Count);
    Equal(true, service.IsOnBreak);
});
Test("休息服务：长休息按累计工作触发并重置长周期", () =>
{
    var settings = new SettingsService();
    settings.Data.WorkIntervalMinutes = 1;
    settings.Data.ShortBreakSeconds = 5;
    settings.Data.LongBreakIntervalMinutes = 2;
    settings.Data.LongBreakSeconds = 7;
    using var service = new BreakReminderService(settings, () => false, () => false);
    var started = new List<bool>();
    service.BreakStarted += started.Add;
    TickSeconds(service, 60);
    Equal(5, service.GetStatusSnapshot().RemainingBreakSeconds);
    TickSeconds(service, 5);
    TickSeconds(service, 60);
    Equal(7, service.GetStatusSnapshot().RemainingBreakSeconds);
    TickSeconds(service, 7);
    TickSeconds(service, 60);
    Equal("False,True,False", string.Join(",", started));
    Equal(5, service.GetStatusSnapshot().RemainingBreakSeconds);
});

Test("亮度开关：显式启用时将近原始亮度调整到可见的 85%", () =>
{
    foreach (double brightness in new[] { 0.999, 1.0, 1.2 })
    {
        var settings = new AppSettings { Brightness = brightness };
        settings.SetBrightnessEnabled(true);
        Equal(true, settings.BrightnessEnabled);
        Near(0.85, settings.Brightness);
    }
});
Test("亮度开关：启用时保留阈值以下的自定义值", () =>
{
    foreach (double brightness in new[] { -0.1, 0.0, 0.2, 0.85, 0.998999 })
    {
        var settings = new AppSettings { Brightness = brightness };
        settings.SetBrightnessEnabled(true);
        Equal(true, settings.BrightnessEnabled);
        Near(brightness, settings.Brightness);
    }
});
Test("亮度开关：禁用不改写保存的亮度", () =>
{
    foreach (double brightness in new[] { 0.5, 0.999, 1.0 })
    {
        var settings = new AppSettings { BrightnessEnabled = true, Brightness = brightness };
        settings.SetBrightnessEnabled(false);
        Equal(false, settings.BrightnessEnabled);
        Near(brightness, settings.Brightness);
    }
});
Test("亮度开关：只改变亮度开关和必要的亮度值", () =>
{
    var settings = new AppSettings
    {
        Brightness = 1.0,
        CurrentProfile = SceneProfile.Original,
        BlueLightEnabled = false,
        ColorTemperature = 6500,
        BreakReminderEnabled = false,
        DdcCiBrightnessEnabled = false
    };
    settings.SetBrightnessEnabled(true);
    Equal(SceneProfile.Original, settings.CurrentProfile);
    Equal(false, settings.BlueLightEnabled);
    Equal(6500, settings.ColorTemperature);
    Equal(false, settings.BreakReminderEnabled);
    Equal(false, settings.DdcCiBrightnessEnabled);
});
Test("亮度开关：原色预设保留 100%，下次显式启用才使用 85%", () =>
{
    var settings = new AppSettings();
    settings.ApplyProfile(SceneProfile.Original);
    Equal(false, settings.BrightnessEnabled);
    Near(1.0, settings.Brightness);
    settings.SetBrightnessEnabled(true);
    Near(0.85, settings.Brightness);
    settings.ApplyProfile(SceneProfile.Original);
    Equal(false, settings.BrightnessEnabled);
    Near(1.0, settings.Brightness);
});
Test("亮度开关：JSON 赋值不触发显式启用规则，属性顺序不影响结果", () =>
{
    foreach (string json in new[]
    {
        "{\"Brightness\":1.0,\"BrightnessEnabled\":true}",
        "{\"BrightnessEnabled\":true,\"Brightness\":1.0}",
        "{\"BrightnessEnabled\":false,\"Brightness\":1.0}"
    })
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(json)!;
        Near(1.0, settings.Brightness);
        var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        Equal(settings.BrightnessEnabled, restored.BrightnessEnabled);
        Near(1.0, restored.Brightness);
    }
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

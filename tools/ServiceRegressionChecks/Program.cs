using System.Reflection;
using EyeCare;
using EyeCare.Models;
using EyeCare.Native;
using EyeCare.Services;
using Microsoft.UI.Dispatching;

var checks = new (string Name, Action Run)[]
{
    ("覆盖层动画仅在窗口所属 UI 线程渲染", OverlayStaysOnUiThread),
    ("覆盖层销毁后延迟刷新不会重建窗口", OverlayDoesNotRestartAfterDispose),
    ("昼夜定时刷新也更新 Gamma 色温", DayNightRefreshesGamma),
    ("关闭 Gamma 时已开始的重放不能覆盖恢复结果", GammaDisableWinsAgainstReplay),
    ("Gamma 销毁后延迟刷新不能再次修改屏幕", GammaDoesNotRestartAfterDispose),
    ("全屏暂停会恢复硬件背光，离开全屏后重新调暗", HardwareBrightnessRespectsFullscreen),
    ("关闭全屏暂停时硬件背光仍正常调节", HardwareBrightnessWithoutFullscreenPause),
}.Concat(BreakReminderChecks.All).ToArray();
int failures = 0;
foreach (var check in checks)
{
    Reset();
    try { check.Run(); Console.WriteLine($"PASS {check.Name}"); }
    catch (Exception ex) { failures++; Console.Error.WriteLine($"FAIL {check.Name}: {ex.Message}"); }
    finally
    {
        NativeMethods.BeforeGammaWrite = null;
        App.GammaRamp?.Dispose();
        App.FilterOverlay?.Dispose();
    }
}
Console.WriteLine($"{checks.Length - failures}/{checks.Length} service regression checks passed");
return failures == 0 ? 0 : 1;

static void Reset()
{
    App.GammaRamp = null;
    App.FilterOverlay = null;
    App.DdcCi = null;
    App.Settings = new SettingsService();
    App.IsExiting = false;
    App.UiDispatcher = new DispatcherQueue();
    App.ResetFilterTimer();
    App.FullscreenPause = new FullscreenPauseService();
    App.AppBypass = new AppBypassService();
    NativeMethods.Reset();
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void OverlayStaysOnUiThread()
{
    var settings = App.Settings;
    var overlay = App.FilterOverlay = new FilterOverlayService(App.UiDispatcher);
    App.ApplyFilters(immediate: true);
    NativeMethods.WindowRendered.Reset();
    settings.Data.FilterStrength = 0.8;
    App.ApplyFilters();
    App.UiDispatcher.Tick(TimeSpan.FromMilliseconds(20));
    Require(NativeMethods.WindowRendered.Wait(TimeSpan.FromSeconds(2)), "动画未产生新帧");
    settings.Data.SmoothTransitionEnabled = false;
    App.ApplyFilters(immediate: true);
    Require(NativeMethods.WrongWindowThread is null, "检测到线程池直接渲染 UI 线程创建的覆盖窗口");
}

static void OverlayDoesNotRestartAfterDispose()
{
    App.Settings.Data.SmoothTransitionEnabled = false;
    var overlay = App.FilterOverlay = new FilterOverlayService(App.UiDispatcher);
    App.ApplyFilters();
    overlay.Dispose();
    int writes = NativeMethods.WindowWrites;
    App.ApplyFilters();
    overlay.Reinitialize();
    Require(NativeMethods.WindowWrites == writes, "销毁后的 ApplyPlan/Reinitialize 仍创建或更新覆盖窗口");
}

static void DayNightRefreshesGamma()
{
    var settings = App.Settings;
    settings.Data.FilterMode = FilterMode.GammaRamp;
    settings.Data.SmoothTransitionEnabled = false;
    settings.Data.AutoDayNight = true;
    settings.Data.DayColorTemperature = settings.Data.NightColorTemperature = 6500;
    App.FilterOverlay = new FilterOverlayService(App.UiDispatcher);
    App.GammaRamp = new GammaRampService();
    App.ApplyFilters();
    ushort before = NativeMethods.Gamma[767];
    // 两端设置相同值，让测试不受运行时的时刻影响。
    settings.Data.DayColorTemperature = settings.Data.NightColorTemperature = 2500;
    App.UiDispatcher.Tick(TimeSpan.FromMinutes(1));
    Require(NativeMethods.Gamma[767] < before - 10000, "一分钟刷新后 Gamma 仍停留在旧色温");
}

static void GammaDisableWinsAgainstReplay()
{
    var settings = App.Settings;
    settings.Data.FilterMode = FilterMode.GammaRamp;
    settings.Data.SmoothTransitionEnabled = false;
    var gamma = App.GammaRamp = new GammaRampService();
    App.ApplyFilters(immediate: true);
    using var entered = new ManualResetEventSlim();
    using var release = new ManualResetEventSlim();
    int blockNextWrite = 1;
    NativeMethods.BeforeGammaWrite = () =>
    {
        if (Interlocked.Exchange(ref blockNextWrite, 0) != 1) return;
        entered.Set();
        Require(release.Wait(TimeSpan.FromSeconds(5)), "测试等待放行超时");
    };
    var replay = Task.Factory.StartNew(() =>
        typeof(GammaRampService).GetMethod("ApplyRamps", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(gamma, null),
        CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    Require(entered.Wait(TimeSpan.FromSeconds(2)), "重放未进入驱动写入");
    var disable = Task.Factory.StartNew(gamma.Disable, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    try { disable.Wait(TimeSpan.FromMilliseconds(250)); }
    finally { release.Set(); }
    Require(Task.WaitAll(new Task[] { replay, disable }, TimeSpan.FromSeconds(5)), "Gamma 操作未结束");
    Require(!gamma.IsActive && NativeMethods.Gamma[767] == 65535, "停用后被并发重放重新写回暖色 Ramp");
}

static void GammaDoesNotRestartAfterDispose()
{
    App.Settings.Data.FilterMode = FilterMode.GammaRamp;
    App.Settings.Data.SmoothTransitionEnabled = false;
    var gamma = App.GammaRamp = new GammaRampService();
    App.ApplyFilters(immediate: true);
    gamma.Dispose();
    int writes = NativeMethods.GammaWrites;
    App.ApplyFilters(immediate: true);
    gamma.Reinitialize();
    Require(!gamma.IsActive && NativeMethods.GammaWrites == writes, "销毁后的刷新再次激活了 Gamma");
}

static void HardwareBrightnessRespectsFullscreen()
{
    var settings = App.Settings;
    settings.Data.BrightnessEnabled = true;
    settings.Data.Brightness = 0.4;
    settings.Data.DdcCiBrightnessEnabled = true;
    using var ddc = App.DdcCi = new DdcCiService();
    App.ApplyFilters();
    Require(NativeMethods.Brightness == 40, "没有应用硬件亮度");
    App.FullscreenPause.IsFullscreenActive = true;
    App.ApplyFilters();
    Require(NativeMethods.Brightness == 70 && ddc.HardwareDimmedRects.Count == 0, "全屏暂停时没有恢复用户原始背光");
    App.FullscreenPause.IsFullscreenActive = false;
    App.ApplyFilters();
    Require(NativeMethods.Brightness == 40 && ddc.HardwareDimmedRects.Count == 1, "离开全屏后没有恢复硬件调暗");
}

static void HardwareBrightnessWithoutFullscreenPause()
{
    var settings = App.Settings;
    settings.Data.PauseOnFullscreen = false;
    settings.Data.BrightnessEnabled = true;
    settings.Data.Brightness = 0.4;
    settings.Data.DdcCiBrightnessEnabled = true;
    App.FullscreenPause.IsFullscreenActive = true;
    using var ddc = App.DdcCi = new DdcCiService();
    App.ApplyFilters();
    Require(NativeMethods.Brightness == 40, "禁用全屏暂停后仍阻止硬件调暗");
}

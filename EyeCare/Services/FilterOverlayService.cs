using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using EyeCare.Models;
using NativeMethods = EyeCare.Native.NativeMethods;

namespace EyeCare.Services;

/// <summary>
/// 覆盖窗口服务：在每个显示器上创建分层透明窗口，
/// 实现「蓝光过滤」（琥珀色覆盖，仅叠加层模式）与「屏幕亮度调节」（黑色覆盖）。
/// 窗口置顶且鼠标穿透，不影响正常操作。
/// </summary>
public class FilterOverlayService
{
    private const string BlueLightClass = "EyeCareBlueLightOverlay";
    private const string DimClass = "EyeCareDimOverlay";
    private const uint WM_NCHITTEST = 0x0084;
    private const int HTTRANSPARENT = -1;

    // 蓝光琥珀色基调（COLORREF = 0x00BBGGRR，固定色相，通过 alpha 控制强度）
    private const uint AmberColor = 0x000082FF; // R=255, G=130, B=0

    private readonly SettingsService _settings;
    private readonly List<MonitorOverlay> _overlays = new();
    private DispatcherQueueTimer? _dayNightTimer;
    private bool _initialized;
    private bool _disposed;

    // 平滑缓动过渡状态
    private double _currentBlueAlpha = 0;
    private double _currentDimAlpha = 0;
    private double _targetBlueAlpha = 0;
    private double _targetDimAlpha = 0;
    private DispatcherQueueTimer? _transitionTimer;
    private List<NativeMethods.RECT> _hardwareDimmedRects = new();

    private class MonitorOverlay
    {
        public IntPtr BlueLight { get; set; }
        public IntPtr Dim { get; set; }
        public NativeMethods.RECT Rect { get; set; }
    }

    // 保持委托引用防止被 GC 回收
    private static readonly NativeMethods.WndProc _wndProc = WndProc;

    public FilterOverlayService(SettingsService settings)
    {
        _settings = settings;
    }

    /// <summary>确保窗口类已注册并创建所有覆盖窗口。</summary>
    private void EnsureInitialized()
    {
        if (_initialized) return;

        RegisterClass(BlueLightClass, AmberColor);
        RegisterClass(DimClass, NativeMethods.RGB(0, 0, 0));

        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, EnumProc, IntPtr.Zero);
        _initialized = true;
    }

    /// <summary>显示器插拔或分辨率变更后重新枚举并重建所有覆盖窗口。</summary>
    public void Reinitialize()
    {
        if (_disposed) return;
        EnsureInitialized();
        foreach (var overlay in _overlays)
        {
            if (overlay.BlueLight != IntPtr.Zero) NativeMethods.DestroyWindow(overlay.BlueLight);
            if (overlay.Dim != IntPtr.Zero) NativeMethods.DestroyWindow(overlay.Dim);
        }
        _overlays.Clear();

        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, EnumProc, IntPtr.Zero);
        ApplySettings();
    }

    private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        // 覆盖层必须完全鼠标穿透，否则会拦截主窗口和其他应用的点击。
        if (msg == WM_NCHITTEST)
            return new IntPtr(HTTRANSPARENT);
        return NativeMethods.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private bool EnumProc(IntPtr hMonitor, IntPtr hdc, ref NativeMethods.RECT lprcMonitor, IntPtr lParam)
    {
        var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(hMonitor, ref mi)) return true;

        var rect = mi.rcMonitor;
        int x = rect.Left;
        int y = rect.Top;
        int w = rect.Right - rect.Left;
        int h = rect.Bottom - rect.Top;

        var overlay = new MonitorOverlay
        {
            Rect = rect,
            BlueLight = CreateOverlayWindow(BlueLightClass, x, y, w, h),
            Dim = CreateOverlayWindow(DimClass, x, y, w, h)
        };
        _overlays.Add(overlay);
        return true;
    }

    private IntPtr CreateOverlayWindow(string className, int x, int y, int w, int h)
    {
        var hInstance = NativeMethods.GetModuleHandle(null);
        var hwnd = NativeMethods.CreateWindowEx(
            NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TRANSPARENT |
            NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW,
            className, className, NativeMethods.WS_POPUP,
            x, y, w, h,
            IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);

        // 初始完全透明
        NativeMethods.SetLayeredWindowAttributes(hwnd, 0, 0, NativeMethods.LWA_ALPHA);
        NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWNOACTIVATE);
        return hwnd;
    }

    private void RegisterClass(string className, uint color)
    {
        var hInstance = NativeMethods.GetModuleHandle(null);
        var brush = NativeMethods.CreateSolidBrush(color);

        var wc = new NativeMethods.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEX>(),
            style = NativeMethods.CS_HREDRAW | NativeMethods.CS_VREDRAW,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            hCursor = IntPtr.Zero,
            hIcon = IntPtr.Zero,
            hIconSm = IntPtr.Zero,
            hbrBackground = brush,
            lpszClassName = className,
            lpszMenuName = null
        };

        NativeMethods.RegisterClassEx(ref wc);
        // 画笔由窗口类持有，应用进程结束后自动释放。
    }

    /// <summary>根据当前设置刷新所有覆盖窗口的颜色 / 透明度（支持平滑渐变与白名单避让）。</summary>
    public void ApplySettings(bool immediate = false)
    {
        if (_disposed) return;
        EnsureInitialized();

        var s = _settings.Data;

        // 自动昼夜模式下每分钟刷新一次，让色温随日落平滑过渡
        if (s.AutoDayNight)
        {
            if (_dayNightTimer is null)
            {
                _dayNightTimer = App.UiDispatcher.CreateTimer();
                _dayNightTimer.Interval = TimeSpan.FromMinutes(1);
                // 昼夜刷新也必须走统一入口，Gamma 模式才能同步更新有效色温。
                _dayNightTimer.Tick += (_, _) =>
                {
                    if (!_disposed) App.ApplyFilters();
                };
                _dayNightTimer.Start();
            }
        }
        else
        {
            _dayNightTimer?.Stop();
            _dayNightTimer = null;
        }

        // 全屏程序（游戏/视频）期间暂停所有覆盖层，避免干扰
        bool pausedByFullscreen = s.PauseOnFullscreen && App.FullscreenPause.IsFullscreenActive;

        // 色彩敏感软件白名单避让：设计、调色或影音全屏激活时避让
        bool bypassActive = s.AppBypassEnabled && App.AppBypass != null && App.AppBypass.IsBypassActive;

        // 蓝光 alpha：叠加层模式下按「有效色温 × 强度」计算；
        // Gamma 校正模式下蓝光由系统级 Ramp 负责，叠加层不再叠加（避免双重过滤）。
        int targetBlueAlpha = 0;
        if (s.BlueLightEnabled && !pausedByFullscreen && !bypassActive && s.FilterMode == FilterMode.Overlay)
        {
            int effectiveTemp = DayNightSchedule.GetEffectiveColorTemperature(s);
            double tempFactor = ColorTemperatureFactor(effectiveTemp);
            targetBlueAlpha = (int)Math.Clamp(tempFactor * s.FilterStrength * 255.0, 0, 255);
        }

        // 亮度 alpha：亮度越低遮挡越强
        int targetDimAlpha = 0;
        if (s.BrightnessEnabled && !pausedByFullscreen)
        {
            targetDimAlpha = (int)Math.Clamp((1.0 - s.Brightness) * 255.0, 0, 255);
        }

        // 已由 DDC/CI 硬件调暗的显示器不再叠加软件遮罩，避免双重变暗。
        var hardwareDimmed = new List<NativeMethods.RECT>();
        if (s.DdcCiBrightnessEnabled && App.DdcCi is not null)
        {
            hardwareDimmed.AddRange(App.DdcCi.HardwareDimmedRects);
        }

        _targetBlueAlpha = targetBlueAlpha;
        _targetDimAlpha = targetDimAlpha;
        _hardwareDimmedRects = hardwareDimmed;

        if (immediate || !s.SmoothTransitionEnabled)
        {
            _currentBlueAlpha = targetBlueAlpha;
            _currentDimAlpha = targetDimAlpha;
            _transitionTimer?.Stop();
            RenderAlphas((byte)targetBlueAlpha, (byte)targetDimAlpha);
        }
        else
        {
            // 窗口动画与创建、重建、销毁都在同一 UI 线程，避免跨线程 ShowWindow
            // 等待 UI 消息时与锁互相阻塞，也避免枚举正在被修改的覆盖层列表。
            if (_transitionTimer is null)
            {
                _transitionTimer = App.UiDispatcher.CreateTimer();
                _transitionTimer.Interval = TimeSpan.FromMilliseconds(20);
                _transitionTimer.Tick += (_, _) => OnTransitionTick();
            }
            _transitionTimer.Start();
        }
    }

    private void OnTransitionTick()
    {
        if (_disposed) return;
        double dBlue = _targetBlueAlpha - _currentBlueAlpha;
        double dDim = _targetDimAlpha - _currentDimAlpha;

        bool blueDone = Math.Abs(dBlue) < 0.8;
        bool dimDone = Math.Abs(dDim) < 0.8;

        if (blueDone && dimDone)
        {
            _currentBlueAlpha = _targetBlueAlpha;
            _currentDimAlpha = _targetDimAlpha;
            _transitionTimer?.Stop();
        }
        else
        {
            _currentBlueAlpha += dBlue * 0.25;
            _currentDimAlpha += dDim * 0.25;
        }

        RenderAlphas((byte)Math.Clamp(Math.Round(_currentBlueAlpha), 0, 255),
                     (byte)Math.Clamp(Math.Round(_currentDimAlpha), 0, 255));
    }

    private void RenderAlphas(byte blueAlpha, byte dimAlpha)
    {
        foreach (var overlay in _overlays)
        {
            if (overlay.BlueLight != IntPtr.Zero)
            {
                NativeMethods.SetLayeredWindowAttributes(overlay.BlueLight, 0, blueAlpha, NativeMethods.LWA_ALPHA);
                NativeMethods.ShowWindow(overlay.BlueLight, blueAlpha > 0 ? NativeMethods.SW_SHOWNOACTIVATE : NativeMethods.SW_HIDE);
            }
            if (overlay.Dim != IntPtr.Zero)
            {
                // 该显示器已由硬件背光调暗时，软件遮罩保持全透明。
                byte monitorDim = IsHardwareDimmed(overlay.Rect) ? (byte)0 : dimAlpha;
                NativeMethods.SetLayeredWindowAttributes(overlay.Dim, 0, monitorDim, NativeMethods.LWA_ALPHA);
                NativeMethods.ShowWindow(overlay.Dim, monitorDim > 0 ? NativeMethods.SW_SHOWNOACTIVATE : NativeMethods.SW_HIDE);
            }
        }
    }

    private bool IsHardwareDimmed(NativeMethods.RECT rect)
    {
        foreach (var r in _hardwareDimmedRects)
        {
            if (r.Left == rect.Left && r.Top == rect.Top && r.Right == rect.Right && r.Bottom == rect.Bottom)
                return true;
        }
        return false;
    }

    /// <summary>
    /// 色温（开尔文）→ 蓝光强度系数。
    /// 1000K → 1.0（最强暖色），6500K → 0.25，10000K → 0.0。
    /// </summary>
    private static double ColorTemperatureFactor(int kelvin)
    {
        kelvin = Math.Clamp(kelvin, 1000, 10000);
        // 分段线性：1000→1.0, 6500→0.25, 10000→0.0
        if (kelvin <= 6500)
            return 1.0 - (kelvin - 1000.0) / (6500.0 - 1000.0) * 0.75;
        return 0.25 - (kelvin - 6500.0) / (10000.0 - 6500.0) * 0.25;
    }

    /// <summary>关闭并销毁所有覆盖窗口。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _transitionTimer?.Stop();
        _transitionTimer = null;
        _dayNightTimer?.Stop();
        _dayNightTimer = null;

        foreach (var overlay in _overlays)
        {
            if (overlay.BlueLight != IntPtr.Zero) NativeMethods.DestroyWindow(overlay.BlueLight);
            if (overlay.Dim != IntPtr.Zero) NativeMethods.DestroyWindow(overlay.Dim);
        }
        _overlays.Clear();
        _initialized = false;
    }
}

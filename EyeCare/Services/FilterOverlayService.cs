using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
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

    private readonly List<MonitorOverlay> _overlays = new();
    private readonly DispatcherQueue _uiDispatcher;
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

    public FilterOverlayService(DispatcherQueue uiDispatcher)
    {
        _uiDispatcher = uiDispatcher;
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

    /// <summary>应用组合根计算的计划，保留窗口、动画与硬件遮罩协调所有权。</summary>
    internal void ApplyPlan(FilterPlan plan, IReadOnlyList<NativeMethods.RECT> hardwareDimmedRects, bool immediate = false)
    {
        if (_disposed) return;
        EnsureInitialized();

        int targetBlueAlpha = plan.OverlayBlueAlpha;
        int targetDimAlpha = plan.OverlayDimAlpha;
        _targetBlueAlpha = targetBlueAlpha;
        _targetDimAlpha = targetDimAlpha;
        _hardwareDimmedRects = new List<NativeMethods.RECT>(hardwareDimmedRects);

        // 原生覆盖窗口和动画回调均在 UI 线程操作，避免跨线程调用 Win32 窗口 API。
        if (immediate || !plan.SmoothTransition)
        {
            _currentBlueAlpha = targetBlueAlpha;
            _currentDimAlpha = targetDimAlpha;
            _transitionTimer?.Stop();
            RenderAlphas((byte)targetBlueAlpha, (byte)targetDimAlpha);
        }
        else
        {
            if (_transitionTimer is null)
            {
                _transitionTimer = _uiDispatcher.CreateTimer();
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

    /// <summary>关闭并销毁所有覆盖窗口。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _transitionTimer?.Stop();
        _transitionTimer = null;
        foreach (var overlay in _overlays)
        {
            if (overlay.BlueLight != IntPtr.Zero) NativeMethods.DestroyWindow(overlay.BlueLight);
            if (overlay.Dim != IntPtr.Zero) NativeMethods.DestroyWindow(overlay.Dim);
        }
        _overlays.Clear();
        _initialized = false;
    }
}

using EyeCare.Models;
using EyeCare.Native;
using EyeCare.Services;
using System.Runtime.InteropServices;

namespace Microsoft.UI.Dispatching
{
    // 可手动推进的 UI 消息队列，测试不依赖真实 WinUI 消息循环或等待一分钟。
    public sealed class DispatcherQueue
    {
        private readonly Queue<Action> _pending = new();
        private readonly List<DispatcherQueueTimer> _timers = new();
        public bool HasThreadAccess => Environment.CurrentManagedThreadId == OwnerThread;
        public int OwnerThread { get; } = Environment.CurrentManagedThreadId;
        public bool TryEnqueue(Action callback) { lock (_pending) _pending.Enqueue(callback); return true; }
        public DispatcherQueueTimer CreateTimer()
        {
            var timer = new DispatcherQueueTimer();
            _timers.Add(timer);
            return timer;
        }
        public void Drain()
        {
            while (true)
            {
                Action action;
                lock (_pending)
                {
                    if (_pending.Count == 0) return;
                    action = _pending.Dequeue();
                }
                action();
            }
        }
        public void Tick(TimeSpan interval)
        {
            foreach (var timer in _timers.ToArray())
                if (timer.Interval == interval) timer.Fire();
            Drain();
        }
    }

    public sealed class DispatcherQueueTimer
    {
        public TimeSpan Interval { get; set; }
        public bool IsRunning { get; private set; }
        public event Action<DispatcherQueueTimer, object>? Tick;
        public void Start() => IsRunning = true;
        public void Stop() => IsRunning = false;
        public void Fire() { if (IsRunning) Tick?.Invoke(this, new object()); }
    }
}

namespace EyeCare.Services
{
    public sealed class SettingsService { public AppSettings Data { get; } = new(); }
    public sealed class FullscreenPauseService { public bool IsFullscreenActive { get; set; } }
    public sealed class AppBypassService { public bool IsBypassActive { get; set; } }
}

namespace EyeCare
{
    internal static class App
    {
        private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _filterRefreshTimer;
        public static Microsoft.UI.Dispatching.DispatcherQueue UiDispatcher { get; set; } = new();
        public static SettingsService Settings { get; set; } = new();
        public static FullscreenPauseService FullscreenPause { get; set; } = new();
        public static AppBypassService AppBypass { get; set; } = new();
        public static DdcCiService? DdcCi { get; set; }
        public static FilterOverlayService? FilterOverlay { get; set; }
        public static GammaRampService? GammaRamp { get; set; }
        public static bool IsExiting { get; set; }

        public static void ApplyFilters(bool immediate = false)
        {
            if (IsExiting) return;
            var settings = Settings.Data;
            if (settings.AutoDayNight)
            {
                if (_filterRefreshTimer is null)
                {
                    _filterRefreshTimer = UiDispatcher.CreateTimer();
                    _filterRefreshTimer.Interval = TimeSpan.FromMinutes(1);
                    _filterRefreshTimer.Tick += (_, _) => ApplyFilters();
                    _filterRefreshTimer.Start();
                }
            }
            else
            {
                _filterRefreshTimer?.Stop();
                _filterRefreshTimer = null;
            }

            var plan = FilterPlan.Create(settings, FullscreenPause.IsFullscreenActive, AppBypass.IsBypassActive);
            if (plan.UseHardwareBrightness)
                DdcCi?.TrySetHardwareBrightness(plan.HardwareBrightness);
            else
                DdcCi?.RestoreHardwareBrightness();

            var hardwareDimmedRects = plan.UseHardwareBrightness && DdcCi is not null
                ? DdcCi.HardwareDimmedRects
                : Array.Empty<NativeMethods.RECT>();
            FilterOverlay?.ApplyPlan(plan, hardwareDimmedRects, immediate);
            GammaRamp?.ApplyPlan(plan, immediate);
        }

        public static void ResetFilterTimer() => _filterRefreshTimer = null;
    }
}

namespace EyeCare.Native
{
    // 仅模拟系统边界；所有过滤、暂停、过渡和恢复逻辑仍由生产服务执行。
    internal static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO { public uint cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        public struct WNDCLASSEX
        {
            public uint cbSize, style;
            public IntPtr lpfnWndProc, hInstance, hCursor, hIcon, hIconSm, hbrBackground;
            public string? lpszClassName, lpszMenuName;
        }
        public struct DISPLAY_DEVICE { public uint cb; public string DeviceName; public uint StateFlags; }
        public struct PHYSICAL_MONITOR { public IntPtr hPhysicalMonitor; public string szPhysicalMonitorDescription; }
        public delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        public delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr param);
        public const int WS_EX_LAYERED = 1, WS_EX_TRANSPARENT = 2, WS_EX_TOPMOST = 4,
            WS_EX_NOACTIVATE = 8, WS_EX_TOOLWINDOW = 16, WS_POPUP = 32,
            CS_HREDRAW = 1, CS_VREDRAW = 2, SW_SHOWNOACTIVATE = 4, SW_HIDE = 0;
        public const uint LWA_ALPHA = 2, DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 1;
        public static uint Brightness = 70;
        public static int BrightnessWrites, GammaWrites, WindowWrites;
        public static int? WrongWindowThread;
        public static ushort[] Gamma = GammaRampCurve.CreateLinear();
        public static Action? BeforeGammaWrite;
        public static readonly ManualResetEventSlim WindowRendered = new();
        private static readonly Dictionary<IntPtr, int> WindowOwners = new();
        private static int _nextHandle;
        public static void Reset()
        {
            Brightness = 70;
            BrightnessWrites = GammaWrites = WindowWrites = 0;
            WrongWindowThread = null;
            Gamma = GammaRampCurve.CreateLinear();
            BeforeGammaWrite = null;
            WindowRendered.Reset();
            lock (WindowOwners) WindowOwners.Clear();
        }
        public static bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr param)
        {
            var rect = new RECT { Right = 1920, Bottom = 1080 };
            return callback(new IntPtr(1), hdc, ref rect, param);
        }
        public static bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info)
        {
            info.rcMonitor = info.rcWork = new RECT { Right = 1920, Bottom = 1080 };
            return true;
        }
        public static IntPtr GetModuleHandle(string? name) => new(1);
        public static IntPtr CreateSolidBrush(uint color) => new(1);
        public static ushort RegisterClassEx(ref WNDCLASSEX cls) => 1;
        public static uint RGB(byte r, byte g, byte b) => (uint)(r | (g << 8) | (b << 16));
        public static IntPtr CreateWindowEx(int exStyle, string cls, string title, int style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param)
        {
            var hwnd = new IntPtr(Interlocked.Increment(ref _nextHandle));
            lock (WindowOwners) WindowOwners[hwnd] = Environment.CurrentManagedThreadId;
            return hwnd;
        }
        public static bool DestroyWindow(IntPtr hwnd) { lock (WindowOwners) WindowOwners.Remove(hwnd); return true; }
        public static IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam) => IntPtr.Zero;
        public static bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags)
        {
            lock (WindowOwners)
            {
                if (!WindowOwners.TryGetValue(hwnd, out int owner) || owner != Environment.CurrentManagedThreadId)
                    WrongWindowThread = Environment.CurrentManagedThreadId;
            }
            Interlocked.Increment(ref WindowWrites);
            WindowRendered.Set();
            return true;
        }
        public static bool ShowWindow(IntPtr hwnd, int command) => true;
        public static bool EnumDisplayDevices(string? name, uint index, ref DISPLAY_DEVICE device, uint flags)
        {
            device.DeviceName = "DISPLAY1";
            device.StateFlags = DISPLAY_DEVICE_ATTACHED_TO_DESKTOP;
            return index == 0;
        }
        public static IntPtr CreateDC(string? driver, string device, string? output, IntPtr init) => new(1);
        public static bool DeleteDC(IntPtr dc) => true;
        public static bool GetDeviceGammaRamp(IntPtr dc, ushort[] ramp) { Array.Copy(Gamma, ramp, Gamma.Length); return true; }
        public static bool SetDeviceGammaRamp(IntPtr dc, ushort[] ramp)
        {
            BeforeGammaWrite?.Invoke();
            Gamma = (ushort[])ramp.Clone();
            Interlocked.Increment(ref GammaWrites);
            return true;
        }
        public static bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count) { count = 1; return true; }
        public static bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, PHYSICAL_MONITOR[] monitors)
        {
            monitors[0] = new PHYSICAL_MONITOR { hPhysicalMonitor = new IntPtr(1), szPhysicalMonitorDescription = "Test monitor" };
            return true;
        }
        public static bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR[] monitors) => true;
        public static bool GetMonitorBrightness(IntPtr monitor, out uint min, out uint current, out uint max)
        { min = 0; current = Brightness; max = 100; return true; }
        public static bool SetMonitorBrightness(IntPtr monitor, uint value)
        { Brightness = value; BrightnessWrites++; return true; }
    }
}

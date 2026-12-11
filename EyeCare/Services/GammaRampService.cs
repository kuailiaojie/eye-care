using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using NativeMethods = EyeCare.Native.NativeMethods;

namespace EyeCare.Services;

/// <summary>
/// 系统级 Gamma 校正服务（f.lux / LightBulb 同款方案）。
/// 通过修改显示器 Gamma Ramp 直接压缩蓝光通道输出，无需任何叠加窗口：
/// 对全屏独占游戏、视频播放器等叠加层无法生效的场景同样有效。
///
/// 实现要点：
/// - 逐显示器枚举（EnumDisplayDevices + CreateDC + SetDeviceGammaRamp）
/// - 首次应用时保存原始 Ramp，禁用 / 退出时恢复
/// - 定时重放（游戏全屏独占、驱动更新会重置 Gamma Ramp）
/// - 支持自动昼夜色温（DayNightSchedule）
/// </summary>
public class GammaRampService : IDisposable
{
    private readonly List<DisplayRamp> _displays = new();
    private Timer? _reapplyTimer;
    private bool _active;
    private bool _disposed;

    // 平滑缓动过渡状态
    private double _currentR = 1.0;
    private double _currentG = 1.0;
    private double _currentB = 1.0;
    private double _targetR = 1.0;
    private double _targetG = 1.0;
    private double _targetB = 1.0;
    private Timer? _transitionTimer;
    private readonly object _rampLock = new();

    /// <summary>Gamma 校正当前是否生效。</summary>
    public bool IsActive
    {
        get { lock (_rampLock) return _active; }
    }

    private class DisplayRamp
    {
        public string DeviceName = "";
        public ushort[] Original = new ushort[256 * 3];
    }

    public GammaRampService() { }

    /// <summary>应用组合根计算的 Gamma 计划，保留 Ramp 生命周期与平滑过渡所有权。</summary>
    public void ApplyPlan(FilterPlan plan, bool immediate = false)
    {
        lock (_rampLock)
        {
            if (_disposed) return;

            bool shouldBeActive = plan.GammaEnabled;
            double targetR = plan.GammaRed;
            double targetG = plan.GammaGreen;
            double targetB = plan.GammaBlue;

            if (shouldBeActive && !_active)
            {
                try
                {
                    EnumerateDisplays();
                }
                catch
                {
                    _displays.Clear();
                    return;
                }
                _active = true;
                _reapplyTimer?.Dispose();
                _reapplyTimer = new Timer(_ => ApplyRamps(), null, 10000, 10000);
            }

            _targetR = targetR;
            _targetG = targetG;
            _targetB = targetB;

            if (immediate || !plan.SmoothTransition || !_active)
            {
                _currentR = targetR;
                _currentG = targetG;
                _currentB = targetB;
                _transitionTimer?.Change(Timeout.Infinite, Timeout.Infinite);

                if (!shouldBeActive)
                {
                    Disable();
                }
                else
                {
                    ApplyRampsWithMultiplier(targetR, targetG, targetB);
                }
            }
            else
            {
                _transitionTimer ??= new Timer(OnTransitionTick, null, 0, 25);
                _transitionTimer.Change(0, 25);
            }
        }
    }

    private void OnTransitionTick(object? state)
    {
        lock (_rampLock)
        {
            if (_disposed || !_active) return;
            double dR = _targetR - _currentR;
            double dG = _targetG - _currentG;
            double dB = _targetB - _currentB;

            bool done = Math.Abs(dR) < 0.005 && Math.Abs(dG) < 0.005 && Math.Abs(dB) < 0.005;
            if (done)
            {
                _currentR = _targetR;
                _currentG = _targetG;
                _currentB = _targetB;
                _transitionTimer?.Change(Timeout.Infinite, Timeout.Infinite);

                if (_targetR >= 0.999 && _targetG >= 0.999 && _targetB >= 0.999)
                {
                    Disable();
                    return;
                }
            }
            else
            {
                _currentR += dR * 0.25;
                _currentG += dG * 0.25;
                _currentB += dB * 0.25;
            }

            ApplyRampsWithMultiplier(_currentR, _currentG, _currentB);
        }
    }

    public void Disable()
    {
        lock (_rampLock)
        {
            if (!_active) return;
            _active = false;
            _transitionTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            _reapplyTimer?.Dispose();
            _reapplyTimer = null;
            // 和驱动写入使用同一把锁，确保恢复原色后没有旧重放再次写回暖色。
            RestoreOriginals();
            _currentR = 1.0;
            _currentG = 1.0;
            _currentB = 1.0;
        }
    }

    /// <summary>显示器插拔或分辨率变更后重新枚举并挂接新显示器。</summary>
    public void Reinitialize()
    {
        lock (_rampLock)
        {
            if (_disposed || !_active) return;
            RestoreOriginals();
            try
            {
                EnumerateDisplays();
            }
            catch
            {
                _displays.Clear();
                return;
            }
            ApplyRamps();
        }
    }

    private void EnumerateDisplays()
    {
        _displays.Clear();

        uint i = 0;
        while (true)
        {
            var dd = new NativeMethods.DISPLAY_DEVICE { cb = (uint)Marshal.SizeOf<NativeMethods.DISPLAY_DEVICE>() };
            if (!NativeMethods.EnumDisplayDevices(null, i, ref dd, 0))
                break;

            if ((dd.StateFlags & NativeMethods.DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) != 0)
            {
                var hdc = NativeMethods.CreateDC(null, dd.DeviceName, null, IntPtr.Zero);
                if (hdc != IntPtr.Zero)
                {
                    var original = new ushort[256 * 3];
                    if (NativeMethods.GetDeviceGammaRamp(hdc, original))
                    {
                        // 防御上次异常崩溃残留暖色：若 B 通道最大值严重低于 R 通道（<75%），说明读取到的是已被染黄的 Ramp
                        if (original[255] > 0 && original[512 + 255] < original[255] * 0.75)
                        {
                            original = GammaRampCurve.CreateLinear();
                        }
                        _displays.Add(new DisplayRamp { DeviceName = dd.DeviceName, Original = original });
                    }
                    NativeMethods.DeleteDC(hdc);
                }
            }

            i++;
        }
    }

    /// <summary>把当前色温系数的 Ramp 应用到所有显示器。</summary>
    private void ApplyRamps()
    {
        lock (_rampLock)
        {
            if (_disposed || !_active) return;
            ApplyRampsWithMultiplier(_currentR, _currentG, _currentB);
        }
    }

    private void ApplyRampsWithMultiplier(double r, double g, double b)
    {
        try
        {
            foreach (var display in _displays)
            {
                // 基于每个显示器自身备份的 ICC/Original 曲线进行乘法缩放，保留用户校色配置
                ushort[] ramp = GammaRampCurve.Build(display.Original, r, g, b);
                var hdc = NativeMethods.CreateDC(null, display.DeviceName, null, IntPtr.Zero);
                if (hdc == IntPtr.Zero) continue;
                NativeMethods.SetDeviceGammaRamp(hdc, ramp);
                NativeMethods.DeleteDC(hdc);
            }
        }
        catch
        {
            // 显示器驱动异常时静默跳过本轮，不崩溃
        }
    }

    /// <summary>
    /// 重置所有显示器为标准单调线性 sRGB Ramp（用于解除异常暖色锁死或手动一键急救恢复）。
    /// </summary>
    public void ResetToStandardSRgb()
    {
        lock (_rampLock)
        {
            if (_disposed) return;
            try
            {
                var linear = GammaRampCurve.CreateLinear();
                uint i = 0;
                while (true)
                {
                    var dd = new NativeMethods.DISPLAY_DEVICE { cb = (uint)Marshal.SizeOf<NativeMethods.DISPLAY_DEVICE>() };
                    if (!NativeMethods.EnumDisplayDevices(null, i, ref dd, 0))
                        break;

                    if ((dd.StateFlags & NativeMethods.DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) != 0)
                    {
                        var hdc = NativeMethods.CreateDC(null, dd.DeviceName, null, IntPtr.Zero);
                        if (hdc != IntPtr.Zero)
                        {
                            NativeMethods.SetDeviceGammaRamp(hdc, linear);
                            NativeMethods.DeleteDC(hdc);
                        }
                    }
                    i++;
                }

                foreach (var display in _displays)
                    Array.Copy(linear, display.Original, linear.Length);
            }
            catch
            {
                // 忽略驱动恢复异常。
            }
        }
    }

    private void RestoreOriginals()
    {
        try
        {
            foreach (var display in _displays)
            {
                var hdc = NativeMethods.CreateDC(null, display.DeviceName, null, IntPtr.Zero);
                if (hdc == IntPtr.Zero) continue;
                NativeMethods.SetDeviceGammaRamp(hdc, display.Original);
                NativeMethods.DeleteDC(hdc);
            }
        }
        catch
        {
            // 恢复失败不影响退出流程
        }
        _displays.Clear();
    }

    public void Dispose()
    {
        lock (_rampLock)
        {
            if (_disposed) return;
            _disposed = true;
            Disable();
            _transitionTimer?.Dispose();
            _transitionTimer = null;
        }
    }
}

using System;
using EyeCare.Models;

namespace EyeCare.Services;

/// <summary>休息计时的有效运行状态；关闭提醒优先于其余状态。</summary>
public enum BreakRunState
{
    Disabled,
    OnBreak,
    PausedFullscreen,
    PausedAway,
    Working
}

/// <summary>一次状态观察的不可变结果；不包含界面文案或系统环境读取。</summary>
public readonly record struct BreakStatusSnapshot(
    BreakRunState State,
    bool IsOnBreak,
    int ElapsedWorkSeconds,
    int WorkIntervalSeconds,
    int RemainingBreakSeconds,
    int ProgressPercent)
{
    public static BreakStatusSnapshot Create(
        AppSettings settings,
        int elapsedWorkSeconds,
        int remainingBreakSeconds,
        bool onBreak,
        bool fullscreenActive,
        bool userAway)
    {
        int elapsed = Math.Max(0, elapsedWorkSeconds);
        int interval = Math.Clamp(settings.WorkIntervalMinutes, 1, 180) * 60;
        var state = !settings.BreakReminderEnabled ? BreakRunState.Disabled
            : onBreak ? BreakRunState.OnBreak
            : settings.PauseOnFullscreen && fullscreenActive ? BreakRunState.PausedFullscreen
            : settings.SmartPause && userAway ? BreakRunState.PausedAway
            : BreakRunState.Working;
        int progress = state == BreakRunState.OnBreak ? 100
            : state == BreakRunState.Working ? (int)Math.Clamp(elapsed * 100.0 / interval, 0, 100)
            : 0;

        // 关闭提醒会令状态优先显示 Disabled，但不终止进行中的休息倒计时；小组件可继续显示休息。
        return new BreakStatusSnapshot(state, onBreak, elapsed, interval,
            Math.Max(0, remainingBreakSeconds), progress);
    }
}

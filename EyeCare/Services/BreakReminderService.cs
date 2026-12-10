using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace EyeCare.Services;

/// <summary>
/// 休息提醒服务：跟踪工作 / 休息状态，按 20-20-20 法则或自定义间隔触发休息。
/// 支持智能暂停（检测用户离开）、长短休息交替。
/// </summary>
public class BreakReminderService : IDisposable
{
    private readonly SettingsService _settings;
    private readonly Func<bool> _fullscreenActive;
    private readonly Func<bool> _userAway;
    private Timer? _timer;
    private int _elapsedWorkSeconds;
    private int _remainingBreakSeconds;
    private bool _onBreak;
    private int _workedSinceLongBreakSeconds;
    private int _unrecordedWorkSeconds;

    /// <summary>工作计时每秒进度（秒）。</summary>
    public event Action<int, int>? WorkTick;     // (已工作秒, 工作间隔秒)

    /// <summary>休息中每秒进度（秒）。</summary>
    public event Action<int>? BreakTick;         // (剩余休息秒)

    /// <summary>开始休息（参数为是否长休息）。</summary>
    public event Action<bool>? BreakStarted;

    /// <summary>休息前预告（参数为剩余预警秒数，如 30）。</summary>
    public event Action<int>? PreBreakNotice;

    /// <summary>休息结束，恢复工作（参数表示是否完整完成，false 表示被跳过）。</summary>
    public event Action<bool>? BreakFinished;

    /// <summary>完成一次完整休息（未被跳过）。</summary>
    public event Action? BreakCompleted;

    /// <summary>用户跳过本次休息。</summary>
    public event Action? BreakSkipped;

    /// <summary>累计工作满一分钟（供健康用眼统计）。</summary>
    public event Action? MinuteWorked;

    public bool IsOnBreak => _onBreak;

    /// <summary>本轮已工作秒数（供小组件/概览页显示）。</summary>
    public int ElapsedWorkSeconds => _elapsedWorkSeconds;

    /// <summary>当前休息剩余秒数。</summary>
    public int RemainingBreakSeconds => Math.Max(0, _remainingBreakSeconds);

    /// <summary>状态可能变化时通知观察者；后台触发，界面订阅者须自行调度。</summary>
    public event Action<BreakStatusSnapshot>? StatusChanged;

    /// <summary>Timer、概览和小组件共同通过同一规则读取有效状态快照。</summary>
    public BreakStatusSnapshot GetStatusSnapshot()
    {
        var settings = _settings.Data;
        bool reminderEnabled = settings.BreakReminderEnabled;
        bool fullscreen = reminderEnabled && !_onBreak && settings.PauseOnFullscreen && _fullscreenActive();
        bool away = reminderEnabled && settings.SmartPause && !_onBreak && _userAway();
        return BreakStatusSnapshot.Create(settings, _elapsedWorkSeconds, _remainingBreakSeconds,
            _onBreak, fullscreen, away);
    }

    private void PublishStatus() => StatusChanged?.Invoke(GetStatusSnapshot());

    public BreakReminderService(SettingsService settings, Func<bool> fullscreenActive, Func<bool>? userAway = null)
    {
        _settings = settings;
        _fullscreenActive = fullscreenActive;
        _userAway = userAway ?? IsUserAway;
    }

    public void ApplySettings(bool resetTimer = false)
    {
        if (resetTimer)
        {
            ResetWorkTimer();
        }
        Start();
    }

    public void Start()
    {
        // 设置变化只更新数据，不重启计时器；首次计时也要等完整一秒。
        _timer ??= new Timer(Tick, null, 1000, 1000);
    }

    /// <summary>手动触发一次休息。</summary>
    public void StartBreakNow(bool longBreak = false)
    {
        BeginBreak(longBreak);
        PublishStatus();
    }

    /// <summary>推迟休息：将已工作计时往前回拨指定分钟数。</summary>
    public void SnoozeWork(int minutes)
    {
        if (_onBreak) return;
        _elapsedWorkSeconds = Math.Max(0, _elapsedWorkSeconds - minutes * 60);
        PublishStatus();
    }

    /// <summary>结束当前休息，立即恢复工作。</summary>
    public void SkipBreak()
    {
        if (!_onBreak) return;
        _onBreak = false;
        _elapsedWorkSeconds = 0;
        _remainingBreakSeconds = 0;
        BreakSkipped?.Invoke();
        BreakFinished?.Invoke(false);
        PublishStatus();
    }

    /// <summary>手动重置工作计时。</summary>
    public void ResetWorkTimer()
    {
        _elapsedWorkSeconds = 0;
        PublishStatus();
    }

    private void Tick(object? state)
    {
        TickCore();
        // 即使计时暂停也要通知，让界面能观察到全屏或离开状态的变化。
        PublishStatus();
    }

    private void TickCore()
    {
        var snapshot = GetStatusSnapshot();

        // 正在进行的休息是独立事实：提醒关闭或全屏期间也必须继续倒计时。
        if (snapshot.IsOnBreak)
        {
            _remainingBreakSeconds--;
            BreakTick?.Invoke(Math.Max(0, _remainingBreakSeconds));
            if (_remainingBreakSeconds <= 0)
            {
                _onBreak = false;
                _elapsedWorkSeconds = 0;
                BreakCompleted?.Invoke();
                BreakFinished?.Invoke(true);
            }
            return;
        }

        if (snapshot.State != BreakRunState.Working)
            return;

        var settings = _settings.Data;
        _elapsedWorkSeconds++;
        _workedSinceLongBreakSeconds++;
        _unrecordedWorkSeconds++;
        if (_unrecordedWorkSeconds >= 60)
        {
            _unrecordedWorkSeconds -= 60;
            MinuteWorked?.Invoke();
        }

        int workInterval = snapshot.WorkIntervalSeconds;
        WorkTick?.Invoke(_elapsedWorkSeconds, workInterval);

        // 休息前温和预告（提前 30 秒）。
        if (settings.PreBreakHeadsUpEnabled && workInterval - _elapsedWorkSeconds == 30)
            PreBreakNotice?.Invoke(30);

        // 到达工作间隔 → 判断是短休息还是长休息。
        if (_elapsedWorkSeconds >= workInterval)
        {
            bool isLong = settings.LongBreakEnabled &&
                _workedSinceLongBreakSeconds >= settings.LongBreakIntervalMinutes * 60;
            BeginBreak(isLong);
        }
    }

    private void BeginBreak(bool longBreak)
    {
        var s = _settings.Data;
        _onBreak = true;
        _remainingBreakSeconds = longBreak ? s.LongBreakSeconds : s.ShortBreakSeconds;
        _elapsedWorkSeconds = 0;

        if (longBreak)
            _workedSinceLongBreakSeconds = 0;

        BreakStarted?.Invoke(longBreak);
    }

    /// <summary>检测用户是否离开电脑（无输入超过 60 秒）。</summary>
    public static bool IsUserAway()
    {
        var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref lii)) return false;
        uint idleMs = (uint)Environment.TickCount - lii.dwTime;
        return idleMs > 60000;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
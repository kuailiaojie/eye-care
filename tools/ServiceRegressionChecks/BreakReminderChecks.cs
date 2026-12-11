using System.Reflection;
using EyeCare;
using EyeCare.Services;

internal static class BreakReminderChecks
{
    public static readonly (string Name, Action Run)[] All =
    {
        ("关闭自动提醒后手动休息仍能完成", ManualBreakFinishesWhenRemindersDisabled),
        ("休息过程中关闭自动提醒不会冻结倒计时", DisablingRemindersDoesNotFreezeBreak),
        ("关闭提醒状态优先且快照保留手动休息事实", ManualBreakReportsActiveStatus),
        ("连续修改设置不会增加尚未经过的工作秒数", ApplyingSettingsDoesNotAdvanceTime),
        ("应用设置后仍按秒产生工作进度", ApplyingSettingsStartsWorkTimer),
        ("跨休息的零散工作秒数累计为整分钟", ScreenMinutesSurviveBreakAndReset),
    };

    private static SettingsService Settings()
    {
        var settings = new SettingsService();
        settings.Data.SmartPause = false;
        settings.Data.ShortBreakSeconds = 5;
        return settings;
    }

    private static BreakReminderService Create(SettingsService settings)
        => new(settings, () => App.FullscreenPause.IsFullscreenActive, () => false);

    // 手动推进真实生产回调；不等待真实分钟，也不改变用户的空闲状态。
    private static void Tick(BreakReminderService service, int seconds)
    {
        var callback = typeof(BreakReminderService).GetMethod("Tick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        for (int i = 0; i < seconds; i++) callback.Invoke(service, new object?[] { null });
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void ManualBreakFinishesWhenRemindersDisabled()
    {
        var settings = Settings();
        settings.Data.BreakReminderEnabled = false;
        using var reminder = Create(settings);
        int completed = 0;
        reminder.BreakCompleted += () => completed++;
        reminder.StartBreakNow();
        Tick(reminder, 5);
        Require(!reminder.IsOnBreak && completed == 1, "5 秒手动休息没有正常完成");
    }

    private static void DisablingRemindersDoesNotFreezeBreak()
    {
        var settings = Settings();
        using var reminder = Create(settings);
        reminder.StartBreakNow();
        Tick(reminder, 2);
        settings.Data.BreakReminderEnabled = false;
        Tick(reminder, 3);
        Require(!reminder.IsOnBreak && reminder.RemainingBreakSeconds == 0, "关闭自动提醒冻结了正在进行的休息");
    }

    private static void ManualBreakReportsActiveStatus()
    {
        var settings = Settings();
        settings.Data.BreakReminderEnabled = false;
        using var reminder = Create(settings);
        reminder.StartBreakNow();
        Require(reminder.GetStatusSnapshot().ProgressPercent == 0 && reminder.GetStatusSnapshot().IsOnBreak,
            "关闭提醒时快照未保留手动休息事实或关闭状态");
    }

    private static void ApplyingSettingsDoesNotAdvanceTime()
    {
        var settings = Settings();
        using var reminder = Create(settings);
        using var ticked = new ManualResetEventSlim();
        reminder.WorkTick += (_, _) => ticked.Set();
        for (int i = 0; i < 10; i++) reminder.ApplySettings();
        Require(!ticked.Wait(TimeSpan.FromMilliseconds(250)) && reminder.ElapsedWorkSeconds == 0,
            "未经过一秒时，重复 ApplySettings 已推进了工作计时");
    }

    private static void ApplyingSettingsStartsWorkTimer()
    {
        var settings = Settings();
        using var reminder = Create(settings);
        using var ticked = new ManualResetEventSlim();
        reminder.WorkTick += (_, _) => ticked.Set();
        reminder.ApplySettings();
        Require(ticked.Wait(TimeSpan.FromSeconds(3)) && reminder.ElapsedWorkSeconds >= 1,
            "应用设置后工作计时器没有启动");
    }

    private static void ScreenMinutesSurviveBreakAndReset()
    {
        var settings = Settings();
        using var reminder = Create(settings);
        int minutes = 0;
        reminder.MinuteWorked += () => minutes++;
        Tick(reminder, 45);
        reminder.StartBreakNow();
        Tick(reminder, 5);
        Tick(reminder, 45);
        Require(minutes == 1, "45 秒工作 + 休息 + 45 秒工作没有累计出一分钟");
        reminder.ResetWorkTimer();
        Tick(reminder, 30);
        Require(minutes == 2, "重置本轮计时丢失了尚未记入统计的工作秒数");
    }
}

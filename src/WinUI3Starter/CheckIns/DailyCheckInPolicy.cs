namespace WinUI3Starter.CheckIns;

internal enum DailyCheckInState { Waiting, Running, Signed, AlreadySigned, Failed }

/// <summary>每日任务按照 Windows 当前本地日历计算，跨时区和夏令时均使用系统时区转换。</summary>
internal static class DailyCheckInPolicy
{
    internal static readonly TimeOnly ScheduledTime = new(5, 30);
    internal static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(15);

    internal static DateOnly LocalDay(DateTimeOffset now, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);

    internal static bool IsDue(DateTimeOffset now, TimeZoneInfo zone) =>
        TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime) >= ScheduledTime;

    internal static bool Complete(DailyCheckInState state) =>
        state is DailyCheckInState.Signed or DailyCheckInState.AlreadySigned;

    /// <summary>首次打开及到达本机签到时间时检查官方状态，已在计划时间后完成的当天任务不重复执行。</summary>
    internal static bool ShouldAttempt(DateTimeOffset now, TimeZoneInfo zone, DailyCheckInState? previous,
        DateTimeOffset? attemptedAt, bool force = false)
    {
        if (!attemptedAt.HasValue || LocalDay(attemptedAt.Value, zone) != LocalDay(now, zone)) return true;
        bool due = IsDue(now, zone);
        // 到达计划时间后重新确认一次官方状态，避免计划前查询到的是尚未刷新的游戏签到日。
        // 即使用户已经手动签过，官方状态查询也会阻止重复发送实际签到请求。
        if (due && !IsDue(attemptedAt.Value, zone)) return true;
        if (previous.HasValue && Complete(previous.Value)) return false;
        if (force) return true;
        if (!due) return false;
        return now - attemptedAt.Value >= RetryInterval;
    }
}

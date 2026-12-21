using HadalBot.HoYoLab;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WinUI3Starter.CheckIns;

namespace WinUI3Starter;

/// <summary>展示本机每日签到的真实状态，页面切换不会停止后台签到。</summary>
public sealed partial class DailyCheckInPage : Page
{
    private readonly DailyCheckInService _service = ((App)Application.Current).CheckIns;
    private bool _active;
    private bool _refreshing;

    public DailyCheckInPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _active = true;
        _service.Changed += OnChanged;
        Render();
        Motion.Reveal(ScheduleCard);
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _active = false;
        _service.Changed -= OnChanged;
    }

    private void OnChanged() => DispatcherQueue.TryEnqueue(() => { if (_active) Render(); });

    private void Render()
    {
        SchedulerLabel.Text = _service.SchedulerStatus;
        if (_service.Snapshot is not { } state) return;
        TimeZoneLabel.Text = state.TimeZone;
        TodayLabel.Text = state.LocalDate;
        int total = state.Roles.Count(row => row.Role is not null);
        int completed = state.Roles.Count(row => DailyCheckInPolicy.Complete(row.State));
        SummaryLabel.Text = total == 0 ? "未绑定游戏角色" : $"{completed} / {total} 已完成";
        RefreshLabel.Text = state.Due ? "检查并补签" : "刷新签到状态";
        WorkingRing.IsActive = state.Running || _refreshing;
        WorkingRing.Visibility = WorkingRing.IsActive ? Visibility.Visible : Visibility.Collapsed;
        RefreshButton.IsEnabled = !state.Running && !_refreshing;
        RoleRows.ItemsSource = state.Roles.Select(row => DailyCheckInRow.From(row, state.Due)).ToArray();
    }

    private async void RefreshCheckIns(object sender, RoutedEventArgs args)
    {
        _refreshing = true;
        Render();
        Motion.Confirm(RefreshButton);
        try { await _service.RefreshAsync(); }
        finally { _refreshing = false; if (_active) Render(); }
    }
}

/// <summary>将官方接口和本机日历状态转换为界面信息，未绑定角色保留明确的空状态。</summary>
public sealed record DailyCheckInRow(ImageSource Logo, string GameName, string RoleName, string Detail,
    string Status, Brush StatusForeground, Brush StatusBackground, string LastAttempt)
{
    internal static DailyCheckInRow From(CheckInRoleSnapshot row, bool due)
    {
        var (name, logo) = row.Game switch
        {
            Game.Genshin => ("原神", "GenshinLogo"),
            Game.StarRail => ("崩坏：星穹铁道", "StarRailLogo"),
            _ => ("绝区零", "ZenlessLogo")
        };
        var (status, detail, foreground, background) = row.Role is null
            ? ("未绑定", "当前账号没有对应游戏角色。", 0x526481u, 0xE4EAF2u)
            : row.State switch
            {
                DailyCheckInState.Signed => ("签到成功", "今日自动签到已完成。", 0x126B35u, 0xD5EEDF),
                DailyCheckInState.AlreadySigned => ("已签到", "官方已确认今日签到完成。", 0x126B35u, 0xD5EEDF),
                DailyCheckInState.Failed => ("待重试", row.Error ?? "签到未完成，稍后自动重试。", 0x9A5A09u, 0xF6E8D2),
                DailyCheckInState.Running => ("签到处理中", "正在请求官方签到接口。", 0x1156B9u, 0xD9E8FC),
                _ => ("待签到", due ? "等待执行今日签到。" : "将在本机时间 05:30 自动签到。", 0x526481u, 0xE4EAF2)
            };
        return new(new BitmapImage(new Uri($"ms-appx:///Assets/Home/{logo}.png")), name,
            row.Role is { } role ? $"{role.Nickname} · UID {role.Uid}" : "暂无角色",
            detail, status, UiPalette.Brush(foreground), UiPalette.Brush(background),
            row.AttemptedAt is { } time ? $"最近检查 {time.ToLocalTime():HH:mm:ss}" : "尚未检查");
    }
}

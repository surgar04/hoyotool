using System.Globalization;
using System.IO;
using System.Net.Http;
using HadalBot.HoYoLab;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage.Pickers;
using WinUI3Starter.Accounts;
using WinUI3Starter.Wishes;

namespace WinUI3Starter;

/// <summary>三个游戏共用导航和统计控件。仅在真实记录到达时填充表格。</summary>
public sealed partial class WishAnalysisPage : Page
{
    private readonly App _app = (App)Application.Current;
    private readonly Dictionary<(Game Game, string Uid, string Pool), WishUpdate> _session = [];
    private readonly Dictionary<(Game Game, string Uid), IReadOnlyList<string>> _gameLinks = [];
    private readonly CancellationTokenSource _lifetime = new();
    private DashboardShell? _shell;
    private CancellationTokenSource? _request;
    private Game _game;
    private GameRole? _role;
    private WishPool? _pool;
    private WishSummary? _summary;
    private WishRecordView[] _gold = [];
    private WishRecordView[] _records = [];
    private bool _switching;
    private bool _active;

    public WishAnalysisPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _shell = (DashboardShell)e.Parameter;
        _active = true;
        GenshinTab.IsChecked = true;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Stop();
        base.OnNavigatedFrom(e);
    }

    internal void Stop()
    {
        if (!_active) return;
        _active = false;
        _lifetime.Cancel();
        _lifetime.Dispose();
        _gameLinks.Clear();
    }

    private void ResizeLayout(object sender, SizeChangedEventArgs args)
    {
        if (args.NewSize.Width <= 0) return;
        BoardScale.Width = args.NewSize.Width;
    }

    private void ResizeIntervalTrack(object sender, SizeChangedEventArgs args) => SetIntervalFill(sender);

    private void RebindIntervalTrack(FrameworkElement sender, DataContextChangedEventArgs args) => SetIntervalFill(sender);

    private static void SetIntervalFill(object sender)
    {
        // 列表复用行容器时可能只换数据、不改宽度，因此尺寸和绑定变化都重算长度。
        if (sender is Grid { DataContext: WishRecordView row } track && track.Children.Count > 0 &&
            track.Children[0] is Border fill)
            fill.Width = track.ActualWidth * row.ProgressFraction;
    }

    private async void GameSelected(object sender, RoutedEventArgs args)
    {
        if (!_active || sender is not RadioButton { Tag: string game } || !Enum.TryParse(game, out _game)) return;
        _switching = true;
        var roles = _shell!.Binding.Roles.Where(role => role.Game == _game).OrderByDescending(role => role.Level)
            .Select(role => new RoleOption(role)).ToArray();
        RolePicker.ItemsSource = roles;
        RolePicker.SelectedIndex = roles.Length == 0 ? -1 : 0;
        RolePicker.Visibility = roles.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        _role = roles.FirstOrDefault()?.Role;
        RarityPicker.ItemsSource = _game == Game.ZenlessZoneZero ?
            new[] { "全部等级", "仅 S 级", "A 级及以上", "仅 B 级" } : ["全部稀有度", "仅五星", "四星及以上", "仅三星"];
        RarityPicker.SelectedIndex = _game == Game.ZenlessZoneZero ? 2 : 0;
        OrderPicker.SelectedIndex = 0;
        OrderPicker.Visibility = Visible(_game == Game.StarRail);
        TotalLabel.Text = "累计" + WishCatalog.Verb(_game);
        GoldLabel.Text = _game == Game.ZenlessZoneZero ? "S 级" : "五星";
        GoldColumnLabel.Text = GoldLabel.Text;
        TimelineTitle.Text = GoldLabel.Text + "出金时间线";
        PityFill.Background = new SolidColorBrush(_game switch
        {
            Game.Genshin => Windows.UI.Color.FromArgb(255, 55, 177, 189),
            Game.StarRail => Windows.UI.Color.FromArgb(255, 86, 139, 243),
            _ => Windows.UI.Color.FromArgb(255, 224, 170, 82),
        });
        _switching = false;
        var pools = WishCatalog.For(_game);
        // 绝区零默认展示设计图中的邦布分段，其他卡池可同位置切换。
        await SelectPoolAsync(_game == Game.ZenlessZoneZero ? pools[3] : pools[0]);
    }

    private async void RoleSelected(object sender, SelectionChangedEventArgs args)
    {
        if (_switching || !_active || RolePicker.SelectedItem is not RoleOption option || _pool is null) return;
        _role = option.Role;
        await SelectPoolAsync(_pool);
    }

    private async Task SelectPoolAsync(WishPool pool)
    {
        _pool = pool;
        GoldColumnLabel.Text = _game == Game.ZenlessZoneZero && pool.Code == "GACHA_TYPE_BANGBOO" ? "邦布" : GoldLabel.Text;
        RenderPoolButtons();
        SetResult(null, "等待同步");
        Status(null);
        if (_role is null)
        {
            _request?.Cancel();
            SetResult(null, "未绑定角色");
            Status("当前 HoYoLAB 账号没有这个游戏的国际服角色。");
            return;
        }
        await LoadAsync(refresh: false);
    }

    private void RenderPoolButtons()
    {
        PoolButtons.Children.Clear();
        var pools = WishCatalog.For(_game);
        foreach (var pool in pools.Where(pool => !pool.Additional))
        {
            if (PoolButtons.Children.Count > 0)
                PoolButtons.Children.Add(new Border { Width = 1, Height = 24, Background = Brush("WishRule"), VerticalAlignment = VerticalAlignment.Center });
            var button = new ToggleButton
            {
                Content = pool.Label, Tag = pool, IsChecked = pool == _pool, Height = 42, FontSize = 20,
                CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(22, 3, 22, 4),
                Background = pool == _pool ? Brush("WishSelected") : new SolidColorBrush(Colors.Transparent),
                BorderBrush = pool == _pool ? Brush("WishRule") : new SolidColorBrush(Colors.Transparent),
                Foreground = pool == _pool ? Brush("WishAccent") : Brush("WishInk"),
            };
            button.Click += PoolClicked;
            PoolButtons.Children.Add(button);
        }
        if (!pools.Any(pool => pool.Additional)) return;
        var more = new Button
        {
            Content = _pool is { Additional: true } poolSelected ? poolSelected.Label : "更多",
            Style = (Style)Resources["WishButton"], Height = 40, Padding = new Thickness(16, 2, 16, 3),
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
        };
        var menu = new MenuFlyout();
        foreach (var pool in pools.Where(pool => pool.Additional))
        {
            var item = new MenuFlyoutItem { Text = pool.Label, Tag = pool };
            item.Click += PoolClicked;
            menu.Items.Add(item);
        }
        more.Flyout = menu;
        PoolButtons.Children.Add(more);
    }

    private async void PoolClicked(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: WishPool pool })
        {
            if (pool == _pool && sender is ToggleButton toggle)
                toggle.IsChecked = true;
            else if (pool != _pool)
                await SelectPoolAsync(pool);
        }
    }

    private async void RefreshClicked(object sender, RoutedEventArgs args) => await LoadAsync(refresh: true, officialOnly: true);

    private async Task LoadAsync(bool refresh, bool localOnly = false, bool officialOnly = false)
    {
        if (!_active || _role is not { } role || _pool is not { } pool || _shell is null) return;
        _request?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _request = request;
        var ct = request.Token;
        var accountId = _shell.Binding.Profile.HoyolabId;
        var key = (role.Game, role.Uid, pool.Code);
        try
        {
            if (!refresh && !localOnly && _session.TryGetValue(key, out var session))
            {
                SetResult(session, session.Label);
                return;
            }
            var saved = await WishStore.ReadAsync(accountId, role, pool, ct);
            if (!Current(request)) return;
            if (saved.Length > 0)
                SetResult(new(WishAnalysis.Build(saved), Official: false), "本机记录");
            if (localOnly)
            {
                _session.Remove(key);
                return;
            }
            var links = officialOnly ? null : _gameLinks.GetValueOrDefault((role.Game, role.Uid));
            // 星铁免链接接口只有五星，已有完整逐抽时保留逐抽。导入链接可更新至最新记录。
            if (saved.Length > 0 && role.Game == Game.StarRail && links is null)
            {
                if (refresh) Status("已读取本机逐抽记录。更新完整记录请使用游戏内跃迁链接。");
                return;
            }
            Status((links is null ? "正在读取官方" : "正在读取游戏内") + WishCatalog.Verb(role.Game) + "记录…", busy: true);
            var update = await ReadCurrentPoolAsync(role, pool, links, ct);
            if (!Current(request)) return;
            _session[key] = update;
            SetResult(update, update.Label);
            Status(update.Summary.SummaryOnly ? "官方摘要仅含五星。逐抽记录可通过游戏内链接或 UIGF 文件导入。" : null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) when (error is HoyolabException or HttpRequestException or InvalidDataException or IOException
            or UnauthorizedAccessException or System.Text.Json.JsonException or OperationCanceledException)
        {
            if (!Current(request)) return;
            var message = error switch
            {
                HoyolabException { Code: ErrorCode.Expired } => "官方授权已失效。可重新登录或导入有效的游戏内记录链接。",
                HoyolabException { Retcode: -110 } or HoyolabException { HttpStatus: 429 } =>
                    "官方服务暂时限制同步频率，请稍后重试。",
                HoyolabException { Code: ErrorCode.Validation } validation => validation.Message,
                HoyolabException { Retcode: { } code } => $"官方服务无法同步（错误码 {code}）。可重试或导入 UIGF 文件。",
                InvalidDataException data => data.Message,
                IOException or UnauthorizedAccessException => "暂时无法读取或保存本机记录。",
                _ => "官方服务暂时不可用。可重试或导入记录。",
            };
            if (_summary is null) SetResult(null, "同步失败");
            Status(message);
        }
        finally
        {
            if (ReferenceEquals(request, _request))
                _request = null;
        }
    }

    private bool Current(CancellationTokenSource request) => _active && ReferenceEquals(request, _request) && !request.IsCancellationRequested;

    private async Task<WishUpdate> ReadCurrentPoolAsync(GameRole role, WishPool pool, IReadOnlyList<string>? links, CancellationToken ct)
    {
        var account = _shell!.Binding.AccountNo;
        if (links is null) return await _app.Accounts.ReadWishHistoryAsync(account, role, pool, null, ct);

        // 缓存可包含不同角色和不同会话。每笔返回的 UID 仍由数据层逐行校验。
        for (var index = 0; index < links.Count; index++)
        {
            var link = links[index];
            try
            {
                var result = await _app.Accounts.ReadWishHistoryAsync(account, role, pool, link, ct);
                if (index > 0 && _active && !ct.IsCancellationRequested)
                    _gameLinks[(role.Game, role.Uid)] = [link, .. links.Where(candidate => candidate != link)];
                return result;
            }
            catch (HoyolabException error) when (index + 1 < links.Count &&
                error.Code is ErrorCode.Expired or ErrorCode.Verification) { }
        }
        throw new HoyolabException(ErrorCode.Expired, "缓存中的游戏记录授权已失效。");
    }

    private async void ReadInstalledGame(object sender, RoutedEventArgs args) => await DiscoverGameAsync(null);

    private async void ChooseGameFolder(object sender, RoutedEventArgs args)
    {
        if (!_active || _role is not { } role) return;
        var picker = new FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _app.MainWindowHandle);
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (_active && _role == role && folder is not null)
            await DiscoverGameAsync(folder.Path);
    }

    private async Task DiscoverGameAsync(string? folder)
    {
        if (!_active || _role is not { } role) return;
        _request?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _request = request;
        var ct = request.Token;
        Status("正在定位国际服游戏并读取记录缓存…", busy: true, canCancel: true);
        try
        {
            var links = await Task.Run(() => GameHistoryDiscovery.Find(role, folder, ct, () =>
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (Current(request)) Status("正在搜索本机磁盘上的游戏安装目录…", busy: true, canCancel: true);
                })), ct);
            if (!Current(request)) return;
            _gameLinks[(role.Game, role.Uid)] = links;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (Current(request))
                Status(error is InvalidDataException ? error.Message : "无法读取本机游戏文件。可手动选择安装目录。");
            return;
        }
        finally
        {
            if (ReferenceEquals(request, _request)) _request = null;
        }
        await LoadAsync(refresh: true);
    }

    private void CancelSearch(object sender, RoutedEventArgs args)
    {
        _request?.Cancel();
        Status("已停止查找游戏目录。");
    }

    private async void ImportLink(object sender, RoutedEventArgs args)
    {
        if (_role is not { } role || _pool is not { } pool || !_active) return;
        var input = new PasswordBox
        {
            PlaceholderText = "粘贴游戏内记录链接", Header = "游戏内记录链接",

        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = "导入" + WishCatalog.Verb(role.Game) + "记录",
            Content = input, PrimaryButtonText = "同步当前卡池", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || !_active || role != _role || pool != _pool) return;
        var link = WishAuthorization.Normalize(input.Password, role);
        input.Password = "";
        if (link is null)
        {
            Status("请粘贴当前国际服游戏角色的完整记录链接。");
            return;
        }
        _gameLinks[(role.Game, role.Uid)] = [link];
        await LoadAsync(refresh: true);
    }

    private async void ImportFile(object sender, RoutedEventArgs args)
    {
        if (_role is not { } role || !_active || _shell is null) return;
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _app.MainWindowHandle);
        picker.FileTypeFilter.Add(".json");
        var lifetime = _lifetime.Token;
        try
        {
            var file = await picker.PickSingleFileAsync();
            if (file is null || !_active || _role != role) return;
            _request?.Cancel();
            Status("正在校验并合并 UIGF 记录…", busy: true);
            await using var stream = await file.OpenStreamForReadAsync();
            var count = await WishStore.ImportAsync(_shell.Binding.Profile.HoyolabId, role, stream, lifetime);
            if (!_active || _role != role) return;
            foreach (var key in _session.Keys.Where(key => key.Game == role.Game && key.Uid == role.Uid).ToArray())
                _session.Remove(key);
            await LoadAsync(refresh: false, localOnly: true);
            Status($"已处理 {count:N0} 条记录，重复记录自动合并。");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is System.Text.Json.JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (_active && _role == role)
                Status(error is InvalidDataException ? error.Message : "无法读取此 UIGF 文件，请检查文件格式。");
        }
    }

    private void SetResult(WishUpdate? result, string source)
    {
        var summary = _summary = result?.Summary;
        SourceLabel.Text = source;
        var limit = _pool?.Limit;
        TotalValue.Text = summary is null ? "—" : summary.SummaryOnly ? $"≥ {summary.Count:N0}" : $"{summary.Count:N0}";
        GoldValue.Text = summary is null ? "—" : $"{summary.Gold.Count:N0}";
        AverageValue.Text = summary?.Intervals is { Length: > 0 } intervals ?
            $"{intervals.Average():F1} 抽" : "—";
        PityValue.Text = summary?.Pity is { } pity
            ? $"{(summary.PityIsMinimum ? "≥ " : "")}{pity}{(limit is { } max ? $" / {max}" : " 抽")}" : "—";
        var progress = summary?.Pity is { } known && limit is > 0 ? Math.Min(100, 100.0 * known / limit.Value) : 0;
        PityFillColumn.Width = new GridLength(progress, GridUnitType.Star);
        PityRemainingColumn.Width = new GridLength(100 - progress, GridUnitType.Star);
        TargetBadge.Visibility = Visible(_game == Game.ZenlessZoneZero && _pool?.Code == "GACHA_TYPE_BANGBOO");
        TargetLabel.Text = result?.Target is { Length: > 0 } target ? "当前定向  " + target : "当前定向  未获取";
        PoolNote.Text = summary switch
        {
            { SummaryOnly: true } => "五星摘要 · 抽数为已覆盖区间",
            { Gold.Count: > 0 } when summary.Gold.Any(row => !row.Complete) => "区间不完整的记录未计入均值",
            _ => "",
        };
        Review.Text = summary?.Intervals is { Length: > 0 } values ?
            $"{values.Length} 个完整区间，平均 {values.Average():F1} 抽，最短 {values.Min()} 抽，最长 {values.Max()} 抽" :
            "完整出金区间不足";
        var portraits = WishPortraits.Shared.Value;
        _gold = summary?.Gold.Select(row => new WishRecordView(row, _game, limit, portraits)).ToArray() ?? [];
        var goldByNumber = _gold.Where(row => row.Record.Number > 0).ToDictionary(view => view.Record.Number);
        _records = summary?.Rows.Select(row => goldByNumber.TryGetValue(row.Number, out var view)
            ? view : new WishRecordView(row, _game, limit, portraits)).ToArray() ?? [];
        GoldList.ItemsSource = _gold;
        Motion.Reveal(GoldList, 0, 8);
        GoldEmpty.Visibility = Visible(_gold.Length == 0);
        RecordsEmpty.Text = summary?.SummaryOnly == true ? "官方摘要未提供逐抽数据\n导入跃迁链接或 UIGF 文件后可查看" : "暂无逐抽记录";
        FilterChanged(this, null!);
        var selected = _game == Game.StarRail ? _gold.FirstOrDefault() : null;
        ShowDetail(selected);
    }

    private void FilterChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_switching || !_active) return;
        var filtered = RarityPicker.SelectedIndex switch
        {
            1 => _records.Where(view => view.Record.Pull.Rank == 5),
            2 => _records.Where(view => view.Record.Pull.Rank >= 4),
            3 => _records.Where(view => view.Record.Pull.Rank == 3),
            _ => _records.AsEnumerable(),
        };
        var displayed = (OrderPicker.SelectedIndex == 1 ? filtered.Reverse() : filtered).ToArray();
        RecordList.ItemsSource = displayed;
        if (displayed.Length > 0) Motion.Reveal(RecordList, 30, 6);
        RecordsEmpty.Visibility = Visible(displayed.Length == 0);
        if (displayed.Length > 0)
            RecordList.ScrollIntoView(displayed[0]);
    }

    private void RecordClicked(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is WishRecordView view)
            ShowDetail(view);
    }

    private void ShowDetail(WishRecordView? item)
    {
        var show = item is not null;
        TimelinePanel.Visibility = Visible(!show);
        DetailPanel.Visibility = Visible(show);
        Grid.SetColumn(RecordsPanel, show ? 0 : 1);
        PrimaryColumn.Width = new GridLength(show ? 46 : 63, GridUnitType.Star);
        SecondaryColumn.Width = new GridLength(show ? 54 : 37, GridUnitType.Star);
        LatestButton.Visibility = Visible(show && _records.Length > 0);
        if (item is null)
        {
            RecordList.SelectedItem = null;
            return;
        }
        DetailDecoration.Visibility = Visible(_game == Game.StarRail);
        DetailName.Text = item.Name;
        DetailImage.Source = item.Portrait;
        DetailImageFrame.Visibility = item.PortraitVisibility;
        DetailPosition.Text = item.Position.Length > 0 ? item.Position : "官方未提供序号";
        DetailBadge.Visibility = item.BadgeVisibility;
        DetailUp.Text = item.Badge;
        DetailInterval.Text = item.Record.Interval.HasValue ? item.Interval : "—";
        DetailBefore.Text = item.Record is { Complete: true, Interval: { } interval } ? $"{interval - 1} 抽" : "—";
        DetailPrevious.Text = item.Record.Previous is { } previous ? $"第 {previous} 抽" : "—";
        DetailRank.Text = item.Rank;
        DetailTime.Text = item.Record.Pull.Time is null ? "官方未提供时间" : item.Time + " · 游戏区服时间";
        DetailRecent.Text = "近期出金  " + string.Join("   ", _gold.Where(view => !ReferenceEquals(view, item)).Take(3)
            .Select(view => view.Name + " " + view.Interval));
        DetailReview.Text = item.Record is { Complete: true, Interval: { } current } && _summary?.Intervals is { Length: > 1 } intervals
            ? $"本次 {current} 抽 · 本池完整出金间隔均值 {intervals.Average():F1} 抽" : "";
        if (RecordList.Items.Contains(item))
        {
            RecordList.SelectedItem = item;
            RecordList.ScrollIntoView(item);
        }
    }

    private void CloseDetails(object sender, RoutedEventArgs args) => ShowDetail(null);

    private void ScrollLatest(object sender, RoutedEventArgs args)
    {
        OrderPicker.SelectedIndex = 0;
        if (RecordList.Items.Count > 0) RecordList.ScrollIntoView(RecordList.Items[0], ScrollIntoViewAlignment.Leading);
    }

    private void Status(string? text, bool busy = false, bool canCancel = false)
    {
        StatusBar.Visibility = Visible(text is not null);
        StatusLabel.Text = text ?? "";
        SyncRing.IsActive = busy;
        SyncRing.Visibility = Visible(busy);
        CancelSearchButton.Visibility = Visible(canCancel);
    }

    private Brush Brush(string key) => (Brush)Resources[key];
    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private sealed record RoleOption(GameRole Role)
    {
        public string Label => $"{Role.Nickname} · {Role.Uid}";
    }
}

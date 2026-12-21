using HadalBot.HoYoLab;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using WinUI3Starter.Accounts;

namespace WinUI3Starter;

/// <summary>按游戏读取账号完整角色名单，页内筛选和排序复用同一份上游结果。</summary>
public sealed partial class CharacterShowcasePage : Page
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<Game, Task<RosterView>> _loads = new();
    private DashboardShell? _shell;
    private Task<CharacterPortraitLibrary>? _library;
    private Game _game;
    private RosterView? _current;
    private bool _updatingFilters;
    private bool _reloadOnReturn;

    public CharacterShowcasePage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (_shell is null)
        {
            _shell = (DashboardShell)e.Parameter;
            GenshinTab.IsChecked = true;
        }
        else if (_reloadOnReturn)
        {
            _reloadOnReturn = false;
            _ = ShowGameAsync(_game);
        }
    }

    private async void GameChanged(object sender, RoutedEventArgs args)
    {
        if (_shell is null) return;
        _game = ReferenceEquals(sender, StarRailTab) ? Game.StarRail :
            ReferenceEquals(sender, ZenlessTab) ? Game.ZenlessZoneZero : Game.Genshin;
        await ShowGameAsync(_game);
    }

    private async void Retry(object sender, RoutedEventArgs args)
    {
        _loads.Remove(_game);
        await ShowGameAsync(_game);
    }

    private async Task ShowGameAsync(Game game)
    {
        if (_shell is not { } shell || _lifetime.IsCancellationRequested) return;
        if (!_loads.TryGetValue(game, out var task))
            _loads[game] = task = LoadGameAsync(shell.Binding.AccountNo, game);
        if (!task.IsCompleted)
        {
            _current = null;
            CharacterGrid.ItemsSource = null;
            AutomationProperties.SetHelpText(CharacterGrid, "");
            SetStatus("正在读取已拥有角色…", loading: true);
        }
        var view = await task;
        // 异步响应可能晚于标签切换。仍缓存该游戏，但只更新当前选中的列表。
        if (_lifetime.IsCancellationRequested || game != _game ||
            !_loads.TryGetValue(game, out var currentTask) || task != currentTask) return;
        _current = view;
        _updatingFilters = true;
        ElementFilter.ItemsSource = new[] { "全部元素" }.Concat(view.Characters.Select(character => character.Element)
            .Where(element => element.Length != 0).Distinct().Order(StringComparer.CurrentCulture)).ToArray();
        ElementFilter.SelectedIndex = 0;
        _updatingFilters = false;
        ApplyFilters();
        Motion.Reveal(CharacterGrid, 0, 10);
    }

    private async Task<RosterView> LoadGameAsync(int accountNo, Game game)
    {
        try
        {
            var libraryTask = _library ??= Task.Run(CharacterPortraitLibrary.Load);
            var accounts = ((App)Application.Current).Accounts;
            var roster = await accounts.ReadCharacterRosterAsync(accountNo, game, _lifetime.Token);
            var library = await libraryTask;
            return new(roster.Role is not null, roster.Characters.Select(character =>
                new ShowcaseCharacterView(game, character, library)).ToArray(), null);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return new(false, [], null); }
        catch (HoyolabException error)
        {
            var message = error.Code is ErrorCode.Expired or ErrorCode.Verification
                ? "账号需要重新验证，请点击右上角切换账号重新登录。" : "暂时无法读取已拥有角色，请稍后重试。";
            return new(true, [], message);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or
            HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
        {
            return new(true, [], "暂时无法读取角色数据，请重试。");
        }
    }

    private void SearchChanged(object sender, TextChangedEventArgs args) => ApplyFilters();
    private void FilterChanged(object sender, SelectionChangedEventArgs args) => ApplyFilters();

    private void OpenCharacter(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is ShowcaseCharacterView character) _shell?.OpenCharacter(character);
    }

    private void ApplyFilters()
    {
        if (_updatingFilters || _current is not { } view) return;
        var query = CharacterSearch.Text.Trim();
        var element = ElementFilter.SelectedIndex > 0 ? ElementFilter.SelectedItem as string : null;
        IEnumerable<ShowcaseCharacterView> filtered = view.Characters.Where(character =>
            (element is null || character.Element == element) &&
            (query.Length == 0 || character.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)));
        filtered = SortOrder.SelectedIndex switch
        {
            1 => filtered.OrderBy(character => character.Level ?? long.MaxValue),
            2 => filtered.OrderBy(character => character.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => filtered.OrderByDescending(character => character.Level ?? -1),
        };
        var visible = filtered.ToArray();
        CharacterGrid.ItemsSource = visible;
        AutomationProperties.SetHelpText(CharacterGrid, $"已拥有 {view.Characters.Length} 位角色，当前显示 {visible.Length} 位");
        if (visible.Length > 0) CharacterGrid.ScrollIntoView(visible[0]);
        SetStatus(view.Error ?? (!view.Bound ? "当前账号没有绑定这个游戏角色。" :
            view.Characters.Length == 0 ? "这个游戏暂无已拥有角色。" :
            visible.Length == 0 ? "没有符合当前筛选条件的角色。" : ""), retry: view.Error is not null);
    }

    private void SetStatus(string message, bool loading = false, bool retry = false)
    {
        StatusPanel.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RosterStatus.Text = message;
        RosterLoading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        RosterLoading.IsActive = loading;
        RetryRoster.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ResizeTiles(object sender, RoutedEventArgs args)
    {
        if (CharacterGrid.ItemsPanelRoot is not ItemsWrapGrid panel || CharacterGrid.ActualWidth <= 0) return;
        double available = Math.Max(1, CharacterGrid.ActualWidth - CharacterGrid.Padding.Left - CharacterGrid.Padding.Right - 6);
        int columns = Math.Clamp((int)(available / 115), 1, 8);
        panel.ItemWidth = Math.Floor(available / columns);
    }

    private void ToolbarSizeChanged(object sender, SizeChangedEventArgs args)
    {
        bool wide = args.NewSize.Width >= 650;
        Grid.SetRow(RosterFilters, wide ? 0 : 1);
        Grid.SetColumn(RosterFilters, wide ? 1 : 0);
        Grid.SetColumnSpan(RosterFilters, wide ? 1 : 2);
        RosterFilters.Width = wide ? 532 : double.NaN;
        RosterFilters.Margin = wide ? default : new Thickness(0, 8, 0, 0);
    }

    internal void InvalidateRosters()
    {
        // 设置页刷新后，下次打开时重新读取。正在读取的请求继续复用，避免同一账号重复查询。
        foreach (var game in _loads.Where(load => load.Value.IsCompleted).Select(load => load.Key).ToArray())
            _loads.Remove(game);
        _reloadOnReturn = true;
    }

    internal void InvalidateResources()
    {
        _library = null;
        InvalidateRosters();
    }

    internal async Task StopAsync()
    {
        _lifetime.Cancel();
        await Task.WhenAll(_loads.Values);
        _lifetime.Dispose();
    }

    private sealed record RosterView(bool Bound, ShowcaseCharacterView[] Characters, string? Error);
}

internal sealed class ShowcaseCharacterView
{
    private static readonly Brush NormalLevelFill = UiPalette.Brush(0xD9E5F4);
    private static readonly Brush MilestoneLevelFill = UiPalette.Brush(0xC5D9F5);
    private static readonly Brush MilestoneLevelBorder = UiPalette.Brush(0xA8C2E6);
    private static readonly Brush InvisibleBorder = UiPalette.Brush(0, 0);
    private static readonly Dictionary<string, Brush> PortraitColors = new()
    {
        ["火"] = UiPalette.Brush(0xF0D8D2), ["水"] = UiPalette.Brush(0xCEDFF4),
        ["风"] = UiPalette.Brush(0xD4E9E5), ["雷"] = UiPalette.Brush(0xDBDAF1),
        ["电"] = UiPalette.Brush(0xDBDAF1), ["草"] = UiPalette.Brush(0xDEE9CF),
        ["冰"] = UiPalette.Brush(0xDCE8F4), ["岩"] = UiPalette.Brush(0xEFE4CC),
        ["量子"] = UiPalette.Brush(0xDCDFF4), ["虚数"] = UiPalette.Brush(0xEEE6D2),
        ["以太"] = UiPalette.Brush(0xE8DDF2), ["物理"] = UiPalette.Brush(0xE2E8EE),
    };

    private static readonly Brush GenshinFallback = UiPalette.Brush(0xDCEEF0);
    private static readonly Brush StarRailFallback = UiPalette.Brush(0xE2EAFB);
    private static readonly Brush ZenlessFallback = UiPalette.Brush(0xF4EBE3);

    private readonly Uri[] _portraits;
    private readonly bool _isMaxRank;
    private BitmapImage? _portrait;

    public ShowcaseCharacterView(Game game, OwnedCharacter character, CharacterPortraitLibrary library)
    {
        Game = game;
        Id = character.Id;
        Name = character.Name;
        Level = character.Level;
        _isMaxRank = character.IsHighRarityMaxRank;
        Element = NormalizeElement(game, character.Element);
        if (Element.Length == 0)
            Element = NormalizeElement(game, library.Element(game, character.Id) ?? "");
        _portraits = library.Candidates(game, character);
        PortraitBrush = PortraitColors.GetValueOrDefault(Element, game switch
        {
            Game.Genshin => GenshinFallback,
            Game.StarRail => StarRailFallback,
            _ => ZenlessFallback,
        });
    }

    public string Name { get; }
    internal Game Game { get; }
    internal string Id { get; }
    public long? Level { get; }
    public string Element { get; }
    private bool IsLevel100 => Level == 100;
    public string LevelText => Level is { } level ? $"Lv.{level}" : "等级未知";
    public string AccessibleName => _isMaxRank ? $"{Name}，{LevelText}，满命 {Element}" : $"{Name}，{LevelText} {Element}";
    public Visibility MaxRankVisibility => _isMaxRank ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MilestoneVisibility => IsLevel100 || _isMaxRank ? Visibility.Visible : Visibility.Collapsed;
    public Brush LevelBrush => IsLevel100 ? MilestoneLevelFill : NormalLevelFill;
    public Brush LevelBorderBrush => IsLevel100 ? MilestoneLevelBorder : InvisibleBorder;
    public Windows.UI.Text.FontWeight LevelWeight => IsLevel100 ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
    public Brush PortraitBrush { get; }
    public Visibility MissingPortraitVisibility => _portraits.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    public BitmapImage? Portrait => _portraits.Length == 0 ? null : _portrait ??= CreatePortrait();

    private BitmapImage CreatePortrait()
    {
        // 只有进入虚拟化视口的项目才开始解码。失败时继续尝试素材库中的下一张图。
        var image = new BitmapImage { DecodePixelWidth = 224 };
        int index = 0;
        image.ImageFailed += (_, _) =>
        {
            if (++index < _portraits.Length) image.UriSource = _portraits[index];
        };
        image.UriSource = _portraits[index];
        return image;
    }

    internal static string NormalizeElement(Game game, string source) => (game, source.Trim().ToLowerInvariant()) switch
    {
        (Game.ZenlessZoneZero, "200") or (Game.StarRail, "1") or (_, "physical" or "物理") => "物理",
        (Game.ZenlessZoneZero, "201") or (Game.StarRail, "2") or (_, "fire" or "pyro" or "火") => "火",
        (Game.ZenlessZoneZero, "202") or (Game.StarRail, "3") or (_, "ice" or "cryo" or "冰") => "冰",
        (Game.ZenlessZoneZero, "203") or (Game.StarRail, "4" or "8") or (_, "electric" or "lightning" or "electro" or "雷" or "电") =>
            game == Game.ZenlessZoneZero ? "电" : "雷",
        (Game.ZenlessZoneZero, "204") or (Game.StarRail, "5") or (_, "wind" or "anemo" or "风") => "风",
        (Game.ZenlessZoneZero, "205") or (_, "ether" or "以太") => "以太",
        (Game.StarRail, "6") or (_, "quantum" or "量子") => "量子",
        (Game.StarRail, "7") or (_, "imaginary" or "虚数") => "虚数",
        (_, "hydro" or "水") => "水",
        (_, "geo" or "岩") => "岩",
        (_, "dendro" or "草") => "草",
        _ => "",
    };
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinUI3Starter;

/// <summary>桌面和分享图复用同一组区块及数据显示，只改变排版和卡片密度。</summary>
public sealed partial class CharacterPanelContent : UserControl
{
    private CharacterPanelView? _view;
    private bool _portrait;

    public CharacterPanelContent() => InitializeComponent();

    internal void Show(CharacterPanelView view)
    {
        _view = view;
        PanelBody.DataContext = view;
        var split = view.Stats.Count / 2 + view.Stats.Count % 2;
        StatsLeft.ItemsSource = view.Stats.Take(split).ToArray();
        StatsRight.ItemsSource = view.Stats.Skip(split).ToArray();
        GearLeft.ItemsSource = view.Pieces.Where((_, index) => index % 2 == 0).ToArray();
        GearRight.ItemsSource = view.Pieces.Where((_, index) => index % 2 != 0).ToArray();
        ResizeSkillRow();
        SizeSkills(this, new RoutedEventArgs());
    }

    internal void SetPortrait(bool portrait)
    {
        if (_portrait == portrait) return;
        _portrait = portrait;
        // 横屏让属性和伤害并排。分享图把完整的伤害表挪到装备下方，避免纵向画幅压窄表格。
        PanelBody.ColumnDefinitions[0].Width = new GridLength(portrait ? 39 : 25.55, GridUnitType.Star);
        PanelBody.ColumnDefinitions[1].Width = new GridLength(portrait ? 61 : 33.3, GridUnitType.Star);
        PanelBody.ColumnDefinitions[2].Width = new GridLength(portrait ? 0 : 41.15, GridUnitType.Star);
        PanelBody.ColumnSpacing = portrait ? 10 : 8;
        Grid.SetRow(DamageCard, portrait ? 3 : 0);
        Grid.SetColumn(DamageCard, portrait ? 0 : 2);
        Grid.SetColumnSpan(DamageCard, portrait ? 2 : 1);
        Grid.SetColumnSpan(WeaponCard, portrait ? 2 : 3);
        Grid.SetColumnSpan(GearCard, portrait ? 2 : 3);
        WeaponDivider.Visibility = portrait ? Visibility.Collapsed : Visibility.Visible;
        WeaponStrip.ColumnDefinitions[1].Width = new GridLength(portrait ? 0 : 1);
        WeaponStrip.ColumnDefinitions[2].Width = new GridLength(portrait ? 0 : 0.72,
            portrait ? GridUnitType.Pixel : GridUnitType.Star);
        if (WeaponStrip.RowDefinitions.Count == 0)
        {
            WeaponStrip.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            WeaponStrip.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        Grid.SetColumn(ScoreStrip, portrait ? 0 : 2);
        Grid.SetRow(ScoreStrip, portrait ? 1 : 0);
        ScoreStrip.Margin = portrait ? new Thickness(6, 5, 6, 4) : default;
        var template = (DataTemplate)Resources[portrait ? "PortraitGearTemplate" : "GearTemplate"];
        GearLeft.ItemTemplate = template;
        GearRight.ItemTemplate = template;
        // 背景属于报告内容。导出透明边距会随图片查看器的主题改变颜色。
        PanelBody.Background = portrait ? (Brush)Resources["ReportBackdrop"] : null;
        PanelBody.Padding = portrait ? new Thickness(14) : default;
        ResizeSkillRow();
        SizeSkills(this, new RoutedEventArgs());
    }

    private void ResizeSkillRow()
    {
        int count = _view?.Skills.Count ?? 0;
        HeroGrid.RowDefinitions[1].Height = new GridLength(count > 4 ? (_portrait ? 150 : 90) : 74);
    }

    private void SizeSkills(object sender, RoutedEventArgs args)
    {
        if (_view?.Skills.Count is > 0 && SkillItems.ItemsPanelRoot is ItemsWrapGrid panel && SkillItems.ActualWidth > 0)
        {
            int columns = _portrait && _view.Skills.Count > 4 ? 3 : _view.Skills.Count;
            panel.ItemWidth = Math.Floor(SkillItems.ActualWidth / columns);
        }
    }
}

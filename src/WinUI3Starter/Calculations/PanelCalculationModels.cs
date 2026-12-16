using System.Text.Json;

namespace WinUI3Starter.Calculations;

public enum PanelGame { Genshin, StarRail, ZenlessZoneZero }

/// <summary>官方角色详情和选填的官方推荐词条。只传角色数据，无需账号凭证。</summary>
public sealed record CharacterPanelInput(PanelGame Game, JsonElement Detail, JsonElement? Recommendation = null);

public sealed record PanelSection<T>(T? Value, string? Error) where T : class;

public sealed record CharacterPanelCalculation(string CharacterName, int CharacterId, int Level, int Rank, string WeaponName,
    Dictionary<string, double> Attributes, IReadOnlyDictionary<string, PanelAttributeBreakdown>? AttributeBreakdown,
    PanelSection<PanelEquipmentScore>? Score, PanelSection<PanelDamage>? Damage);

public sealed record PanelAttributeBreakdown(double? Base, double? Plus, double? Pct);

public sealed record PanelEquipmentScore(string ScoreRule, double TotalScore, int TotalHits, string ScoreClass,
    Dictionary<string, int> Sets, Dictionary<string, double> Weights, PanelEquipmentPiece[] Pieces);

public sealed record PanelEquipmentPiece(int Position, string PositionName, string Name, string Icon,
    string SetName, int Level, double Score, string ScoreClass, int HitCount,
    PanelEquipmentAttribute Main, PanelEquipmentAttribute[] Attributes);

public sealed record PanelEquipmentAttribute(string Key, string Title, string Value, double Score,
    int PropertyType, int Upgrades, bool Recommended);

/// <summary>规则类型区分角色专属规则、通用规则、绝区零估算、参考倍率及暂不支持。</summary>
public sealed record PanelDamage(string CharacterName, int Level, string RuleType, PanelDamageRow[] Damages,
    string[] Notes, string? EnemyName, int? EnemyLevel, string? RuleAuthor,
    Dictionary<string, int>? ArtifactSets);

public sealed record PanelDamageRow(string Title, double Critical, double Average, double? Multiplier);

public sealed record PanelRotationResult(string Game, PanelRotationMember[] Members, double Critical,
    double Average, string? EnemyName, int EnemyLevel, string[] Warnings);

public sealed record PanelRotationMember(string CharacterName, string Rotation, PanelRotationDamage[] Actions,
    double Critical, double Average);

public sealed record PanelRotationDamage(PanelRotationAction Action, string? MatchedTitle, double Critical, double Average);

public sealed record PanelRotationAction(string Kind, string Input, int Count, int? Stage, int? RowIndex);

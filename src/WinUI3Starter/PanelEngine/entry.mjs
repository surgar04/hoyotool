import { stdin, stdout, stderr } from 'node:process';
import { object, text, number } from './values.mjs';
import * as miao from './miao-panel.mjs';
import * as zzz from './zzz-panel.mjs';
import { calculateRotation } from './rotation.mjs';

const serverVersion = 1;
const games = new Set(['genshin', 'starRail', 'zenlessZoneZero']);

function requiredObject(value, title) {
  if (!Object.keys(object(value)).length) throw new Error(`${title}为空或格式不正确。`);
  return value;
}

function readEnemyLevel(value, fallback) {
  if (value == null) return fallback;
  if (!Number.isSafeInteger(value) || value < 1) throw new Error('敌人等级必须为正整数。');
  return value;
}

async function section(enabled, calculate) {
  if (!enabled) return null;
  try {
    return { value: await calculate(), error: null };
  } catch (error) {
    // 评分和伤害独立返回。缺失装备或倍率时，另一部分仍能用于面板展示。
    return { value: null, error: error.message || '计算失败。' };
  }
}

async function calculatePanel({ game, detail, recommendation, enemyLevel, equipmentScore = true, damage = true }) {
  requiredObject(detail, '官方角色详情');
  if (game === 'zenlessZoneZero') {
    const name = text(detail.full_name_mi18n ?? detail.name_mi18n ?? detail.full_name ?? detail.name, `代理人 ${detail.id}`);
    return {
      characterName: name,
      characterId: number(detail.id),
      level: number(detail.level),
      rank: number(detail.rank),
      weaponName: text(object(detail.weapon).name ?? object(detail.weapon).name_mi18n, '未装备'),
      attributes: zzz.readAttributes(detail),
      score: await section(equipmentScore, () => zzz.calculateScore(detail)),
      damage: await section(damage, () => zzz.calculateDamage(detail)),
    };
  }
  const avatar = await miao.loadPanel(game, detail);
  const attributes = object(avatar.attr);
  return {
    characterName: avatar.name,
    characterId: number(avatar.id),
    level: avatar.level,
    rank: avatar.cons,
    weaponName: text(avatar.weapon?.name, '未装备'),
    // 将喵喵内部的计算状态与面板数值分开，基础值、固定加成和百分比仍保留供后续展示。
    attributes: Object.fromEntries(Object.entries(attributes).filter(([, value]) => Number.isFinite(value))),
    attributeBreakdown: attributes.staticAttr ?? null,
    score: await section(equipmentScore, () => miao.calculateScore(game, avatar, detail,
      object(recommendation ?? detail.recommend_relic_property))),
    damage: await section(damage, () => miao.calculateDamage(game, avatar, readEnemyLevel(enemyLevel, 103))),
  };
}

async function calculate(request) {
  const { version, operation, game, rotation, members, enemyLevel } = requiredObject(request, '计算请求');
  if (version !== serverVersion) throw new Error('面板计算协议版本不匹配。');
  if (!games.has(game)) throw new Error('面板计算不支持此游戏。');
  if (operation === 'character') return calculatePanel(request);
  if (operation !== 'rotation' || game === 'zenlessZoneZero') throw new Error('该游戏没有可用的队伍排轴规则。');
  const level = readEnemyLevel(enemyLevel, game === 'starRail' ? 95 : 103);
  requiredObject(members, '队伍角色详情');
  if (typeof rotation !== 'string' || !rotation.trim()) throw new Error('缺少队伍排轴。');
  return calculateRotation(game, rotation, level, async name => {
    if (!Object.hasOwn(members, name)) throw new Error(`缺少「${name}」的官方角色详情。`);
    const avatar = await miao.loadPanel(game, requiredObject(members[name], `「${name}」角色详情`));
    return miao.calculateDamage(game, avatar, level);
  });
}

// 上游调试输出走 stderr，stdout 保留给 JSON 协议。调用者可并行发起互不影响的角色计算。
console.log = (...args) => stderr.write(`${args.join(' ')}\n`);
console.info = console.log;
stdin.setEncoding('utf8');
let input = '';
for await (const part of stdin) input += part;
try {
  const result = await calculate(JSON.parse(input));
  stdout.write(JSON.stringify({ version: serverVersion, result, error: null }));
} catch (error) {
  stdout.write(JSON.stringify({ version: serverVersion, result: null, error: error.message || '计算失败。' }));
}

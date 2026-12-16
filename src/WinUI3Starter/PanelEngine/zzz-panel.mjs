// 原插件的驱动盘权重、强化词条、评级和绝区零伤害估算；输入直接使用官方角色详情。
import fs from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { object, array, text, number } from './values.mjs';
const BASE_VALUES = {
    11102: 3,
    11103: 112,
    12102: 3,
    12103: 19,
    13102: 4.8,
    13103: 15,
    20103: 2.4,
    21103: 4.8,
    23203: 9,
    31203: 9,
};
const MAIN_STATS = {
    1: [11103],
    2: [12103],
    3: [13103],
    4: [11102, 12102, 13102, 20103, 21103, 31203],
    5: [11102, 12102, 13102, 23103, 31503, 31603, 31703, 31803, 31903],
    6: [11102, 12102, 12202, 13102, 30502, 31402],
};
const PROPERTY_NAMES = {
    11102: '生命值百分比',
    11103: '生命值',
    12101: '基础攻击力',
    13101: '基础防御力',
    12102: '攻击力百分比',
    12103: '攻击力',
    12202: '冲击力',
    13102: '防御力百分比',
    13103: '防御力',
    20103: '暴击率',
    21103: '暴击伤害',
    23103: '穿透率',
    23203: '穿透值',
    30502: '能量自动回复',
    31203: '异常精通',
    31402: '异常掌控',
    31503: '物理属性伤害加成',
    31603: '火属性伤害加成',
    31703: '冰属性伤害加成',
    31803: '电属性伤害加成',
    31903: '以太属性伤害加成',
    32303: '风属性伤害加成',
};
const CHARACTER_PROPERTY_NAMES = {
    1: '生命值',
    2: '攻击力',
    3: '防御力',
    4: '冲击力',
    5: '暴击率',
    6: '暴击伤害',
    7: '异常掌控',
    8: '异常精通',
    9: '穿透率',
    11: '能量自动回复',
    19: '贯穿力',
    20: '肾上腺素自动积蓄',
    21301: '锐暴伤害',
    232: '穿透值',
    315: '物理属性伤害加成',
    316: '火属性伤害加成',
    317: '冰属性伤害加成',
    318: '电属性伤害加成',
    319: '以太属性伤害加成',
    323: '风属性伤害加成',
};
const PROFILE_WEIGHTS = {
    '主C·双爆': {
        攻击力百分比: 0.75,
        暴击率: 1,
        暴击伤害: 1,
        穿透率: 1,
        穿透值: 0.25,
        属性伤害加成: 1,
    },
    '主C·异常': {
        攻击力百分比: 0.75,
        穿透率: 1,
        穿透值: 0.25,
        异常精通: 1,
        异常掌控: 1,
        属性伤害加成: 1,
    },
    '辅助·双爆': {
        攻击力百分比: 0.75,
        暴击率: 1,
        暴击伤害: 1,
        穿透率: 0.75,
        穿透值: 0.25,
        能量自动回复: 1,
        属性伤害加成: 1,
    },
    '辅助·攻击': {
        攻击力百分比: 1,
        暴击率: 1,
        暴击伤害: 0.75,
        穿透率: 0.75,
        穿透值: 0.25,
        能量自动回复: 1,
        属性伤害加成: 1,
    },
    '辅助·异常': {
        攻击力百分比: 0.75,
        穿透率: 0.75,
        穿透值: 0.25,
        能量自动回复: 1,
        异常精通: 1,
        异常掌控: 1,
        属性伤害加成: 1,
    },
    '冲击·双爆': {
        攻击力百分比: 0.75,
        冲击力: 1,
        暴击率: 1,
        暴击伤害: 1,
        穿透率: 0.75,
        穿透值: 0.25,
        能量自动回复: 1,
        属性伤害加成: 1,
    },
    '冲击·攻击': {
        攻击力百分比: 1,
        冲击力: 1,
        暴击率: 1,
        暴击伤害: 0.75,
        穿透率: 0.75,
        穿透值: 0.25,
        能量自动回复: 1,
        属性伤害加成: 1,
    },
    '冲击·异常': {
        攻击力百分比: 0.75,
        冲击力: 1,
        穿透率: 0.75,
        穿透值: 0.25,
        能量自动回复: 1,
        异常精通: 1,
        异常掌控: 1,
        属性伤害加成: 1,
    },
    '命破·双爆': {
        生命值百分比: 0.5,
        攻击力百分比: 0.25,
        暴击率: 1,
        暴击伤害: 1,
        属性伤害加成: 1,
    },
    '锋御·双爆': {
        防御力百分比: 1,
        防御力: 0.5,
        暴击率: 1,
        暴击伤害: 1,
        属性伤害加成: 1,
    },
};
const zzzUpstreamPath = (...segments) => path.join(fileURLToPath(new URL('./vendor/zzz-plugin/', import.meta.url)), ...segments);
const ZZZ_34_AGENT_IDS = new Set([1601, 1651, 1661]);
let equipScoreConfig = null;
let partnerDataConfig = null;
function canonicalPropertyName(property) {
    const propertyId = number(property.property_id);
    const explicitName = text(property.property_name);
    if (Object.values(CHARACTER_PROPERTY_NAMES).includes(explicitName) ||
        Object.values(PROPERTY_NAMES).includes(explicitName)) {
        return explicitName;
    }
    return (CHARACTER_PROPERTY_NAMES[propertyId] ??
        PROPERTY_NAMES[propertyId] ??
        text(explicitName, `属性 ${propertyId}`));
}
function normalizedName(value) {
    return value.toLocaleLowerCase('zh-CN').replace(/[·•「」『』【】\s_-]/g, '');
}
function detailName(detail) {
    return text(detail.full_name_mi18n ??
        detail.name_mi18n ??
        detail.full_name ??
        detail.name ??
        object(detail.base).name, `代理人 ${text(detail.id)}`);
}
function agentId(detail) {
    return number(detail.id ?? object(detail.base).id);
}
async function readEquipScoreConfig() {
    if (equipScoreConfig)
        return equipScoreConfig;
    try {
        equipScoreConfig = JSON.parse(await fs.readFile(zzzUpstreamPath('map', 'EquipScore.json'), 'utf8'));
    }
    catch {
        equipScoreConfig = {};
    }
    return equipScoreConfig;
}
async function readPartnerDataConfig() {
    if (partnerDataConfig)
        return partnerDataConfig;
    try {
        partnerDataConfig = JSON.parse(await fs.readFile(zzzUpstreamPath('map', 'PartnerId2Data.json'), 'utf8'));
    }
    catch {
        partnerDataConfig = {};
    }
    return partnerDataConfig;
}
async function partnerMetadata(detail) {
    const config = await readPartnerDataConfig();
    const direct = object(config[String(number(detail.id))]);
    if (Object.keys(direct).length)
        return direct;
    const candidates = [detail.name_mi18n, detail.full_name_mi18n, detail.name, detail.full_name]
        .map((value) => normalizedName(text(value)))
        .filter(Boolean);
    return (Object.values(config)
        .map(object)
        .find((item) => [item.name, item.full_name, item.en_name]
        .map((value) => normalizedName(text(value)))
        .some((name) => candidates.some((candidate) => candidate === name || candidate.includes(name) || name.includes(candidate)))) ?? {});
}
function propertyFinal(detail, name) {
    const property = array(detail.properties).find((item) => canonicalPropertyName(item) === name);
    const value = text(property?.final ?? property?.base).replace(/,/g, '');
    if (!value)
        return 0;
    const parsed = number(value.replace('%', ''));
    return value.includes('%') ? parsed / 100 : parsed;
}
function defaultRule(profession, detail) {
    if (profession === 1)
        return '主C·双爆';
    if (profession === 2)
        return '冲击·双爆';
    if (profession === 3)
        return '主C·异常';
    if (profession === 6)
        return '命破·双爆';
    if (profession === 7)
        return '锋御·双爆';
    const crit = propertyFinal(detail, '暴击率') * 2 + propertyFinal(detail, '暴击伤害');
    return crit >= 1.5 ? '辅助·双爆' : '辅助·异常';
}
function matchesRule(name, detail) {
    const attack = propertyFinal(detail, '攻击力');
    const crit = propertyFinal(detail, '暴击率') * 2 + propertyFinal(detail, '暴击伤害');
    const mastery = propertyFinal(detail, '异常掌控');
    const proficiency = propertyFinal(detail, '异常精通');
    if (name === '主C·双爆')
        return attack > 2400 && crit >= 2.2 && mastery < 150 && proficiency < 200;
    if (name === '主C·异常')
        return (crit < 2 &&
            attack >= 2400 &&
            ((mastery >= 180 && proficiency >= 200) ||
                (mastery >= 120 && proficiency >= 300) ||
                (mastery >= 150 && proficiency >= 250)));
    if (name === '辅助·双爆')
        return crit >= 1.5 && proficiency < 200;
    if (name === '辅助·攻击')
        return crit >= 1.5;
    if (name === '辅助·异常')
        return crit < 2 && proficiency >= 200;
    if (name === '冲击·双爆')
        return crit >= 1.5 && mastery < 150 && proficiency < 200;
    if (name === '冲击·攻击')
        return attack > 2000 && crit >= 1 && mastery < 150 && proficiency < 200;
    if (name === '冲击·异常')
        return crit < 2 && (mastery >= 150 || proficiency >= 200);
    return name === '命破·双爆';
}
function characterRuleOverride(characterName, detail) {
    const normalized = normalizedName(characterName);
    const crit = propertyFinal(detail, '暴击率') * 2 + propertyFinal(detail, '暴击伤害');
    if (normalized.includes('本') && crit >= 2) {
        return {
            name: '你没戴安全帽！',
            values: {
                ...PROFILE_WEIGHTS['主C·双爆'],
                防御力百分比: 0.5,
            },
        };
    }
    if (normalized.includes('爱丽丝') && crit >= 2 && propertyFinal(detail, '异常精通') < 300) {
        return {
            name: '直伤流',
            values: {
                ...PROFILE_WEIGHTS['主C·双爆'],
                异常精通: 0.5,
            },
        };
    }
    if (normalized.includes('薇薇安') && number(detail.rank) >= 4) {
        return {
            name: '高影画',
            values: {
                ...PROFILE_WEIGHTS['辅助·异常'],
                暴击伤害: 0.25,
            },
        };
    }
    return null;
}
function selectRule(configured, profession, detail, characterName) {
    const dynamic = characterRuleOverride(characterName, detail);
    if (dynamic)
        return dynamic;
    if (configured && !Array.isArray(configured) && typeof configured === 'object') {
        const source = object(configured);
        const rules = Array.isArray(source.rules) ? source.rules.map((item) => text(item)) : [];
        const name = rules.find((item) => matchesRule(item, detail)) ?? rules[0] ?? '自定义';
        return {
            name: Object.keys(source).some((key) => key !== 'rules') ? `${name}·改` : name,
            values: {
                ...PROFILE_WEIGHTS[name],
                ...Object.fromEntries(Object.entries(source)
                    .filter(([key]) => key !== 'rules')
                    .map(([key, value]) => [key, number(value)])),
            },
        };
    }
    const names = Array.isArray(configured) ? configured.map((item) => text(item)) : [];
    const name = names.find((item) => matchesRule(item, detail)) ?? names[0] ?? defaultRule(profession, detail);
    return { name, values: { ...(PROFILE_WEIGHTS[name] ?? PROFILE_WEIGHTS['主C·双爆']) } };
}
function scoreWeights(rule, detail) {
    const weights = {};
    for (const [propertyIdText, propertyName] of Object.entries(PROPERTY_NAMES)) {
        const propertyId = number(propertyIdText);
        const genericName = propertyName.includes('属性伤害加成') ? '属性伤害加成' : propertyName;
        weights[propertyId] = number(rule[genericName]);
    }
    const elementProperty = array(detail.properties).find((item) => /属性伤害加成$/.test(canonicalPropertyName(item)));
    if (elementProperty)
        weights[number(elementProperty.property_id)] = number(rule.属性伤害加成);
    for (const [flatId, percentId, propertyName] of [
        [11103, 11102, '生命值'],
        [12103, 12102, '攻击力'],
        [13103, 13102, '防御力'],
    ]) {
        const base = number(text(array(detail.properties).find((item) => canonicalPropertyName(item) === propertyName)?.base).replace(/,/g, ''));
        if (base > 0 && weights[percentId]) {
            weights[flatId] = Number(((BASE_VALUES[flatId] * 100 * weights[percentId]) /
                (BASE_VALUES[percentId] * base)).toFixed(2));
        }
    }
    return weights;
}
function rarityMultiplier(value) {
    const rarity = text(value).toUpperCase();
    if (rarity === 'A' || rarity === '4' || number(value) === 1)
        return 2 / 3;
    if (rarity === 'B' || rarity === '3' || number(value) === 2)
        return 1 / 3;
    return 1;
}
function propertyUpgrades(property) {
    const propertyId = number(property.property_id);
    const baseValue = BASE_VALUES[propertyId];
    if (!baseValue)
        return 0;
    const raw = number(text(property.base).replace('%', ''));
    return Math.max(0, Math.trunc(raw / baseValue - 1 || 0));
}
function scoreClass(score) {
    if (score < 12)
        return 'C';
    if (score < 20)
        return 'B';
    if (score < 28)
        return 'A';
    if (score < 32)
        return 'S';
    if (score < 36)
        return 'SS';
    if (score < 40)
        return 'SSS';
    if (score < 48)
        return 'ACE';
    return 'MAX';
}
function totalScoreClass(score) {
    if (score < 80)
        return 'C';
    if (score < 120)
        return 'B';
    if (score < 160)
        return 'A';
    if (score < 180)
        return 'S';
    if (score < 200)
        return 'SS';
    if (score < 220)
        return 'SSS';
    if (score < 280)
        return 'ACE';
    return 'MAX';
}
function attribute(property, weights, main = false) {
    const propertyType = number(property.property_id);
    const weight = number(weights[propertyType]);
    const upgrades = main ? 0 : propertyUpgrades(property);
    return {
        key: String(propertyType),
        title: canonicalPropertyName(property),
        value: text(property.base ?? property.final, '0'),
        score: weight,
        propertyType,
        upgrades,
        recommended: weight > 0,
    };
}
function scorePiece(equip, weights) {
    const position = number(equip.equipment_type);
    const mainProperty = array(equip.main_properties)[0] ?? {};
    const properties = array(equip.properties);
    const userMainStat = number(mainProperty.property_id);
    const eligible = Object.keys(BASE_VALUES)
        .map(Number)
        .filter((id) => id !== userMainStat && number(weights[id]) > 0)
        .sort((left, right) => number(weights[right]) - number(weights[left]))
        .slice(0, 4);
    const maxCount = eligible.length
        ? number(weights[eligible[0]]) * 6 +
            eligible.slice(1).reduce((sum, id) => sum + number(weights[id]), 0)
        : 0;
    const actualCount = properties.reduce((sum, item) => sum + number(weights[number(item.property_id)]) * (propertyUpgrades(item) + 1), 0);
    const levelMultiplier = 0.25 + number(equip.level) * 0.05 || 1;
    const rarity = rarityMultiplier(equip.rarity);
    let score = 0;
    if (maxCount) {
        if (position <= 3) {
            const minimum = 12 * levelMultiplier * rarity;
            score = actualCount
                ? Math.max((actualCount / maxCount) * levelMultiplier * rarity * 55, minimum)
                : minimum;
        }
        else {
            const bestMain = (MAIN_STATS[position] ?? [])
                .filter((id) => number(weights[id]) > 0)
                .sort((left, right) => number(weights[right]) - number(weights[left]))[0];
            const mainScore = bestMain
                ? (12 * number(weights[userMainStat])) / number(weights[bestMain])
                : 12;
            score = (mainScore + (actualCount / maxCount) * 43) * levelMultiplier * rarity;
        }
    }
    const suit = object(equip.equip_suit);
    const attributes = properties.map((item) => attribute(item, weights));
    return {
        position,
        positionName: `${position}号位`,
        name: text(equip.name, `${position}号驱动盘`),
        icon: text(equip.icon ?? suit.icon),
        setName: text(suit.name, '未知套装'),
        level: number(equip.level),
        score,
        scoreClass: scoreClass(score),
        hitCount: attributes.reduce((sum, item) => sum + (item.recommended ? item.upgrades + 1 : 0), 0),
        main: attribute(mainProperty, weights, true),
        attributes,
    };
}
export async function calculateScore(detail) {
    const name = detailName(detail);
    const equips = Array.isArray(detail.equip)
        ? array(detail.equip)
        : Object.keys(object(detail.equip)).length
            ? [object(detail.equip)]
            : [];
    if (!equips.length)
        throw new Error(`${name}没有可评分的驱动盘数据。`);
    const config = await readEquipScoreConfig();
    const partner = await partnerMetadata(detail);
    const configured = config[name] ??
        config[text(detail.name_mi18n)] ??
        config[text(detail.full_name_mi18n)] ??
        config[text(partner.full_name)] ??
        config[text(partner.name)];
    const rule = selectRule(configured, number(detail.avatar_profession), detail, name);
    const weights = scoreWeights(rule.values, detail);
    const pieces = equips
        .map((item) => scorePiece(item, weights))
        .sort((a, b) => a.position - b.position);
    const sets = {};
    for (const piece of pieces)
        sets[piece.setName] = (sets[piece.setName] ?? 0) + 1;
    const totalScore = pieces.reduce((sum, piece) => sum + piece.score, 0);
    return {
        game: 'zenlessZoneZero',
        gameName: '绝区零',
        characterName: name,
        characterPortrait: text(detail.role_square_url ?? detail.role_vertical_painting_url),
        scoreRule: rule.name,
        totalScore,
        totalHits: pieces.reduce((sum, piece) => sum + piece.hitCount, 0),
        scoreClass: totalScoreClass(totalScore),
        sets,
        weights: Object.fromEntries(Object.entries(weights).map(([id, value]) => [PROPERTY_NAMES[number(id)] ?? id, value])),
        pieces,
    };
}
function skillLevel(detail, key) {
    const skills = array(detail.skills);
    const patterns = [
        [/^A/, 0, /普通|普攻/],
        [/^C/, 1, /闪避|反击/],
        [/^E/, 3, /特殊|强化/],
        [/^RL/, 4, /连携/],
        [/^RZ/, 4, /终结|连携/],
    ];
    const match = patterns.find(([prefix]) => prefix.test(key));
    const selected = match
        ? skills.find((item) => number(item.skill_type) === match[1] || match[2].test(text(item.name ?? item.skill_type)))
        : undefined;
    return Math.max(1, number(selected?.level) || Math.max(...skills.map((item) => number(item.level)), 1));
}
function skillTitle(key) {
    if (/^AX?/.test(key))
        return '普通攻击';
    if (/^C/.test(key))
        return '闪避反击';
    if (/^E/.test(key))
        return '强化特殊技';
    if (/^RL/.test(key))
        return '连携技';
    if (/^RZ/.test(key))
        return '终结技';
    return '其他技能';
}
function isZzzDamageSkill(value) {
    const skill = object(value);
    return Boolean(text(skill.name) && text(skill.type));
}
async function damageMultipliers(loaded) {
    const fallback = [
        { key: 'A', title: '普通攻击参考', value: 3.5, anomaly: false },
        { key: 'E', title: '强化特殊技参考', value: 8, anomaly: false },
        { key: 'RZ', title: '终结技参考', value: 25, anomaly: false },
    ];
    try {
        const root = zzzUpstreamPath('damage', 'character');
        const directories = await fs.readdir(root, { withFileTypes: true });
        const partner = await partnerMetadata(loaded.detail);
        const candidates = [
            loaded.name,
            text(loaded.detail.name_mi18n),
            text(loaded.detail.full_name_mi18n),
            text(partner.name),
            text(partner.full_name),
            text(partner.en_name),
        ]
            .map(normalizedName)
            .filter(Boolean);
        const directory = directories
            .filter((item) => item.isDirectory() && item.name !== '模板')
            .sort((left, right) => left.name.length - right.name.length)
            .find((item) => {
            const name = normalizedName(item.name);
            return candidates.some((candidate) => candidate === name || candidate.includes(name) || name.includes(candidate));
        });
        if (!directory)
            return fallback;
        const data = JSON.parse(await fs.readFile(path.join(root, directory.name, 'data.json'), 'utf8'));
        const multipliers = object(data.skill);
        const module = (await import(pathToFileURL(path.join(root, directory.name, 'calc.js')).href));
        const registered = Array.isArray(module.skills)
            ? module.skills.filter(isZzzDamageSkill)
            : [];
        if (!registered.length)
            return fallback;
        return registered.map((skill) => {
            const values = Array.isArray(multipliers[skill.type])
                ? multipliers[skill.type].map(number)
                : [];
            const anomaly = !values.length;
            const level = skillLevel(loaded.detail, skill.type);
            return {
                key: skill.type,
                title: skill.name || skillTitle(skill.type),
                value: anomaly ? 0 : (values[Math.min(level - 1, values.length - 1)] ?? 0),
                anomaly,
            };
        });
    }
    catch {
        return fallback;
    }
}
async function anomalyMultiplier(detail, type) {
    const key = type.slice(0, 2);
    const entries = JSON.parse(await fs.readFile(zzzUpstreamPath('map', 'AnomalyData.json'), 'utf8'));
    const elementType = number(detail.element_type);
    const entry = entries
        .map(object)
        .find((item) => text(item.name) === key && number(item.element_type) === elementType);
    if (entry && number(entry.multiplier))
        return number(entry.multiplier);
    if (key === '紊乱') {
        const discover = object(entries.map(object).find((item) => number(item.element_type) === elementType && item.discover)?.discover);
        return number(discover.fixed_multiplier) || 4.5;
    }
    return 0;
}
export async function calculateDamage(detail) {
    const loaded = { name: detailName(detail), detail };
    if (ZZZ_34_AGENT_IDS.has(agentId(loaded.detail))) {
        return {
            characterName: loaded.name,
            level: number(loaded.detail.level),
            damages: [],
            ruleType: 'unavailable',
            notes: ['该代理人的伤害计算暂未支持。'],
        };
    }
    const attack = propertyFinal(loaded.detail, '攻击力');
    const critRate = Math.min(1, Math.max(0, propertyFinal(loaded.detail, '暴击率')));
    const critDamage = Math.max(0, propertyFinal(loaded.detail, '暴击伤害'));
    const damageBonus = array(loaded.detail.properties)
        .filter((item) => /属性伤害加成$/.test(canonicalPropertyName(item)))
        .reduce((maximum, item) => Math.max(maximum, propertyFinal({ properties: [item] }, canonicalPropertyName(item))), 0);
    if (!attack)
        throw new Error(`${loaded.name}的官方攻击力数据不完整，无法估算伤害。`);
    const multipliers = await damageMultipliers(loaded);
    const common = (1 + damageBonus) * 1.2 * 0.5;
    const anomalyProficiency = Math.max(1, propertyFinal(loaded.detail, '异常精通') / 100);
    const levelArea = 1 + (Math.max(1, number(loaded.detail.level)) - 1) / 59;
    return {
        characterName: loaded.name,
        level: number(loaded.detail.level),
        ruleType: multipliers.some(item => item.title.endsWith('参考')) ? 'reference' : 'estimate',
        damages: await Promise.all(multipliers.map(async (item) => {
            const multiplier = item.anomaly ? await anomalyMultiplier(loaded.detail, item.key) : item.value;
            const base = attack * multiplier * common;
            const anomalyScale = item.anomaly ? anomalyProficiency * levelArea : 1;
            return {
                title: item.title,
                multiplier,
                critical: item.anomaly ? 0 : base * (1 + critDamage),
                average: item.anomaly ? base * anomalyScale : base * (1 + critRate * critDamage),
            };
        })),
        notes: [
            '倍率与技能表取自内置的 ZZZ-Plugin 兼容资源。',
            '计入面板攻击、暴击、属性增伤、弱点、同级防御及异常精通；不计触发型影画、音擎、套装和队伍 Buff。',
        ],
    };
}
export function readAttributes(detail) { return Object.fromEntries(array(detail.properties).map(item => { const key = canonicalPropertyName(item); return [key, propertyFinal({ properties: [item] }, key)]; })); }

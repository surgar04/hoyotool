// 将 HoYoLAB 角色详情转换为喵喵面板输入，复用原插件伤害与评分逻辑。
import { loadMiaoRuntime } from './miao-runtime.mjs';
import { object, array, text, number } from './values.mjs';
function normalizeStarRailEnhancedDetail(detail, enhancedCharacterIds) {
    const originalId = number(detail.id);
    let id = originalId;
    let skills = array(detail.skills).map((skill) => ({ ...skill }));
    const originalIdText = text(originalId);
    const enhancedPrefix = `1${originalIdText}`;
    const isEnhanced = enhancedCharacterIds.includes(originalId) &&
        skills.some((skill) => text(skill.point_id).startsWith(enhancedPrefix));
    if (isEnhanced) {
        id = number(`2${originalIdText.slice(1)}`);
        skills = skills.map((skill) => {
            const pointId = text(skill.point_id);
            return pointId.startsWith(enhancedPrefix)
                ? { ...skill, point_id: number(pointId.replace(enhancedPrefix, String(id))) }
                : skill;
        });
    }
    return { id, skills };
}
async function createAvatar(game, detail) {
    const runtime = await loadMiaoRuntime();
    if (game === 'genshin') {
        const base = object(detail.base);
        const id = number(base.id);
        const cons = number(base.actived_constellation_num);
        const character = runtime.Character.get({ id, elem: text(base.element) }, 'gs');
        if (!character)
            throw new Error(`缺少角色伤害元数据：${text(base.name, String(id))}`);
        // HoYoLAB 元素名称可能带大写，喵喵评分要求统一成小写。
        const element = text(character.elem, text(base.element)).toLowerCase();
        return new runtime.Avatar({
            id,
            elem: element,
            level: number(base.level),
            cons,
            weapon: runtime.MysPanelData.getWeapon(object(detail.weapon)),
            talent: runtime.MysPanelData.getTalent(character, cons, array(detail.skills)),
            artis: runtime.MysPanelData.getArtifact(array(detail.relics)),
        }, 'gs');
    }
    const normalizedDetail = normalizeStarRailEnhancedDetail(detail, runtime.Character.enhancedCharIds ?? []);
    const id = normalizedDetail.id;
    const cons = number(detail.rank);
    const skills = normalizedDetail.skills;
    const character = runtime.Character.get(id, 'sr');
    if (!character)
        throw new Error(`缺少角色伤害元数据：${text(detail.name, String(id))}`);
    const equip = object(detail.equip);
    const servant = array(object(detail.servant_detail).servant_skills);
    return new runtime.Avatar({
        id,
        level: number(detail.level),
        cons,
        weapon: Object.keys(equip).length ? runtime.MysPanelHSRData.getWeapon(equip) : undefined,
        talent: runtime.MysPanelHSRData.getTalent(character, cons, skills, servant),
        trees: runtime.MysPanelHSRData.getTrees?.(skills) ?? [],
        artis: runtime.MysPanelHSRData.getArtifact([...array(detail.relics), ...array(detail.ornaments)]),
    }, 'sr');
}
export async function loadPanel(game, detail) { return createAvatar(game, detail); }
export async function calculateDamage(game, avatar, enemyLevel) {
    if (!avatar.attr)
        throw new Error(`${avatar.name}的官方角色数据不完整，无法计算伤害`);
    const calculated = await avatar.calcDmg({ enemyLv: enemyLevel, mode: 'profile' });
    if (!calculated || !Array.isArray(calculated.ret) || calculated.ret.length === 0) {
        throw new Error(`${avatar.name}暂无可用的伤害规则`);
    }
    return {
        game,
        gameName: game === 'genshin' ? '原神' : '崩坏：星穹铁道',
        characterName: avatar.name,
        level: avatar.level,
        constellation: avatar.cons,
        weaponName: text(avatar.weapon?.name, '未装备'),
        artifactSets: avatar.artis?.sets ?? {},
        attributes: avatar.attr,
        damages: array(calculated.ret).map((row) => ({
            title: text(row.title),
            critical: number(row.dmg),
            average: number(row.avg),
        })),
        notes: (Array.isArray(calculated.msg) ? calculated.msg : []).map((item) => text(item)).filter(Boolean),
        enemyName: text(calculated.enemyName, '敌人'),
        enemyLevel,
        ruleAuthor: text(calculated.createdBy, '喵喵'),
        ruleType: calculated.ruleType === 'generic' ? 'generic' : 'specific',
    };
}
function numericRecord(value) {
    return Object.fromEntries(Object.entries(object(value)).map(([key, item]) => [key, number(item)]));
}
function positionName(game, position) {
    const names = game === 'genshin'
        ? ['生之花', '死之羽', '时之沙', '空之杯', '理之冠']
        : ['头部', '手部', '躯干', '脚部', '位面球', '连结绳'];
    return names[position - 1] ?? `位置${position}`;
}
function activeRecommendationTypes(game, recommendation, position, isMain) {
    if (game === 'starRail') {
        const custom = Array.isArray(recommendation.custom_relic_properties)
            ? recommendation.custom_relic_properties
            : [];
        const suggested = Array.isArray(recommendation.recommend_relic_properties)
            ? recommendation.recommend_relic_properties
            : [];
        const list = recommendation.is_custom_property_valid && custom.length ? custom : suggested;
        return new Set(list.map(number));
    }
    const suggested = object(recommendation.recommend_properties);
    const custom = object(recommendation.custom_properties);
    const active = recommendation.has_set_recommend_prop && Object.keys(custom).length ? custom : suggested;
    const key = isMain
        ? {
            3: 'sand_main_property_list',
            4: 'goblet_main_property_list',
            5: 'circlet_main_property_list',
        }[position]
        : 'sub_property_list';
    const list = key && Array.isArray(active[key]) ? active[key] : [];
    return new Set(list.map(number));
}
function scoreAttribute(value, titles, rawProperty, recommendedTypes) {
    const attribute = object(value);
    const raw = object(rawProperty);
    const key = text(attribute.key);
    const propertyType = number(raw.property_type);
    return {
        key,
        title: titles[key] ?? key,
        value: text(attribute.value),
        score: number(attribute._mark),
        propertyType,
        upgrades: number(raw.times),
        recommended: recommendedTypes.has(propertyType),
    };
}
export async function calculateScore(game, avatar, rawDetail, recommendation) {
    const loaded = { avatar, detail: rawDetail, recommendation };
    const detail = object(loaded.avatar.getArtisMark(true));
    const rawPieces = object(detail.artis);
    if (Object.keys(rawPieces).length === 0) {
        throw new Error(`${loaded.avatar.name}没有可评分的${game === 'genshin' ? '圣遗物' : '遗器'}数据`);
    }
    const runtime = await loadMiaoRuntime();
    const titles = runtime.Artifact.getArtisKeyTitle(game === 'genshin' ? 'gs' : 'sr');
    const rawRelics = [...array(loaded.detail.relics), ...array(loaded.detail.ornaments)];
    const rawRelicMap = new Map(rawRelics.map((item) => [number(item.pos), item]));
    const pieces = Object.entries(rawPieces)
        .map(([positionText, value]) => {
        const position = number(positionText);
        const piece = object(value);
        const rawRelic = rawRelicMap.get(position) ?? {};
        const rawAttributes = game === 'genshin'
            ? Array.isArray(rawRelic.sub_property_list)
                ? rawRelic.sub_property_list
                : []
            : Array.isArray(rawRelic.properties)
                ? rawRelic.properties
                : [];
        const mainTypes = activeRecommendationTypes(game, loaded.recommendation, position, true);
        const subTypes = activeRecommendationTypes(game, loaded.recommendation, position, false);
        const attributes = (Array.isArray(piece.attrs) ? piece.attrs : []).map((item, index) => scoreAttribute(item, titles, rawAttributes[index], subTypes));
        return {
            position,
            positionName: positionName(game, position),
            name: text(piece.name, '未知装备'),
            icon: text(rawRelic.icon),
            setName: text(piece.set),
            level: number(piece.level),
            score: number(piece._mark),
            scoreClass: text(piece.markClass, 'D'),
            hitCount: attributes.reduce((sum, item) => sum + (item.recommended ? item.upgrades : 0), 0),
            main: scoreAttribute(piece.main, titles, rawRelic.main_property, mainTypes),
            attributes,
        };
    })
        .sort((left, right) => left.position - right.position);
    return {
        game,
        gameName: game === 'genshin' ? '原神' : '崩坏：星穹铁道',
        characterName: loaded.avatar.name,
        characterPortrait: text(loaded.detail.image ?? loaded.detail.icon ?? loaded.avatar.img ?? loaded.avatar.face),
        scoreRule: text(detail.classTitle, '通用'),
        totalScore: number(detail._mark),
        totalHits: pieces.reduce((sum, piece) => sum + piece.hitCount, 0),
        scoreClass: text(detail.markClass, 'D'),
        sets: numericRecord(detail.sets),
        weights: numericRecord(detail.charWeight),
        pieces,
    };
}

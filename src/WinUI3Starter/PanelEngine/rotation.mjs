// 原插件的排轴解析、伤害行匹配和多角色伤害累计。
const actionPattern = /@\s*(\d+)|(?:普通攻击|普攻|平A|A|N)\s*(\d*)|(?:重击|CA|Z)|(?:下落攻击|下落|P)|(?:元素战技|战技|长E|短E|E)\s*(\d*)|(?:元素爆发|终结技|爆发|大招|Q)|(?:天赋|T)/giu;
function actionStart(input) {
    const match = /@\s*\d+|普通攻击|普攻|平A|重击|下落攻击|下落|元素战技|战技|元素爆发|终结技|天赋|爆发|大招|CA|长E|短E|[ANEQTZP]/iu.exec(input);
    return match?.index ?? -1;
}
function countAfter(input, end) {
    const suffix = input.slice(end);
    const match = /^\s*(?:\*|x|×)\s*(\d+)/iu.exec(suffix);
    if (!match)
        return { count: 1, end };
    return { count: Math.max(1, Number(match[1])), end: end + match[0].length };
}
function normalizeAction(raw, captures) {
    const compact = raw.replace(/\s+/gu, '');
    if (compact.startsWith('@')) {
        return { kind: 'row', input: compact, count: 1, rowIndex: Number(captures[0]) };
    }
    if (/^(?:普通攻击|普攻|平A|A|N)/iu.test(compact)) {
        const stage = Number(captures[1]);
        return {
            kind: 'normal',
            input: compact,
            count: 1,
            stage: Number.isInteger(stage) && stage > 0 ? stage : undefined,
        };
    }
    if (/^(?:重击|CA|Z)$/iu.test(compact))
        return { kind: 'charged', input: compact, count: 1 };
    if (/^(?:下落攻击|下落|P)$/iu.test(compact))
        return { kind: 'plunge', input: compact, count: 1 };
    if (/^(?:元素战技|战技|长E|短E|E)/iu.test(compact)) {
        const stage = Number(captures[2]);
        return {
            kind: 'skill',
            input: compact,
            count: 1,
            stage: Number.isInteger(stage) && stage > 0 ? stage : undefined,
        };
    }
    if (/^(?:天赋|T)$/iu.test(compact))
        return { kind: 'talent', input: compact, count: 1 };
    return { kind: 'burst', input: compact, count: 1 };
}
export function parseTeamRotation(input) {
    const source = input.trim().replace(/^#(?:(?:星铁|星穹铁道))?队伍伤害\s*/u, '');
    if (!source) {
        throw new Error('请输入四名角色与手法，例如：#队伍伤害 胡桃:E重击*8Q，行秋:EQ，夜兰:EQ，钟离:长E');
    }
    const chunks = source.split(/\s*[,，;；|]\s*/u).filter(Boolean);
    if (chunks.length < 4)
        throw new Error(`队伍伤害需要恰好四名角色，当前识别到 ${chunks.length} 名排轴`);
    const members = chunks.map((chunk) => {
        const separator = /[:：]/u.exec(chunk);
        let character = '';
        let rotation = '';
        if (separator?.index !== undefined) {
            character = chunk.slice(0, separator.index).trim();
            rotation = chunk.slice(separator.index + separator[0].length).trim();
        }
        else {
            const start = actionStart(chunk);
            if (start < 1)
                throw new Error(`无法从“${chunk}”中分离角色名和手法，请使用“角色名:手法”`);
            character = chunk
                .slice(0, start)
                .trim()
                .replace(/[和\s]+$/u, '');
            rotation = chunk.slice(start).trim();
        }
        if (!character || !rotation)
            throw new Error(`“${chunk}”缺少角色名或手法`);
        const actions = [];
        const unknownParts = [];
        let cursor = 0;
        actionPattern.lastIndex = 0;
        for (let match = actionPattern.exec(rotation); match; match = actionPattern.exec(rotation)) {
            unknownParts.push(rotation.slice(cursor, match.index));
            const action = normalizeAction(match[0], match.slice(1));
            const repeated = countAfter(rotation, actionPattern.lastIndex);
            action.count = repeated.count;
            action.input = `${action.input}${repeated.count > 1 ? `×${repeated.count}` : ''}`;
            actions.push(action);
            cursor = repeated.end;
            actionPattern.lastIndex = repeated.end;
        }
        unknownParts.push(rotation.slice(cursor));
        const unknown = unknownParts.join('').replace(/[\s+>→、/.-]/gu, '');
        if (!actions.length || unknown) {
            throw new Error(`无法解析 ${character} 的手法“${rotation}”${unknown ? `，未识别内容：${unknown}` : ''}`);
        }
        return { character, rotation, actions };
    });
    const slots = new Map();
    let nextSlot = 1;
    for (const member of members) {
        const key = member.character.toLocaleLowerCase('zh-CN');
        let slot = slots.get(key);
        if (!slot) {
            slot = nextSlot++;
            slots.set(key, slot);
        }
        member.slot = slot;
    }
    if (slots.size !== 4)
        throw new Error(`队伍中的四名角色不能重复或缺少不同角色，当前识别到 ${slots.size} 名`);
    return members;
}
const chineseStages = ['零', '一', '二', '三', '四', '五', '六', '七', '八', '九', '十'];
function stageScore(title, stage) {
    if (!stage)
        return 0;
    const markers = [
        String(stage),
        `第${stage}`,
        chineseStages[stage] ? `${chineseStages[stage]}段` : '',
        chineseStages[stage] ? `第${chineseStages[stage]}` : '',
    ].filter(Boolean);
    return markers.some((marker) => title.includes(marker)) ? 8 : -2;
}
function titleScore(title, action) {
    const lower = title.toLocaleLowerCase('zh-CN');
    if (action.kind === 'normal') {
        if (/重击|下落/u.test(title))
            return -100;
        return (/普攻|普通攻击|平a|normal/iu.test(lower) ? 12 : 0) + stageScore(title, action.stage);
    }
    if (action.kind === 'charged')
        return /重击|charged/iu.test(lower) ? 16 : -100;
    if (action.kind === 'plunge')
        return /下落|plung/iu.test(lower) ? 16 : -100;
    if (action.kind === 'skill') {
        return ((/元素战技|战技|skill|(^|[^a-z])e([^a-z]|$)/iu.test(lower) ? 12 : 0) +
            stageScore(title, action.stage));
    }
    if (action.kind === 'burst')
        return /元素爆发|终结技|爆发|大招|burst|ultimate|(^|[^a-z])q([^a-z]|$)/iu.test(lower) ? 12 : 0;
    if (action.kind === 'talent')
        return /天赋|talent/iu.test(lower) ? 12 : 0;
    return -100;
}
export function matchRotationAction(rows, action) {
    if (action.kind === 'row') {
        return action.rowIndex && action.rowIndex > 0 ? rows[action.rowIndex - 1] : undefined;
    }
    const ranked = rows
        .map((row, index) => ({ row, index, score: titleScore(row.title, action) }))
        .filter((entry) => entry.score > 0)
        .sort((left, right) => right.score - left.score || left.index - right.index);
    return ranked[0]?.row;
}
export async function calculateRotation(game, command, enemyLevel, calculateMember) {
    const rotation = parseTeamRotation(command);
    const calculated = await Promise.all(rotation.map(member => calculateMember(member.character)));
    const members = calculated.map((result, index) => {
        const parsed = rotation[index];
        const actions = parsed.actions.map((action) => {
            const matched = matchRotationAction(result.damages, action);
            return {
                action,
                matchedTitle: matched?.title,
                critical: (matched?.critical ?? 0) * action.count,
                average: (matched?.average ?? 0) * action.count,
            };
        });
        return {
            characterName: result.characterName,
            rotation: parsed.rotation,
            actions,
            critical: actions.reduce((sum, action) => sum + action.critical, 0),
            average: actions.reduce((sum, action) => sum + action.average, 0),
        };
    });
    const first = calculated[0];
    const unmatched = members.flatMap((member) => member.actions
        .filter((action) => !action.matchedTitle)
        .map((action) => `${member.characterName} ${action.action.input}`));
    return {
        game,
        members,
        critical: members.reduce((sum, member) => sum + member.critical, 0),
        average: members.reduce((sum, member) => sum + member.average, 0),
        enemyName: first.enemyName,
        enemyLevel,
        warnings: [
            game === 'starRail'
                ? '当前为四角色动作伤害累计，不模拟动态队友 Buff、行动条、弱点击破、能量循环与敌方阶段。'
                : '当前为四角色动作伤害累计，暂不模拟动态队友 Buff、元素附着、反应时序、减抗与能量循环。',
            ...(unmatched.length
                ? [`未匹配到伤害规则（按 0 计）：${unmatched.join('、')}；可用 @序号 精确选择角色伤害行。`]
                : []),
        ],
    };
}

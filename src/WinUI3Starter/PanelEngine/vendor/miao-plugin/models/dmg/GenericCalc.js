const skillTitles = {
  a: '普攻',
  a2: '强化普攻',
  e: '战技',
  e1: '战技',
  e2: '强化战技',
  q: '终结技',
  q2: '终结技',
  q3: '终结技',
  t: '天赋',
  t2: '天赋',
  xe: '追加攻击',
  me: '忆灵技',
  mt: '忆灵天赋'
}

const damageNames = /伤害|倍率/
const excludedNames = /提高|降低|比例|加成|受到.*伤害|暴击伤害|减伤|治疗|回复|恢复|护盾/

function tableNames (char, key) {
  if (char.isGs) {
    return Object.keys(char.detail?.talentData?.[key] || {})
  }
  return Object.values(char.detail?.talent?.[key]?.tables || {}).map(table => table.name)
}

/**
 * Provides a deterministic baseline for characters whose metadata does not
 * yet contain a hand-authored calc.js. It intentionally models raw damaging
 * talent multipliers only; weapon and artifact buffs still use the same core
 * engine, while character-specific state mechanics are not invented.
 */
export default function createGenericCalcRule (char) {
  let details = []
  for (const [key, skillTitle] of Object.entries(skillTitles)) {
    for (const name of tableNames(char, key)) {
      if (!damageNames.test(name) || excludedNames.test(name)) continue
      details.push({
        title: `${skillTitle}·${name}`,
        check: ({ talent }) => Number(talent?.[key]?.[name]) > 0,
        dmg: ({ talent }, dmg) => dmg(Number(talent?.[key]?.[name]) || 0, key)
      })
    }
  }
  return {
    createdBy: '通用倍率规则',
    details: details.slice(0, 16),
    buffs: [],
    defParams: {},
    defDmgIdx: 0,
    defDmgKey: '',
    mainAttr: char.isGs ? 'atk,cpct,cdmg,dmg,mastery' : 'atk,cpct,cdmg,dmg,stance',
    enemyName: char.isGs ? '小宝' : '弱点敌人',
    generic: true
  }
}

import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { loadMiaoRuntime } from '../src/WinUI3Starter/PanelEngine/miao-runtime.mjs';
import ArtisMark from '../src/WinUI3Starter/PanelEngine/vendor/miao-plugin/models/artis/ArtisMark.js';
import { calculateRotation } from '../src/WinUI3Starter/PanelEngine/rotation.mjs';

const close = (actual, expected) => assert.ok(Math.abs(actual - expected) < 1e-9, `${actual} != ${expected}`);

await loadMiaoRuntime();
// 原项目回归数据：岩系防御杯的防御主词条不能被换成元素伤害权重。
const geoAttrs = {
  def: { weight: 75, mark: 10.296010296010296 },
  defPlus: { weight: 75, mark: 1.004626026580245 },
  cpct: { weight: 100, mark: 25.740025740025743 },
  cdmg: { weight: 100, mark: 12.870012870012872 },
  mastery: { weight: 60, mark: 2.574002574002574 },
};
close(ArtisMark.getMark({ game: 'gs', elem: 'Geo', idx: 4, charCfg: { attrs: geoAttrs, posMaxMark: { 4: 950, m4: 75 } },
  arti: { main: { key: 'def', value: 58.275 }, attrs: [
    { key: 'cdmg', value: 14.759999513626099 }, { key: 'defPlus', value: 20.829999923706055 },
    { key: 'mastery', value: 23.309999465942383 }, { key: 'cpct', value: 16.329999640583992 },
  ] } }), 58.44281613562633);

close(ArtisMark.getMark({ game: 'sr', elem: 'Lightning', idx: 5,
  charCfg: { attrs: { atk: { weight: 100, mark: 10 }, cpct: { weight: 100, mark: 20 } }, posMaxMark: { 5: 400, m5: 100 } },
  arti: { main: { key: 'atk', value: 43.2 }, attrs: [{ key: 'cpct', value: 5 }] } }), 34.32);

const entry = fileURLToPath(new URL('../src/WinUI3Starter/PanelEngine/entry.mjs', import.meta.url));
function invoke(body) {
  const run = spawnSync(process.execPath, [entry], {
    input: JSON.stringify({ version: 1, operation: 'character', ...body }), encoding: 'utf8', timeout: 30000,
  });
  assert.equal(run.status, 0, run.stderr);
  return JSON.parse(run.stdout);
}

const zzz = invoke({ game: 'zenlessZoneZero', detail: {
  id: 1191, name_mi18n: '艾莲', level: 60, element_type: 202, avatar_profession: 1,
  properties: [
    { property_name: '攻击力', final: '2000' }, { property_name: '暴击率', final: '50%' },
    { property_name: '暴击伤害', final: '100%' }, { property_name: '冰属性伤害加成', final: '20%' },
  ],
  skills: [{ skill_type: 0, level: 10 }],
} });
assert.equal(zzz.error, null);
assert.match(zzz.result.score.error, /驱动盘/);
assert.equal(zzz.result.damage.value.ruleType, 'estimate');
const direct = zzz.result.damage.value.damages.find(row => row.critical > 0);
close(direct.average, 2000 * direct.multiplier * 1.2 * 1.2 * 0.5 * 1.5);
assert.equal(invoke({ game: 'zenlessZoneZero', equipmentScore: false, detail: { id: 1601, level: 60 } })
  .result.damage.value.ruleType, 'unavailable');
assert.match(invoke({ version: 2, game: 'genshin' }).error, /协议版本/);

const rotation = await calculateRotation('genshin', '胡桃:@1×2，行秋:@1，夜兰:@1，钟离:@2', 103, name => ({
  characterName: name, enemyName: '敌人', damages: [{ title: '首行', average: 8, critical: 10 }],
}));
assert.equal(rotation.average, 32);
assert.equal(rotation.critical, 40);
assert.match(rotation.warnings.at(-1), /钟离/);
console.log('已通过圣遗物、遗器、驱动盘缺失、绝区零伤害、排轴和协议回归检查。');

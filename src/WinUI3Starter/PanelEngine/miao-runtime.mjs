// 移植自 HadalBot mihoyo-bind/miao-runtime.ts。
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { fileURLToPath } from 'node:url';
const vendorRoot = fileURLToPath(new URL('./vendor/miao-plugin/', import.meta.url));
const ELEMENTAL_DAMAGE_KEYS = new Set([
    'anemo',
    'cryo',
    'dendro',
    'electro',
    'elec',
    'fire',
    'geo',
    'hydro',
    'ice',
    'imaginary',
    'physical',
    'phy',
    'pyro',
    'quantum',
    'wind',
]);
let runtimePromise = null;
function moduleUrl(relativePath) {
    return pathToFileURL(path.join(vendorRoot, relativePath)).href;
}
/** 保留 HadalBot 修补：元素伤害槽位使用防御、生命等非元素主词条时，按该词条权重计算。 */
function patchArtifactMark(artifactMark) {
    if (artifactMark.__hadalBotMainStatPatch)
        return;
    const originalGetMark = artifactMark.getMark.bind(artifactMark);
    artifactMark.getMark = (input) => {
        input = {
            ...input,
            elem: typeof input.elem === 'string' ? input.elem.toLowerCase() : input.elem,
        };
        const index = Number(input.idx);
        const main = input.arti?.main;
        const key = typeof main?.key === 'string' ? main.key : '';
        const value = Number(main?.value);
        const game = input.game ?? 'gs';
        const damagePosition = game === 'gs' ? 4 : 5;
        if (index === damagePosition &&
            key &&
            !ELEMENTAL_DAMAGE_KEYS.has(key) &&
            Number.isFinite(value) &&
            input.charCfg?.attrs?.[key]) {
            const { attrs = {}, posMaxMark = {} } = input.charCfg;
            const mainAttr = attrs[key];
            const positionMax = Number(posMaxMark[String(index)]);
            if (!mainAttr || !Number.isFinite(positionMax) || positionMax <= 0)
                return originalGetMark(input);
            let mainFit = 1;
            if (key !== 'recharge') {
                const maximumMainWeight = Number(posMaxMark[`m${index}`]);
                mainFit =
                    maximumMainWeight > 0
                        ? Math.max(0, Math.min(1, (mainAttr.weight ?? 0) / maximumMainWeight))
                        : 1;
                if (game === 'gs' && ['atk', 'hp', 'def'].includes(key) && (mainAttr.weight ?? 0) >= 75) {
                    mainFit = 1;
                }
            }
            let rawScore = ((mainAttr.mark ?? 0) * value) / 4;
            for (const substat of Array.isArray(input.arti?.attrs) ? input.arti.attrs : []) {
                const attribute = substat;
                const substatKey = typeof attribute.key === 'string' ? attribute.key : '';
                rawScore += (attrs[substatKey]?.mark ?? 0) * (Number(attribute.value) || 0);
            }
            return ((rawScore * (1 + mainFit)) / 2 / positionMax) * 66;
        }
        return originalGetMark(input);
    };
    artifactMark.__hadalBotMainStatPatch = true;
}
/** 独立加载内置规则、元数据和面板转换器，不依赖 Yunzai 全局。 */
export function loadMiaoRuntime() {
    runtimePromise ??= Promise.all([
        import(moduleUrl('models/Avatar.js')),
        import(moduleUrl('models/index.js')),
        import(moduleUrl('models/serv/api/MysPanelData.js')),
        import(moduleUrl('models/serv/api/MysPanelHSRData.js')),
        import(moduleUrl('models/artis/ArtisMark.js')),
    ]).then((loaded) => {
        const [avatar, models, genshin, starRail, artifactMark] = loaded;
        patchArtifactMark(artifactMark.default);
        return {
            Avatar: avatar.default,
            Artifact: models.Artifact,
            Character: models.Character,
            MysPanelData: genshin.default,
            MysPanelHSRData: starRail.default,
        };
    });
    return runtimePromise;
}

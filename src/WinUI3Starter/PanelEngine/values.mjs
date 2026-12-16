// 官方面板的部分数值既可能是 JSON 数字，也可能是可解析的字符串。
export const object = value => value && typeof value === 'object' && !Array.isArray(value) ? value : {};
export const array = value => Array.isArray(value) ? value.map(object) : [];

export function text(value, fallback = '') {
  return value !== '' && ['string', 'number', 'boolean'].includes(typeof value) ? String(value) : fallback;
}

export function number(value) {
  const result = Number(value);
  return Number.isFinite(result) ? result : 0;
}

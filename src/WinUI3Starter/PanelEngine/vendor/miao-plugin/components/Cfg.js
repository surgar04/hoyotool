const defaults = {
  commaGroup: 3,
  notReleasedData: false,
  qFace: false,
  teamCalc: false
}

const Cfg = {
  get (key, fallback = '') {
    return Object.prototype.hasOwnProperty.call(defaults, key) ? defaults[key] : fallback
  }
}

export default Cfg

import fs from 'node:fs'
import Base from './Base.js'
import Character from './Character.js'
import Artifact from './Artifact.js'
import ArtifactSet from './ArtifactSet.js'
import Avatar from './Avatar.js'
import ProfileDmg from './ProfileDmg.js'
import Weapon from './Weapon.js'
import { miaoPath } from '#miao.path'

for (let game of ['gs', 'sr']) {
  for (let type of ['artifact', 'character', 'weapon']) {
    let file = `${miaoPath}/resources/meta-${game}/${type}/index.js`
    if (fs.existsSync(file)) {
      try {
        await import(`file://${file}`)
      } catch (e) {
        console.log(e)
      }
    }
  }
}
export {
  Base,
  Character,
  Artifact,
  ArtifactSet,
  Avatar,
  ProfileDmg,
  Weapon
}

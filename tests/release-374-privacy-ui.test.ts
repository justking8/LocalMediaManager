import assert from 'node:assert/strict'
import fs from 'node:fs'
import path from 'node:path'
import test from 'node:test'

const read = (rel: string) => fs.readFileSync(path.resolve(rel), 'utf8')

test('Release 3.7.4: ReleaseNotesView is wired into SettingsPage and AppShell without dangerouslySetInnerHTML', () => {
  const rn = read('src/components/ReleaseNotesView.tsx')
  assert.doesNotMatch(rn, /dangerouslySetInnerHTML/)
  assert.match(rn, /export function parseReleaseMarkdown/)
  assert.match(rn, /<kbd>/)
  assert.match(rn, /Accordion/)

  const settings = read('src/pages/SettingsPage.tsx')
  assert.match(settings, /import \{ ReleaseNotesView \} from '@\/components\/ReleaseNotesView'/)
  assert.match(settings, /<ReleaseNotesView markdown=\{updateResult\.releaseNotes\}/)

  const appShell = read('src/layouts/AppShell.tsx')
  assert.match(appShell, /import \{ ReleaseNotesView \} from '@\/components\/ReleaseNotesView'/)
  assert.match(appShell, /<ReleaseNotesView markdown=\{updateNotice\.releaseNotes\.trim\(\)\}/)
})

test('Release 3.7.4: SettingsPage exposes dedicated security & privacy section with AccessLockSettingsSection', () => {
  const settings = read('src/pages/SettingsPage.tsx')
  assert.match(settings, /\['security',\s*'安全与隐私'\]/)
  assert.match(settings, /category === 'security' && <Box data-guide-target="settings-access-lock"><AccessLockSettingsSection\/><\/Box>/)
  assert.doesNotMatch(settings, /category === 'general' &&.*AccessLockSettingsSection/)

  const guide = read('src/data/featureGuideData.ts')
  assert.match(guide, /route:\s*'\/settings\?section=security'/)
  assert.match(guide, /entry:\s*'设置 → 安全与隐私'/)
})

test('Release 3.7.4: CamouflageWorkspace keeps 60 innocent movies, hides management menus, and shows neutral play failure', () => {
  const camo = read('src/components/CamouflageWorkspace.tsx')
  assert.match(camo, /CAMOUFLAGE_DEMO_MOVIES/)
  assert.match(camo, /连接失败/)
  assert.match(camo, /DialogContent dividers sx=\{\{ pt: 2\.25 \}\}/)
  // Must never leak management/guide/feedback menus or giveaway words in the decoy UI
  for (const forbidden of ['指南', '反馈', '插件中心', '数据问题处理', 'AI 助手', '已锁定', '伪装', '隐私保护', '示例条目']) {
    assert.equal(camo.includes(forbidden), false, `CamouflageWorkspace must not contain "${forbidden}"`)
  }

  const gate = read('src/components/AccessLockGate.tsx')
  assert.match(gate, /lazy\(\(\) => import\('@\/components\/CamouflageWorkspace'\)\)/)
  assert.match(gate, /previousFailedAttempts/)

  const lockSettings = read('src/components/AccessLockSettingsSection.tsx')
  assert.match(lockSettings, /共用设备隐私伪装模式/)
  assert.match(lockSettings, /我已记住，确认开启/)
  assert.match(lockSettings, /access-lock\.json/)
})

test('Release 3.7.4: AppShell sidebar footer uses 2x2 symmetric layout for versions and guide/feedback pills', () => {
  const appShell = read('src/layouts/AppShell.tsx')
  assert.match(appShell, /gridTemplateColumns:'minmax\(0,1fr\) auto'/)
  assert.match(appShell, /data-guide-target="sidebar-guide-btn"/)
})

test('Release 3.7.4: browser extension zip filename uses ASCII LMM-Browser-Extension-<version>.zip', () => {
  const extBuild = read('browser-extension/build.mjs')
  assert.match(extBuild, /LMM-Browser-Extension-\$\{version\}\.zip/)
  const releaseAll = read('tools/build-release-all.ps1')
  assert.match(releaseAll, /LMM-Browser-Extension-\{0\}\.zip/)
})

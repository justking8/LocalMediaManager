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
  assert.match(guide, /GUIDE_PRIVACY_CINEMA_SECTION/)
  assert.match(guide, /5 种媒体库类型对比与选型指南/)
  const privacyTopic = read('src/data/featureGuidePrivacyTopic.ts')
  assert.match(privacyTopic, /id:\s*'privacy-cinema'/)
  assert.match(privacyTopic, /id:\s*'privacy-cinema-faq'/)
  assert.match(privacyTopic, /院线电影库（配合隐私模式使用）/)
  const diagram = read('src/components/GuideVisualDiagram.tsx')
  assert.match(diagram, /MovieTmdb:/)
  assert.match(diagram, /5 种库对比/)
  const troubleshooting = read('src/data/featureGuideTroubleshooting.ts')
  assert.match(troubleshooting, /id:\s*'err-platform-extension'/)
  assert.match(troubleshooting, /app\.sock/)
  assert.match(troubleshooting, /无法连接到本机后台服务/)
  assert.match(troubleshooting, /影片存在未完成的删除任务，禁止修改/)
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
  assert.match(lockSettings, /隐私伪装模式/)
  assert.match(lockSettings, /我已记住，确认开启/)
  assert.match(lockSettings, /access-lock\.json/)
  assert.match(lockSettings, /lib\.libraryType === 'MovieTmdb'/)
  assert.match(lockSettings, /未开启时界面展示内置 60 部伪装虚拟电影卡片；开启后去除伪装界面直接展示所选院线电影库（仅未解锁可见，不混入私密库）。/)
})

test('Release 3.7.4: zero occurrences of 共用设备 / 共用电脑 across UI, backend, guide, and website copy', () => {
  const checkedFiles = [
    'src/components/AccessLockSettingsSection.tsx',
    'src/pages/LibrariesPage.tsx',
    'src/pages/SettingsPage.tsx',
    'src/data/featureGuideData.ts',
    'src/data/featureGuideCases.ts',
    'src/data/featureGuideButtonTables.ts',
    'src/data/featureGuidePrivacyTopic.ts',
    'src/data/featureGuideTroubleshooting.ts',
    'backend/LocalMediaManager.Bridge/AccessLockService.cs',
    'backend/LocalMediaManager.Bridge/LibraryWorkflowService.cs',
    'website/features.html',
  ]
  for (const rel of checkedFiles) {
    const content = read(rel)
    assert.doesNotMatch(content, /共用设备|共用电脑/, `${rel} must not contain 共用设备 or 共用电脑`)
  }
})

test('CamouflageWorkspace supports dual-mode public cinema playback, column-aligned pagination, and 4-item AppShell nav', () => {
  const camo = read('src/components/CamouflageWorkspace.tsx')
  assert.match(camo, /ResizeObserver/)
  assert.match(camo, /pageSize:\s*cols\s*\*\s*rows/)
  assert.match(camo, /PublicCinemaPlayerDialog/)
  assert.match(camo, /bridge\.publicCinemaOverview/)
  assert.match(camo, /bridge\.publicCinemaMovies/)
  assert.match(camo, /NavMoviesIcon/)
  assert.match(camo, /NavActorsIcon/)
  assert.match(camo, /NavFavoritesIcon/)
  assert.match(camo, /NavHistoryIcon/)
  assert.doesNotMatch(camo, /label:\s*'首页'/)
  assert.doesNotMatch(camo, /label:\s*'标签'/)
  const publicDialog = read('src/components/PublicCinemaPlayerDialog.tsx')
  const floatingPlayer = read('src/components/FloatingCinemaPlayer.tsx')
  assert.match(publicDialog, /bridge\.publicCinemaStreamTicket/)
  assert.match(publicDialog, /bridge\.publicCinemaStopHls/)
  assert.match(publicDialog, /<FloatingCinemaPlayer[\s\S]*publicReadOnly/)
  assert.doesNotMatch(publicDialog, /bridge\.videoSubtitles|bridge\.timelineMarkers|bridge\.movieImages|bridge\.videoSeekPreview/)
  const player = `${publicDialog}\n${floatingPlayer}`
  assert.match(player, /mountArtPlayerCore/)
  assert.match(player, /case 'ArrowRight':/)
  assert.match(player, /case 'ArrowLeft':/)
  assert.match(player, /seekForwardSeconds/)
  assert.match(player, /seekBackwardSeconds/)
  assert.match(player, /showArtControls:\s*false/)
  assert.match(player, /& \.art-bottom,/)
  assert.match(floatingPlayer, /if \(isPublicReadOnly\)/)
  assert.match(floatingPlayer, /export function resolveEffectiveResumePosition/)
})

test('LibrariesPage exposes 院线电影库 last without info alert, AccessLockSettingsSection integrates public library switches without TMDB settings clutter', () => {
  const libraries = read('src/pages/LibrariesPage.tsx')
  assert.match(libraries, /value:\s*'MovieTmdb'/)
  assert.match(libraries, /title:\s*'院线电影库（配合隐私模式使用）'/)
  assert.match(libraries, /豆瓣/)
  assert.match(libraries, /Apple iTunes/)
  assert.match(libraries, /editor\.value\.libraryType === 'MovieTmdb'/)
  assert.match(libraries, />公开库</)
  assert.match(libraries, /隐私伪装未解锁时去除 60 部假壳，直接展示并播放此院线电影库/)
  assert.match(libraries, /isPublicSpace/)
  // Ensure 院线电影库 appears after 文件夹媒体库 (last option)
  assert.ok(libraries.indexOf("title: '院线电影库（配合隐私模式使用）'") > libraries.indexOf("title: '文件夹媒体库'"))
  // Ensure the verbose blue info alert for MovieTmdb was removed
  assert.doesNotMatch(libraries, /普通电影库无需填写任何 API Key/)
  const settings = read('src/pages/SettingsPage.tsx')
  assert.doesNotMatch(settings, /TMDB 普通电影刮削/)
  assert.doesNotMatch(settings, /bridge\.testTmdb/)
  const lockSec = read('src/components/AccessLockSettingsSection.tsx')
  assert.match(lockSec, /公开电影库/)
  assert.match(lockSec, /bridge\.setLibraryPublicSpace/)
  assert.doesNotMatch(lockSec, /前往新建/)
  const detail = read('src/pages/MovieDetailPage.tsx')
  assert.match(detail, /\|\|\s*isTmdbMovieLibrary/)
  assert.match(detail, /subtitleSearchQuery/)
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

test('Issue #52: MovieDetailPage refreshes next neighbor before save-and-next and preserves filter origin after delete', () => {
  const detail = read('src/pages/MovieDetailPage.tsx')
  assert.match(detail, /const resolveFreshNextId = async/)
  assert.match(detail, /const freshNextId = await resolveFreshNextId\(savedMovieId, neighbors\.nextId\)/)
  assert.match(detail, /await resolveFreshNextId\(targetMovieId, neighbors\.nextId\)/)
  assert.match(detail, /if \(canGoBack\) \{\s*navigate\(-1\)/)
})

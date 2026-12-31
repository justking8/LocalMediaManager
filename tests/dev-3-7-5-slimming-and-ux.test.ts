import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import test from 'node:test'

const root = resolve(import.meta.dirname, '..')
const read = (rel: string) => readFileSync(resolve(root, rel), 'utf8')

test('FloatingCinemaPlayer resolveEffectiveResumePosition restarts from 0 when within 5s of end', () => {
  const src = read('src/components/FloatingCinemaPlayer.tsx')
  const fnMatch = src.match(/export function resolveEffectiveResumePosition\([\s\S]*?\n\}/)
  assert.ok(fnMatch, 'resolveEffectiveResumePosition helper must be exported')
  const fnBody = fnMatch[0]
    .replace('export function resolveEffectiveResumePosition(savedPos: number, totalDuration?: number): number', 'return function(savedPos, totalDuration)')
  const resolveEffectiveResumePosition = new Function(fnBody)() as (savedPos: number, totalDuration?: number) => number

  assert.equal(resolveEffectiveResumePosition(0, 120), 0)
  assert.equal(resolveEffectiveResumePosition(0.4, 120), 0)
  assert.equal(resolveEffectiveResumePosition(45, 120), 45)
  assert.equal(resolveEffectiveResumePosition(114.9, 120), 114.9)
  assert.equal(resolveEffectiveResumePosition(115, 120), 0)
  assert.equal(resolveEffectiveResumePosition(119.8, 120), 0)
  assert.equal(resolveEffectiveResumePosition(125, 120), 0)
  // Very short clips (<= 10s) keep valid mid position
  assert.equal(resolveEffectiveResumePosition(4, 8), 4)
  // Unknown duration keeps positive savedPos
  assert.equal(resolveEffectiveResumePosition(30, undefined), 30)
})

test('PublicCinemaPlayerDialog delegates playback to unified FloatingCinemaPlayer in strict publicReadOnly mode', () => {
  const dialog = read('src/components/PublicCinemaPlayerDialog.tsx')
  const floating = read('src/components/FloatingCinemaPlayer.tsx')
  assert.ok(dialog.split(/\r?\n/).length < 360, 'PublicCinemaPlayerDialog must remain a thin adapter over FloatingCinemaPlayer')
  assert.match(dialog, /<FloatingCinemaPlayer[\s\S]*?publicReadOnly/)
  assert.match(dialog, /onStopHls=\{bridge\.publicCinemaStopHls\}/)
  assert.doesNotMatch(dialog, /mountArtPlayerCore/)
  assert.match(floating, /if \(isPublicReadOnly\)/)
  assert.match(floating, /!isPublicReadOnly && !h\.isHlsMode/)
})

test('SmartOrganizationPage exposes manual local resolution scan button and AutomationSection explains built-in plans', () => {
  const bridgeSrc = read('src/services/bridge.ts')
  const smartOrg = read('src/pages/SmartOrganizationPage.tsx')
  const automation = read('src/components/settings/AutomationSection.tsx')

  assert.match(bridgeSrc, /startResolutionScan:[\s\S]*?\/api\/maintenance\/resolution-scan/)
  assert.match(smartOrg, /补扫本地清晰度/)
  assert.match(smartOrg, /bridge\.startResolutionScan\(\)/)
  assert.match(automation, /前往任务中心/)
  assert.match(automation, /内置定时计划覆盖增量\/全量扫描/)
})

test('7 unified business rules keep single source of truth across backend and frontend', () => {
  const publicCinema = read('backend/LocalMediaManager.Bridge/PublicCinemaService.cs')
  const actorProfiles = read('backend/LocalMediaManager.Bridge/ActorProfileProviders.cs')
  const aiMeta = read('backend/LocalMediaManager.Bridge/AiMetadataService.cs')
  const taskCatalog = read('backend/LocalMediaManager.Bridge/TaskLifecycleCatalog.cs')
  const statusBadges = read('src/components/workspace/StatusBadges.tsx')
  const detailHelpers = read('src/components/workspace/movieDetailHelpers.tsx')

  assert.match(publicCinema, /ProductReader\.ClassifyCardResolution\(/)
  assert.match(actorProfiles, /ActorCatalogService\.BuildExcludeCinemaAndPublicActorsSql\(/)
  assert.match(aiMeta, /ActorNameSanitizer\.IsMaleActor\(/)
  assert.match(taskCatalog, /BatchControllableTypesSql/)
  assert.match(statusBadges, /formatTaskStatusLabel/)
  assert.match(detailHelpers, /export const PART_RESOLUTION_NOISE_RE/)
})

test('MovieWall display button does not duplicate title inside MUI Tooltip child', () => {
  const wall = read('src/components/workspace/MovieWall.tsx')
  assert.doesNotMatch(wall, /<Tooltip title="显示设置">\s*<Button[^>]*\btitle="显示设置"/)
})

test('MovieWallDisplayPopover clamps right edge for narrow mobile viewports and InlineTagQuickCreatePill supports Ctrl+Enter save', () => {
  const popover = read('src/components/workspace/MovieWallDisplayPopover.tsx')
  assert.match(popover, /const maxRight = Math\.max\(8, vw - width - 8\)/)
  assert.match(popover, /Math\.min\(maxRight, Math\.max\(8, vw - rect\.right\)\)/)
  assert.match(popover, /minComfortableHeight/)

  const pill = read('src/components/InlineTagQuickCreatePill.tsx')
  assert.match(pill, /onCtrlEnterSave\?:\s*\(createdTag\?: NamedItem\) => void/)
  assert.match(pill, /event\.key === 'Enter' && \(event\.ctrlKey \|\| event\.metaKey\)/)
  const detail = read('src/pages/MovieDetailPage.tsx')
  assert.match(detail, /onCtrlEnterSave=\{\(createdTag\) => saveTagsRef\.current\(createdTag\)\}/)
})

test('Rule boundary fixes: subtitle defaults optional, NAS hides exit backup, lock-all-devices wired, new MovieTmdb defaults public', () => {
  const healthDialog = read('src/components/workspace/MetadataHealthRulesDialog.tsx')
  assert.match(healthDialog, /key:\s*'subtitle',\s*label:\s*'中文字幕',\s*group:\s*'optional',\s*defaultEnabled:\s*false/)
  assert.match(healthDialog, /在线字幕跨周期无结果 ≥ 3 次/)

  const healthGuide = read('src/data/featureGuideHealthTopic.ts')
  assert.match(healthGuide, /9\+7 项/)
  assert.match(healthGuide, /9 项核心 \+ 7 项可选/)

  const settings = read('src/pages/SettingsPage.tsx')
  assert.match(settings, /const isDesktopClientApp = clientCapabilities\(\)\.isDesktop/)
  assert.match(settings, /\{isDesktopClientApp && <SettingRow label="退出时自动备份"/)
  assert.match(settings, /useState\('01:55'\)/)

  const lockSection = read('src/components/AccessLockSettingsSection.tsx')
  assert.match(lockSection, /锁定全部设备/)
  assert.match(lockSection, /accessLock\.lockAll\(\)/)
  const bridgeSrc = read('src/services/bridge.ts')
  assert.match(bridgeSrc, /accessLockLockAll:[\s\S]*?\/api\/access-lock\/lock-all/)

  const libraries = read('src/pages/LibrariesPage.tsx')
  assert.match(libraries, /option\.value === 'MovieTmdb'\s*\?\s*\(editor\.id \? editor\.value\.isPublicSpace : true\)/)
})

test('V11 subtitle detail status, live tag refresh, and custom tag card height tightening', () => {
  const mediaTypes = read('src/types/media.ts')
  assert.match(mediaTypes, /isFilenameHardcoded\?:\s*boolean/)

  const detail = read('src/pages/MovieDetailPage.tsx')
  assert.match(detail, /自带字幕 · 文件名识别/)
  assert.match(detail, /refreshMovieMetaAfterSubtitleChange\(movie\.id\)/)
  assert.match(detail, /const \[filenameHardcodedSub, setFilenameHardcodedSub\] = useState\(false\)/)

  const entityPage = read('src/pages/EntityPage.tsx')
  const cardBlock = entityPage.match(/key=\{category\.id\}[\s\S]{0,1200}borderRadius:\s*2\.5/)
  assert.ok(cardBlock, 'Category card sx block should exist')
  assert.doesNotMatch(cardBlock[0], /height:\s*'100%'/)
})

test('V12 commercial censored rules copy is shared between AutoTagBackfillDialog and Built-in Guide with colored detail view', () => {
  const sharedCopy = read('src/data/autoTagRulesCopy.ts')
  assert.match(sharedCopy, /AUTO_TAG_RULE_CARDS/)
  assert.match(sharedCopy, /AUTO_TAG_DETAIL_SECTIONS/)
  assert.match(sharedCopy, /AUTO_TAG_GUIDE_STEPS/)
  assert.match(sharedCopy, /DMM \/ FANZA/)

  const dialog = read('src/components/AutoTagBackfillDialog.tsx')
  assert.match(dialog, /from '\.\.\/data\/autoTagRulesCopy'/)
  assert.match(dialog, /label="说明"/)
  assert.match(dialog, /setShowDetails\(true\)/)
  assert.match(dialog, /返回概览/)
  assert.match(dialog, /前往内置指南/)

  const guide = read('src/data/featureGuideData.ts')
  assert.match(guide, /from '\.\/autoTagRulesCopy'/)
  assert.match(guide, /steps:\s*AUTO_TAG_GUIDE_STEPS/)
  assert.match(guide, /faqs:\s*AUTO_TAG_GUIDE_FAQS/)
})

import test from 'node:test'
import { readMovieDetailBundle } from './_helpers/readSplitSource.ts'
import assert from 'node:assert/strict'
import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { clientCapabilities } from '../src/services/clientPlatform.ts'
import { extractPlaybackStreamTicket } from '../src/services/playbackSource.ts'

const rootDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..')
const read = (rel: string) => fs.readFileSync(path.join(rootDir, rel), 'utf8')

test('Issue #48: extractPlaybackStreamTicket extracts ticket from hlsUrl, transcodeHlsUrl, or stream url', () => {
  assert.equal(
    extractPlaybackStreamTicket({
      url: 'http://127.0.0.1:47831/api/videos/1/stream/video.mkv?ticket=tok-123',
      hlsUrl: 'http://127.0.0.1:47831/api/videos/1/stream/hls/index.m3u8?ticket=tok-hls',
    }),
    'tok-hls',
  )
  assert.equal(
    extractPlaybackStreamTicket({
      url: 'http://127.0.0.1:47831/api/videos/1/stream/video.mkv?ticket=tok-456',
      transcodeHlsUrl: 'http://127.0.0.1:47831/api/videos/1/stream/hls/index.m3u8?ticket=tok-trans&mode=transcode',
    }),
    'tok-trans',
  )
  assert.equal(
    extractPlaybackStreamTicket({
      url: '/api/videos/1/stream/video.mkv?ticket=tok-rel',
    }),
    'tok-rel',
  )
  assert.equal(extractPlaybackStreamTicket({ url: '/api/videos/1/stream/video.mkv' }), undefined)
})

test('Issue #48: AppShell stops HLS transcode on close, movie switch, pagehide, and quit', () => {
  const appShell = read('src/layouts/AppShell.tsx')
  assert.match(appShell, /bridge\.stopPlaybackHls\(/)
  assert.match(appShell, /extractPlaybackStreamTicket/)
})

test('Issue #47: portable desktop capability is exposed and disables NSIS one-click installer', () => {
  const normalDesktop = clientCapabilities({ isDesktop: true, serverMode: 'Local', isPortableDesktop: false })
  const portableDesktop = clientCapabilities({ isDesktop: true, serverMode: 'Local', isPortableDesktop: true })
  const webClient = clientCapabilities({ isDesktop: false, serverMode: 'Remote', isPortableDesktop: true })

  assert.equal(normalDesktop.isPortableDesktop, false)
  assert.equal(portableDesktop.isPortableDesktop, true)
  assert.equal(webClient.isPortableDesktop, false)

  const updateAction = read('src/components/DesktopUpdateAction.tsx')
  assert.match(updateAction, /!caps\.isPortableDesktop/)
})

test('Issue #49: fnOS gateway-entrypoint cleans stale Unix socket with LF endings and compose stays single-source', () => {
  const entrypointBytes = fs.readFileSync(path.join(rootDir, 'fnos/app/docker/gateway-entrypoint.sh'))
  assert.equal(entrypointBytes.includes(13), false, 'gateway-entrypoint.sh must remain LF-only')
  const entrypoint = entrypointBytes.toString('utf8')
  assert.match(entrypoint, /\[ -S "\$APP_SOCK" \] && \[ ! -L "\$APP_SOCK" \]/)
  assert.match(entrypoint, /rm -f "\$APP_SOCK"/)

  const appCompose = fs.readFileSync(path.join(rootDir, 'fnos/app/docker/docker-compose.yaml'))
  const cmdCompose = fs.readFileSync(path.join(rootDir, 'fnos/cmd/media-auth.compose.yaml'))
  assert.equal(Buffer.compare(appCompose, cmdCompose), 0, 'compose files must remain byte-for-byte identical')
  assert.match(appCompose.toString('utf8'), /--unix-socket \/app\/target\/app\.sock/)
})

test('Dev V3: SettingsPage locks root selector with 正在迁移中 during migration and AppShell mounts completion dialog', () => {
  const settingsPage = read('src/pages/SettingsPage.tsx')
  assert.match(settingsPage, /正在迁移中/)
  assert.match(settingsPage, /disabled=\{rootMigrationActive\}/)
  assert.match(settingsPage, /任务中心/)

  const appShell = read('src/layouts/AppShell.tsx')
  assert.match(appShell, /MediaStorageMigrationDoneDialog/)

  const doneDialog = read('src/components/MediaStorageMigrationDoneDialog.tsx')
  assert.match(doneDialog, /打开旧目录/)
  assert.match(doneDialog, /复制旧目录路径/)
  assert.match(doneDialog, /acknowledgeMediaStorageMigration/)

  const tasksPage = read('src/pages/TasksPage.tsx')
  assert.match(tasksPage, /MediaStorageRootMigration:\s*'媒体资源目录迁移'/)
})

test('Dev V4: Unified ArtPlayer core, Direct Stream, Backup zip migration, and LTX extension badges are wired', () => {
  const artCore = read('src/services/artPlayerCore.ts')
  assert.match(artCore, /import Artplayer from 'artplayer'/)
  assert.match(artCore, /buildDirectStreamUrl/)
  assert.match(artCore, /directStream/)

  const cinema = read('src/components/FloatingCinemaPlayer.tsx')
  assert.match(cinema, /data-player-engine="artplayer"/)
  assert.match(cinema, /原画直通/)

  const shell = read('src/layouts/AppShell.tsx')
  assert.match(shell, /mountArtPlayerCore/)
  assert.match(shell, /data-player-engine="artplayer"/)

  const settings = read('src/pages/SettingsPage.tsx')
  assert.match(settings, /hardwareAccelStatus/)
  assert.match(settings, /result\.changedFields\.includes\('dataBackup'\)/)

  const ltxEngine = read('browser-extension/src/content/siteTagEngine.ts')
  assert.match(ltxEngine, /ltxSiteAdapter/)
  assert.match(ltxEngine, /meta\[name="ltx-app"\]/)
  assert.match(ltxEngine, /\.ssr-card/)
  assert.match(ltxEngine, /有码/)
})

test('Dev V5: ArtPlayer isolates z-index stacking and SettingsPage refreshes backup overview + renders migration done dialog', () => {
  const cinema = read('src/components/FloatingCinemaPlayer.tsx')
  assert.match(cinema, /data-player-engine="artplayer"[\s\S]{0,400}zIndex:\s*1[\s\S]{0,120}isolation:\s*'isolate'/)

  const shell = read('src/layouts/AppShell.tsx')
  assert.match(shell, /data-player-engine="artplayer"[\s\S]{0,400}zIndex:\s*1[\s\S]{0,120}isolation:\s*'isolate'/)

  const settings = read('src/pages/SettingsPage.tsx')
  assert.match(settings, /备份目录迁移已完成/)
  assert.match(settings, /result\.backupDirectoryMigration/)
  assert.match(settings, /bridge\.createBackup\([\s\S]{0,200}bridge\.dataSafetyOverview\(\)/)
})

test('Dev V6: Player single-click fix, unified left-time/right-marker hover card, top-left auto-shot hover time, backup migration task, hideRepeatedNoResult preservation, and wide DeletedHistory dialog', () => {
  const artCore = read('src/services/artPlayerCore.ts')
  assert.match(artCore, /if \(!showArtControls\)[\s\S]{0,450}pointerEvents = 'none'/)

  const cinema = read('src/components/FloatingCinemaPlayer.tsx')
  assert.match(cinema, /a\.ownership === 'User' \|\| a\.locked/)
  assert.match(cinema, /data-testid="cinema-hover-preview-caption"/)
  assert.match(cinema, /justifyContent:\s*'space-between'/)
  assert.doesNotMatch(cinema, /hoveredMediaMarker && typeof hoveredMediaMarker\.captureSeconds === 'number' && duration > 0 && \(\s*<Box/)

  const detail = readMovieDetailBundle()
  assert.match(detail, /shot-capture-time-auto/)
  assert.match(detail, /left:\s*6,\s*top:\s*hasTopLeftTag \? 28 : 6/)

  const settings = read('src/pages/SettingsPage.tsx')
  assert.match(settings, /LMM_BACKUP_DIR_MIGRATION_EVENT/)
  assert.match(settings, /draft\?\.metadataHealth\?\.hideRepeatedNoResult !== undefined/)

  const shell = read('src/layouts/AppShell.tsx')
  assert.match(shell, /BackupDirectoryMigrationDoneDialog/)

  const deletedPanel = read('src/components/workspace/DeletedHistoryPanel.tsx')
  assert.match(deletedPanel, /maxWidth="lg"/)
  assert.match(deletedPanel, /flexWrap:\s*'nowrap'/)

  const tasksPage = read('src/pages/TasksPage.tsx')
  assert.match(tasksPage, /BackupDirectoryMigration:\s*'备份目录迁移'/)
})

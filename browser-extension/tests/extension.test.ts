import assert from 'node:assert/strict'
import fs from 'node:fs'
import path from 'node:path'
import test from 'node:test'
import { fileURLToPath } from 'node:url'
import { extractCodeFromHref, extractCodeFromText, isStrictUncensoredCode, normalizeCode } from '../src/shared/codeExtractor.ts'
import { detectCookieSiteFromUrl, formatCookieHeader, isJavBusDomain, isLtxDomain, mergeJavBusMirrors } from '../src/shared/siteConfig.ts'
import { decodePairCode, isApiOnlyServerUrl, normalizeConfig, normalizeServerUrl } from '../src/shared/storage.ts'
import { buildExtensionReleaseUrl, compareDotVersions, isServerVersionNewer, LMM_RELEASES_URL } from '../src/shared/versionCompare.ts'
import { buildOwnedEditionBadges, formatRatingBadgeText, resolveCardDisplayStatus } from '../src/content/siteTagEngine.ts'

const __dirname = path.dirname(fileURLToPath(import.meta.url))
const extRoot = path.resolve(__dirname, '..')

test('codeExtractor normalizes standard, FC2, Heyzo, and preserves uncensored dash/underscore isolation', () => {
  assert.equal(normalizeCode('ssis-123'), 'SSIS-123')
  assert.equal(normalizeCode('3dsvr-0123'), '3DSVR-0123')
  assert.equal(normalizeCode('T28-621'), 'T28-621')
  assert.equal(normalizeCode('XXX-AV-22014'), 'XXX-AV-22014')
  assert.equal(normalizeCode('SANDBOX-DEL-001'), 'SANDBOX-DEL-001')
  assert.equal(normalizeCode('  ABP 042  '), 'ABP-042')
  assert.equal(normalizeCode('fc2-ppv-3456789'), 'FC2-PPV-3456789')
  assert.equal(normalizeCode('FC2 1234567'), 'FC2-PPV-1234567')
  assert.equal(normalizeCode('heyzo 1234'), 'HEYZO-1234')
  assert.equal(normalizeCode('052721-001'), '052721-001')
  assert.equal(normalizeCode('052721_001'), '052721_001')
  assert.notEqual(normalizeCode('052721-001'), normalizeCode('052721_001'))
  assert.equal(isStrictUncensoredCode('052721-001'), true)
  assert.equal(isStrictUncensoredCode('052721_001'), true)
  assert.equal(isStrictUncensoredCode('SSIS-123'), false)

  assert.equal(extractCodeFromHref('https://www.javbus.com/SSIS-888'), 'SSIS-888')
  assert.equal(extractCodeFromHref('https://ltxlib.dpdns.org/movie/SSIS-888'), 'SSIS-888')
  assert.equal(extractCodeFromHref('/movie/MIDV-321'), 'MIDV-321')
  assert.equal(extractCodeFromHref('/en/IPX-901'), 'IPX-901')
  assert.equal(extractCodeFromHref('/genre/abc'), '')
  assert.equal(extractCodeFromHref('/star/2pm'), '')
  assert.equal(extractCodeFromHref('/page/2'), '')
  assert.equal(extractCodeFromText('精彩作品 MIDV-666 中文字幕'), 'MIDV-666')
})

test('siteConfig matches built-in & custom JavBus mirrors and detects all 5 Cookie sites', () => {
  assert.equal(isJavBusDomain('www.javbus.com'), true)
  assert.equal(isJavBusDomain('www.buscdn.cfd'), true)
  assert.equal(isJavBusDomain('my-custom-mirror.example.org', ['https://my-custom-mirror.example.org/']), true)
  assert.equal(isJavBusDomain('example.com'), false)
  assert.equal(isLtxDomain('ltxlib.dpdns.org'), true)
  assert.equal(isLtxDomain('https://ltxlib.dpdns.org/movie/SSIS-888'), true)
  assert.equal(isLtxDomain('javbus.com'), false)
  assert.equal(isLtxDomain('other.dpdns.org'), false)

  const merged = mergeJavBusMirrors(['www.javbus.com'], 'https://www.javsee.cfd/', ['https://mirror1.test/', 'www.javbus.com'])
  assert.deepEqual(merged, ['www.javbus.com', 'www.javsee.cfd', 'mirror1.test'])

  assert.equal(detectCookieSiteFromUrl('https://www.javbus.com/SSIS-123')?.siteKey, 'javbus')
  assert.equal(detectCookieSiteFromUrl('https://my-mirror.local/SSIS-123', ['my-mirror.local'])?.siteKey, 'javbus')
  assert.equal(detectCookieSiteFromUrl('https://javdb521.com/v/abc')?.siteKey, 'javdb')
  assert.equal(detectCookieSiteFromUrl('https://www.javlibrary.com/cn/')?.siteKey, 'javlibrary')
  assert.equal(detectCookieSiteFromUrl('https://www.dmm.co.jp/digital/videoa/')?.siteKey, 'dmm')
  assert.equal(detectCookieSiteFromUrl('https://adult.contents.fc2.com/article/1234567/')?.siteKey, 'fc2')
  assert.equal(detectCookieSiteFromUrl('https://github.com/'), null)

  assert.equal(
    formatCookieHeader([
      { name: 'PHPSESSID', value: 'old' },
      { name: 'existmag', value: 'mag' },
      { name: 'PHPSESSID', value: 'new' },
    ]),
    'PHPSESSID=new; existmag=mag',
  )
})

test('storage decodes lmm-pair:// URL-safe base64 pairing code and normalizes defaults', () => {
  const payload = {
    serverUrl: 'http://192.0.2.10:8089/',
    token: 'lmm_ext_testtoken12345',
    javBusBaseUrl: 'https://www.javbus.com',
    javBusMirrorUrls: ['https://www.seejav.cfd'],
  }
  const b64 = Buffer.from(JSON.stringify(payload), 'utf8').toString('base64url')
  const decoded = decodePairCode(`lmm-pair://${b64}`)
  assert.ok(decoded)
  assert.equal(decoded.serverUrl, payload.serverUrl)
  assert.equal(decoded.token, payload.token)
  assert.deepEqual(decoded.javBusMirrorUrls, ['https://www.seejav.cfd'])

  assert.equal(decodePairCode('not-a-pair-code'), null)
  assert.equal(normalizeServerUrl('http://127.0.0.1:47831///'), 'http://127.0.0.1:47831')
  assert.equal(normalizeServerUrl('http://192.0.2.10:5666/app/localmediamanager/'), 'http://192.0.2.10:5666/app/localmediamanager')
  assert.equal(normalizeServerUrl('ftp://invalid'), '')

  assert.equal(isApiOnlyServerUrl('http://127.0.0.1:47831'), true)
  assert.equal(isApiOnlyServerUrl('https://192.0.2.10:47843'), true)
  assert.equal(isApiOnlyServerUrl('http://192.0.2.10:5666/app/localmediamanager'), false)
  assert.equal(isApiOnlyServerUrl('http://192.0.2.10:47832'), false)
  assert.equal(isApiOnlyServerUrl('http://192.0.2.10:8089'), false)

  const cfg = normalizeConfig({ serverUrl: 'http://127.0.0.1:47831/' })
  assert.equal(cfg.cardVisualMode, 'scrim')
  assert.equal(normalizeConfig({ cardVisualMode: 'brightness' as unknown as 'scrim' }).cardVisualMode, 'scrim')
  assert.equal(normalizeConfig({ cardVisualMode: 'badge-only' as unknown as 'scrim' }).cardVisualMode, 'scrim')
  assert.equal(cfg.hideOwned, false)
  assert.equal(cfg.hideDeleted, false)
  assert.equal(cfg.showEditionBadges, true)
  assert.equal(normalizeConfig({ showEditionBadges: false }).showEditionBadges, false)
  assert.equal(cfg.showFloatingBar, false)
})

test('buildOwnedEditionBadges labels mosaic edition (无码/破解/有码) and real resolution without subtitle tag', () => {
  const censored = buildOwnedEditionBadges({
    inputCode: 'SSIS-001',
    normalizedCode: 'SSIS-001',
    status: 'owned',
    mosaicEdition: '有码',
    resolutionLabel: '1080P',
    hasSubtitle: true,
  })
  assert.deepEqual(censored.map(b => b.text), ['有码', '1080P'])

  const cracked = buildOwnedEditionBadges({
    inputCode: 'SSIS-002',
    normalizedCode: 'SSIS-002',
    status: 'owned',
    mosaicEdition: '破解',
    resolutionLabel: '4K',
    hasSubtitle: false,
    rating: 5,
  })
  assert.deepEqual(cracked.map(b => b.text), ['破解', '4K', '5★'])
  assert.equal(cracked[2]?.kind, 'rating')

  assert.equal(formatRatingBadgeText(5), '5★')
  assert.equal(formatRatingBadgeText(1), '1★')
  assert.equal(formatRatingBadgeText(0), null)
  assert.equal(formatRatingBadgeText(null), null)

  const uncensoredNoRes = buildOwnedEditionBadges({
    inputCode: 'FC2-PPV-123456',
    normalizedCode: 'FC2-PPV-123456',
    status: 'owned',
    mosaicEdition: '无码',
    resolutionLabel: null,
    hasSubtitle: false,
  })
  assert.deepEqual(uncensoredNoRes.map(b => b.text), ['无码'])

  const fallbackCensored = buildOwnedEditionBadges({
    inputCode: 'ABP-100',
    normalizedCode: 'ABP-100',
    status: 'owned',
  })
  assert.deepEqual(fallbackCensored.map(b => b.text), ['有码'])
  assert.deepEqual(buildOwnedEditionBadges({ inputCode: 'ABP-101', normalizedCode: 'ABP-101', status: 'deleted' }), [])
})

test('resolveCardDisplayStatus marks censored owned items as upgrade ("可替换") on LTX only', () => {
  const censored = { inputCode: 'SSIS-123', normalizedCode: 'SSIS-123', status: 'owned' as const, mosaicEdition: '有码' as const }
  const cracked = { inputCode: 'MIDV-777', normalizedCode: 'MIDV-777', status: 'owned' as const, mosaicEdition: '破解' as const }
  const uncensored = { inputCode: 'FC2-PPV-1', normalizedCode: 'FC2-PPV-1', status: 'owned' as const, mosaicEdition: '无码' as const }
  const deleted = { inputCode: 'ABP-999', normalizedCode: 'ABP-999', status: 'deleted' as const }
  const notOwned = { inputCode: 'IPX-404', normalizedCode: 'IPX-404', status: 'not_owned' as const }

  assert.equal(resolveCardDisplayStatus('ltx', censored), 'upgrade')
  assert.equal(resolveCardDisplayStatus('ltx', cracked), 'owned')
  assert.equal(resolveCardDisplayStatus('ltx', uncensored), 'owned')
  assert.equal(resolveCardDisplayStatus('ltx', deleted), 'deleted')
  assert.equal(resolveCardDisplayStatus('ltx', notOwned), 'not_owned')

  assert.equal(resolveCardDisplayStatus('javbus', censored), 'owned')
  assert.equal(resolveCardDisplayStatus('javbus', cracked), 'owned')
  assert.equal(resolveCardDisplayStatus('javbus', uncensored), 'owned')
  assert.equal(resolveCardDisplayStatus('javbus', deleted), 'deleted')
})

test('extension UI and source strictly avoid forbidden wording ("避雷" / "封面党")', () => {
  const files: string[] = []
  const walk = (dir: string) => {
    for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
      const full = path.join(dir, entry.name)
      if (entry.isDirectory()) walk(full)
      else if (/\.(ts|js|html|css|json|md)$/.test(entry.name)) files.push(full)
    }
  }
  walk(path.join(extRoot, 'src'))
  files.push(path.join(extRoot, 'manifest.json'), path.join(extRoot, 'README.md'))

  for (const file of files) {
    const content = fs.readFileSync(file, 'utf8')
    assert.equal(content.includes('避雷'), false, `Forbidden word "避雷" found in ${file}`)
    assert.equal(content.includes('封面党'), false, `Forbidden word "封面党" found in ${file}`)
  }
})

test('extension privacy hardening: neutral manifest/popup copy and zero contextMenus permission', () => {
  const manifestRaw = fs.readFileSync(path.join(extRoot, 'manifest.json'), 'utf8')
  const manifest = JSON.parse(manifestRaw) as { description: string; permissions: string[] }
  assert.equal(manifest.permissions.includes('contextMenus'), false, 'contextMenus permission must be removed')
  for (const sensitive of ['JavBus', 'LTX', '番号', '码型']) {
    assert.equal(manifest.description.includes(sensitive), false, `manifest.description must not contain "${sensitive}"`)
  }

  const popupHtml = fs.readFileSync(path.join(extRoot, 'src', 'popup', 'popup.html'), 'utf8')
  for (const sensitive of ['JavBus', 'LTX', '番号', '码型']) {
    assert.equal(popupHtml.includes(sensitive), false, `popup.html must not contain "${sensitive}"`)
  }

  const sw = fs.readFileSync(path.join(extRoot, 'src', 'background', 'serviceWorker.ts'), 'utf8')
  assert.equal(sw.includes('contextMenus'), false, 'serviceWorker.ts must not register contextMenus')
})

test('versionCompare detects newer server version and builds release download URL', () => {
  assert.equal(compareDotVersions('3.7.3', '3.7.4'), -1)
  assert.equal(compareDotVersions('v3.7.4', '3.7.4'), 0)
  assert.equal(compareDotVersions('3.7.5', '3.7.4'), 1)
  assert.equal(isServerVersionNewer('3.7.3', '3.7.4'), true)
  assert.equal(isServerVersionNewer('3.7.4', '3.7.4'), false)
  assert.equal(isServerVersionNewer('3.7.5', '3.7.4'), false)
  assert.equal(
    buildExtensionReleaseUrl('3.7.4'),
    'https://github.com/xiaoxuan19911030-commits/LocalMediaManager/releases/tag/v3.7.4',
  )
  assert.equal(buildExtensionReleaseUrl('invalid'), LMM_RELEASES_URL)
})

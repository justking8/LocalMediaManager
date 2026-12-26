/**
 * Shared multi-site tagging engine & site adapters (JavBus + LTX).
 * Keeps pure badge classification and DOM site selectors decoupled from runtime wiring.
 */

import { extractCodeFromHref, extractCodeFromText } from '../shared/codeExtractor.ts'
import { isJavBusDomain, isLtxDomain } from '../shared/siteConfig.ts'
import type { CodeCheckItem, ExtensionConfig } from '../shared/types.ts'

export type EditionBadgeKind = 'uncensored' | 'cracked' | 'censored' | 'resolution' | 'subtitle' | 'rating'
export type CardDisplayStatus = 'owned' | 'upgrade' | 'deleted' | 'not_owned'

export interface EditionBadgeToken {
  text: string
  kind: EditionBadgeKind
}

/**
 * Resolves the visual status for a card on a given site:
 * - On LTX (a 100% cracked/decensored library), an owned movie that is only censored (有码)
 *   is surfaced as 'upgrade' ("可替换") instead of dimmed 'owned', so wash-upgrade targets
 *   stay bright and remain visible even when "隐藏已入库" is enabled.
 * - On JavBus (or if LMM already owns 破解 / 无码 on LTX), returns standard 'owned'.
 */
export function resolveCardDisplayStatus(siteId: 'javbus' | 'ltx', item: CodeCheckItem): CardDisplayStatus {
  if (item.status === 'deleted') return 'deleted'
  if (item.status !== 'owned') return 'not_owned'
  if (siteId === 'ltx') {
    const alreadyUpgraded = item.mosaicEdition === '无码'
      || item.mosaicEdition === '破解'
      || (!item.mosaicEdition && Boolean(item.isUncensored))
    if (!alreadyUpgraded) return 'upgrade'
  }
  return 'owned'
}

export interface DetailPageInfo {
  code: string
  title: string
  actors: string
  coverHost: HTMLElement
  coverMediaEl: HTMLElement | null
}

export interface SiteAdapter {
  readonly id: 'javbus' | 'ltx'
  matchesPage(cfg: ExtensionConfig): boolean
  findCards(): HTMLElement[]
  extractCardCode(card: HTMLElement): string
  findCardFrame(card: HTMLElement): HTMLElement
  extractDetailPage(): DetailPageInfo | null
  isRelevantMutationNode(node: HTMLElement): boolean
}

export function formatRatingBadgeText(rating?: number | null): string | null {
  if (typeof rating !== 'number' || !Number.isFinite(rating) || rating <= 0) return null
  const formatted = Number.isInteger(rating) ? String(rating) : String(Number(rating.toFixed(1)))
  return `${formatted}★`
}

/**
 * Computes compact wash-upgrade micro-badges for an owned movie:
 * - Always classifies mosaic edition: 无码 / 破解 / 有码 (censored is explicitly labeled so
 *   upgrade targets stand out immediately on LTX and JavBus).
 * - Appends real probed resolution (4K / 2K / 1080P / 720P / 标清) only when known.
 * - Appends user star rating (e.g. 5★) when rated (> 0).
 * (Subtitles are intentionally omitted on cards because LMM includes built-in subtitle sync.)
 */
export function buildOwnedEditionBadges(item: CodeCheckItem): EditionBadgeToken[] {
  if (item.status !== 'owned') return []
  const badges: EditionBadgeToken[] = []

  if (item.mosaicEdition === '无码' || (!item.mosaicEdition && item.isUncensored)) {
    badges.push({ text: '无码', kind: 'uncensored' })
  } else if (item.mosaicEdition === '破解') {
    badges.push({ text: '破解', kind: 'cracked' })
  } else {
    badges.push({ text: '有码', kind: 'censored' })
  }

  const res = item.resolutionLabel || (item.is4k ? '4K' : null)
  if (res) {
    badges.push({ text: res, kind: 'resolution' })
  }

  const ratingText = formatRatingBadgeText(item.rating)
  if (ratingText) {
    badges.push({ text: ratingText, kind: 'rating' })
  }

  return badges
}

function hasJavBusDomSignature(): boolean {
  const title = (document.title || '').toLowerCase()
  const hasWaterfall = Boolean(document.querySelector('#waterfall a.movie-box, a.movie-box .photo-frame'))
  const hasDetail = Boolean(document.querySelector('.row.movie .info, .movie .info span[style*="color:#CC0000"]'))
  if (!hasWaterfall && !hasDetail) return false
  if (title.includes('javbus')) return true
  const keywords = document.querySelector('meta[name="keywords"]')?.getAttribute('content') || ''
  return /javbus/i.test(keywords)
}

export const javbusSiteAdapter: SiteAdapter = {
  id: 'javbus',
  matchesPage(cfg) {
    if (isJavBusDomain(window.location.hostname, cfg.javbusDomains)) return true
    return hasJavBusDomSignature()
  },
  findCards() {
    const waterfallItems = Array.from(document.querySelectorAll<HTMLElement>('#waterfall .item'))
    if (waterfallItems.length > 0) {
      return waterfallItems.filter(el => Boolean(el.querySelector('a.movie-box')))
    }
    return Array.from(document.querySelectorAll<HTMLElement>('a.movie-box'))
  },
  extractCardCode(card) {
    const anchor = card.matches('a.movie-box') ? card : card.querySelector<HTMLAnchorElement>('a.movie-box')
    const dateTags = card.querySelectorAll('date')
    if (dateTags.length > 0) {
      const first = extractCodeFromText(dateTags[0].textContent)
      if (first) return first
    }
    if (anchor?.getAttribute('href')) {
      const fromHref = extractCodeFromHref(anchor.getAttribute('href'))
      if (fromHref) return fromHref
    }
    const titleEl = card.querySelector('.photo-info span')
    if (titleEl?.textContent) {
      const fromTitle = extractCodeFromText(titleEl.textContent)
      if (fromTitle) return fromTitle
    }
    return ''
  },
  findCardFrame(card) {
    return card.querySelector<HTMLElement>('.photo-frame') || card
  },
  extractDetailPage() {
    const infoBox = document.querySelector<HTMLElement>('.row.movie .info, .movie .info')
    if (!infoBox) return null

    let code = ''
    const codeSpan = infoBox.querySelector<HTMLElement>('span[style*="CC0000" i], p:first-child span:nth-of-type(2)')
    if (codeSpan?.textContent) {
      code = extractCodeFromText(codeSpan.textContent)
    }
    if (!code) {
      code = extractCodeFromHref(window.location.href)
    }
    if (!code) return null

    const titleEl = document.querySelector<HTMLElement>('h3, .container h3')
    const title = (titleEl?.textContent || '').replace(code, '').trim().slice(0, 120)
    const actorEls = Array.from(infoBox.querySelectorAll<HTMLElement>('.genre a[href*="/star/"], .star-name a'))
    const actors = [...new Set(actorEls.map(el => (el.textContent || '').trim()).filter(Boolean))].slice(0, 4).join('、')

    const screencap = document.querySelector<HTMLElement>('.row.movie .screencap, .movie .screencap')
    const bigImage = document.querySelector<HTMLElement>('.row.movie .bigImage, .movie .bigImage')
    const coverImg = document.querySelector<HTMLElement>('.row.movie .screencap img, .movie .screencap img, .row.movie .bigImage img')
    const coverHost = screencap ?? bigImage?.parentElement ?? infoBox
    const coverMediaEl = coverImg ?? bigImage

    return { code, title, actors, coverHost, coverMediaEl }
  },
  isRelevantMutationNode(node) {
    return Boolean(node.matches?.('.item, a.movie-box') || node.querySelector?.('a.movie-box'))
  },
}

function hasLtxDomSignature(): boolean {
  if (document.querySelector('meta[name="ltx-app"]')) return true
  return false
}

export const ltxSiteAdapter: SiteAdapter = {
  id: 'ltx',
  matchesPage() {
    if (isLtxDomain(window.location.hostname)) return true
    return hasLtxDomSignature()
  },
  findCards() {
    const ssrCards = Array.from(document.querySelectorAll<HTMLElement>('.ssr-card'))
    if (ssrCards.length > 0) return ssrCards
    // Hydrated LTX Vue list cards (<article class="card"> with .cover + button.code / a[href*="/movie/"])
    // Do NOT require <img> to exist yet so lazy-loaded covers still dim and tag immediately.
    const vueCards = Array.from(document.querySelectorAll<HTMLElement>('article.card, .card'))
      .filter(el => Boolean(el.querySelector('.cover, a[href*="/movie/"], button.code')))
    if (vueCards.length > 0) return vueCards
    // Fallback for any other LTX list cards linking to /movie/<CODE>
    const seen = new Set<HTMLElement>()
    const cards: HTMLElement[] = []
    for (const anchor of Array.from(document.querySelectorAll<HTMLAnchorElement>('a[href*="/movie/"]'))) {
      if (anchor.closest('header, nav, footer')) continue
      const host = anchor.closest<HTMLElement>('article, li, .card, .movie-card') || anchor
      if (seen.has(host)) continue
      seen.add(host)
      cards.push(host)
    }
    return cards
  },
  extractCardCode(card) {
    const dataCode = card.getAttribute('data-code') || card.getAttribute('data-movie-code')
    if (dataCode) {
      const normalized = extractCodeFromText(dataCode)
      if (normalized) return normalized
    }
    const codeBtn = card.querySelector<HTMLElement>('button.code, .ssr-code')
    if (codeBtn?.textContent) {
      const fromBtn = extractCodeFromText(codeBtn.textContent)
      if (fromBtn) return fromBtn
    }
    const anchor = card.matches('a[href*="/movie/"]')
      ? (card as HTMLAnchorElement)
      : card.querySelector<HTMLAnchorElement>('a[href*="/movie/"]')
    if (anchor?.getAttribute('href')) {
      const fromHref = extractCodeFromHref(anchor.getAttribute('href'))
      if (fromHref) return fromHref
    }
    const imgAlt = card.querySelector<HTMLImageElement>('img')?.getAttribute('alt')
    if (imgAlt) {
      const fromAlt = extractCodeFromText(imgAlt)
      if (fromAlt) return fromAlt
    }
    return extractCodeFromText(card.textContent)
  },
  findCardFrame(card) {
    const explicit = card.querySelector<HTMLElement>('.ssr-thumb, .cover, .ssr-card-cover, .cover-wrap, .poster-wrap, .thumb, figure')
    if (explicit) return explicit
    const img = card.querySelector<HTMLImageElement>('img')
    let container: HTMLElement | null = img?.parentElement ?? null
    if (container?.tagName === 'PICTURE') container = container.parentElement
    // On hydrated LTX cards, <img> is wrapped in <a class="cover-btn"> inside the cover wrapper
    // while sibling <span class="score"> lives on that outer cover wrapper.
    if (container?.tagName === 'A' && container.parentElement && container.parentElement !== card && container.parentElement !== document.body) {
      container = container.parentElement
    }
    if (container && container !== document.body) {
      return container
    }
    return card
  },
  extractDetailPage() {
    if (!/\/movie\/[^/?#]+/i.test(window.location.pathname)) return null
    let code = extractCodeFromHref(window.location.href)
    if (!code) {
      const heading = document.querySelector<HTMLElement>('h1, .movie-code, .detail-code')
      code = extractCodeFromText(heading?.textContent)
    }
    if (!code) return null

    const titleEl = document.querySelector<HTMLElement>('h1, main h2, .movie-title')
    const rawTitle = (titleEl?.textContent || document.title || '').replace(code, '').trim()
    const title = rawTitle.slice(0, 120)
    const actorEls = Array.from(document.querySelectorAll<HTMLElement>('a[href*="/actor/"], a[href*="/star/"], a[href*="/actress/"]'))
    const actors = [...new Set(actorEls.map(el => (el.textContent || '').trim()).filter(Boolean))].slice(0, 4).join('、')

    // Pick the primary detail cover image (skip tiny icons and related .ssr-card thumbnails)
    const candidateImgs = Array.from(document.querySelectorAll<HTMLImageElement>('main img, article img, .movie-detail img, .detail-cover img, img'))
      .filter(img => !img.closest('.ssr-card') && !img.closest('header') && !img.closest('nav'))
    const coverImg = candidateImgs.find(img => {
      const r = img.getBoundingClientRect()
      return r.width >= 180 || img.naturalWidth >= 180 || /cover|poster|fanart|thumb|jav/i.test(img.className + ' ' + img.src)
    }) ?? candidateImgs[0] ?? null

    const coverHost = coverImg?.parentElement ?? document.querySelector<HTMLElement>('main, article, body')!
    return { code, title, actors, coverHost, coverMediaEl: coverImg }
  },
  isRelevantMutationNode(node) {
    return Boolean(
      node.matches?.('.ssr-card, .card, .cover, a[href*="/movie/"], button.code')
      || node.querySelector?.('.ssr-card, .card, .cover, a[href*="/movie/"], button.code'),
    )
  },
}

export const ALL_SITE_ADAPTERS: readonly SiteAdapter[] = [ltxSiteAdapter, javbusSiteAdapter]

export function detectSiteAdapter(cfg: ExtensionConfig): SiteAdapter | null {
  for (const adapter of ALL_SITE_ADAPTERS) {
    if (adapter.matchesPage(cfg)) return adapter
  }
  return null
}

/**
 * Unified site content script powered by siteTagEngine (JavBus + LTX).
 * Displays clean "已入库" (with optional wash-upgrade edition/resolution/subtitle micro-tags)
 * and "已删除" badges, cinema dark scrim & hide filters, and detail-page "+ 记入已删除".
 */

import { CONFIG_STORAGE_KEY, isApiOnlyServerUrl } from '../shared/storage'
import type { CodeCheckItem, CodeCheckResponse, ExtensionConfig } from '../shared/types'
import {
  buildOwnedEditionBadges,
  detectSiteAdapter,
  formatRatingBadgeText,
  resolveCardDisplayStatus,
  type CardDisplayStatus,
  type DetailPageInfo,
  type SiteAdapter,
} from './siteTagEngine'

interface CheckCodesReply {
  ok: boolean
  result?: CodeCheckResponse
  error?: string
}

interface GetConfigReply {
  ok: boolean
  config?: ExtensionConfig
}

const CARD_ATTR = 'data-lmm-code'
const STATUS_ATTR = 'data-lmm-status'
const DETAIL_BANNER_ID = 'lmm-ext-detail-banner'
const FLOATING_BAR_ID = 'lmm-ext-floating-bar'

let currentConfig: ExtensionConfig | null = null
let activeAdapter: SiteAdapter | null = null
let active = false
let observer: MutationObserver | null = null
let scanTimer: number | null = null
let scanPendingSince = 0
let lastHref = ''
const SCAN_DEBOUNCE_MS = 70
const SCAN_MAX_WAIT_MS = 200
const statusByCode = new Map<string, CodeCheckItem>()
let lastStats = { owned: 0, deleted: 0, notOwned: 0, total: 0 }

function isRuntimeAlive(): boolean {
  try {
    return typeof chrome !== 'undefined' && Boolean(chrome?.runtime?.id)
  } catch {
    return false
  }
}

function teardownOnInvalidation() {
  active = false
  if (observer) {
    observer.disconnect()
    observer = null
  }
  if (scanTimer !== null) {
    window.clearTimeout(scanTimer)
    scanTimer = null
  }
}

function sendRuntime<T>(message: Record<string, unknown>): Promise<T> {
  return new Promise((resolve, reject) => {
    if (!isRuntimeAlive()) {
      teardownOnInvalidation()
      reject(new Error('Extension context invalidated'))
      return
    }
    try {
      chrome.runtime.sendMessage(message, (reply: T) => {
        if (!isRuntimeAlive()) {
          teardownOnInvalidation()
          reject(new Error('Extension context invalidated'))
          return
        }
        if (chrome.runtime.lastError) {
          reject(new Error(chrome.runtime.lastError.message))
          return
        }
        resolve(reply)
      })
    } catch {
      teardownOnInvalidation()
      reject(new Error('Extension context invalidated'))
    }
  })
}

function resolveAdapter(cfg: ExtensionConfig): SiteAdapter | null {
  return detectSiteAdapter(cfg)
}

function applyRootDisplayAttrs(cfg: ExtensionConfig) {
  const root = document.documentElement
  if (activeAdapter) root.setAttribute('data-lmm-site', activeAdapter.id)
  root.setAttribute('data-lmm-visual-mode', cfg.cardVisualMode)
  root.setAttribute('data-lmm-hide-owned', cfg.hideOwned ? '1' : '0')
  root.setAttribute('data-lmm-hide-deleted', cfg.hideDeleted ? '1' : '0')
  root.setAttribute('data-lmm-show-editions', cfg.showEditionBadges ? '1' : '0')
}

function formatDeletedTooltip(item: CodeCheckItem): string {
  const parts: string[] = ['已删除记录']
  if (item.deletedAt) parts.push(`删除日期：${item.deletedAt.slice(0, 10)}`)
  if (item.lastRating && item.lastRating > 0) parts.push(`删前评分：${item.lastRating}★`)
  if (item.libraryName) parts.push(`原库：${item.libraryName}`)
  if (item.reason) parts.push(`备注：${item.reason}`)
  return parts.join(' · ')
}

function formatOwnedTooltip(code: string, item: CodeCheckItem, apiOnly: boolean, displayStatus: CardDisplayStatus = 'owned'): string {
  const lead = displayStatus === 'upgrade'
    ? (apiOnly ? `LMM 库内当前为有码，本站有破解版可替换：${code}` : `LMM 库内当前为有码，本站有破解版可替换（点此在 LMM 查看：${code}）`)
    : (apiOnly ? `已在 LMM 入库：${code}（当前连桌面端 API，请在桌面端查看）` : `在 LMM 中打开：${code}`)
  const parts: string[] = [lead]
  if (item.rating && item.rating > 0) parts.push(`评分 ${item.rating}★`)
  const badges = buildOwnedEditionBadges(item).map(b => b.text)
  if (badges.length > 0) parts.push(badges.join('/'))
  if (item.title) parts.push(item.title)
  return parts.join(' · ')
}

function createEditionBadgesEl(item: CodeCheckItem): HTMLElement | null {
  const tokens = buildOwnedEditionBadges(item)
  if (tokens.length === 0) return null
  const wrap = document.createElement('span')
  wrap.className = 'lmm-ext-editions'
  for (const token of tokens) {
    const tag = document.createElement('span')
    tag.className = `lmm-ext-mini-tag lmm-ext-tag-${token.kind}`
    tag.textContent = token.text
    wrap.appendChild(tag)
  }
  return wrap
}

function renderCardOverlay(adapter: SiteAdapter, card: HTMLElement, code: string, item: CodeCheckItem) {
  const displayStatus = resolveCardDisplayStatus(adapter.id, item)
  const frame = adapter.findCardFrame(card)
  const existingBar = frame.querySelector('.lmm-ext-badge-bar')
  if (
    card.getAttribute(CARD_ATTR) === code
    && card.getAttribute(STATUS_ATTR) === displayStatus
    && frame.getAttribute('data-lmm-frame') === '1'
    && (displayStatus === 'not_owned' ? !existingBar : Boolean(existingBar))
  ) {
    return
  }

  card.setAttribute(CARD_ATTR, code)
  card.setAttribute(STATUS_ATTR, displayStatus)

  frame.setAttribute('data-lmm-frame', '1')
  frame.classList.add('lmm-ext-card-frame')
  if (getComputedStyle(frame).position === 'static') {
    frame.style.position = 'relative'
  }

  existingBar?.remove()
  if (displayStatus === 'not_owned') return

  const bar = document.createElement('div')
  bar.className = 'lmm-ext-badge-bar'
  const apiOnly = isApiOnlyServerUrl(currentConfig?.serverUrl)

  if (displayStatus === 'owned' || displayStatus === 'upgrade') {
    const editionsEl = createEditionBadgesEl(item)

    const isUpgrade = displayStatus === 'upgrade'
    const badge = document.createElement(apiOnly ? 'span' : 'button')
    if (badge instanceof HTMLButtonElement) badge.type = 'button'
    badge.className = isUpgrade ? 'lmm-ext-pill lmm-ext-pill-upgrade' : 'lmm-ext-pill lmm-ext-pill-owned'
    const dot = document.createElement('span')
    dot.className = isUpgrade ? 'lmm-ext-dot lmm-ext-dot-upgrade' : 'lmm-ext-dot lmm-ext-dot-owned'
    badge.appendChild(dot)
    badge.appendChild(document.createTextNode(isUpgrade ? '可替换' : '已入库'))
    badge.title = formatOwnedTooltip(code, item, apiOnly, displayStatus)
    if (!apiOnly) {
      badge.addEventListener('click', (event) => {
        event.preventDefault()
        event.stopPropagation()
        void sendRuntime({ type: 'OPEN_LMM_MOVIE', movieId: item.movieId, code })
      })
    }
    if (adapter.id === 'ltx') {
      // Bottom-left anchor on LTX: primary status pill hugs left corner, edition micro-tags follow to the right
      bar.appendChild(badge)
      if (editionsEl) bar.appendChild(editionsEl)
    } else {
      if (editionsEl) bar.appendChild(editionsEl)
      bar.appendChild(badge)
    }
  } else if (displayStatus === 'deleted') {
    const ratingText = formatRatingBadgeText(item.lastRating)
    let ratingWrap: HTMLElement | null = null
    if (ratingText) {
      ratingWrap = document.createElement('span')
      ratingWrap.className = 'lmm-ext-editions'
      const tag = document.createElement('span')
      tag.className = 'lmm-ext-mini-tag lmm-ext-tag-rating'
      tag.textContent = ratingText
      ratingWrap.appendChild(tag)
    }

    const badge = document.createElement('span')
    badge.className = 'lmm-ext-pill lmm-ext-pill-deleted'
    const dot = document.createElement('span')
    dot.className = 'lmm-ext-dot lmm-ext-dot-deleted'
    badge.appendChild(dot)
    badge.appendChild(document.createTextNode('已删除'))
    badge.title = formatDeletedTooltip(item)

    if (adapter.id === 'ltx') {
      bar.appendChild(badge)
      if (ratingWrap) bar.appendChild(ratingWrap)
    } else {
      if (ratingWrap) bar.appendChild(ratingWrap)
      bar.appendChild(badge)
    }
  }

  frame.appendChild(bar)
}

let detailResizeHandler: (() => void) | null = null

function measureLtxDetailBottomRightObstruction(host: HTMLElement, banner: HTMLElement, hRect: DOMRect, mRect: DOMRect): number {
  let maxRightOccupied = 0
  const searchRoot = host.parentElement && host.parentElement !== document.body ? host.parentElement : host
  for (const el of Array.from(searchRoot.querySelectorAll<HTMLElement>('.score, .ssr-score, .score-pill, [class*="score" i], [class*="rating" i], span, div, button'))) {
    if (el === banner || banner.contains(el) || el.contains(banner) || el === host) continue
    if (el.tagName === 'IMG' || el.tagName === 'A') continue
    const style = getComputedStyle(el)
    if (style.position !== 'absolute' && style.position !== 'fixed') continue
    const r = el.getBoundingClientRect()
    if (r.width < 24 || r.width > 220 || r.height < 14 || r.height > 48) continue
    const nearBottom = Math.abs(mRect.bottom - r.bottom) <= 28
    const nearRight = Math.abs(mRect.right - r.right) <= 28
    if (!nearBottom || !nearRight) continue
    const occupiedFromHostRight = Math.round(hRect.right - r.left) + 8
    if (occupiedFromHostRight > maxRightOccupied) maxRightOccupied = occupiedFromHostRight
  }
  return maxRightOccupied
}

function alignDetailOverlay(banner: HTMLElement, host: HTMLElement, mediaEl: HTMLElement | null) {
  const isLtx = activeAdapter?.id === 'ltx'
  banner.style.left = 'auto'
  if (!mediaEl || mediaEl === host) {
    banner.style.right = isLtx ? '104px' : '8px'
    banner.style.bottom = '8px'
    return
  }
  const hRect = host.getBoundingClientRect()
  const mRect = mediaEl.getBoundingClientRect()
  if (mRect.width <= 0 || mRect.height <= 0) {
    banner.style.right = isLtx ? '104px' : '8px'
    banner.style.bottom = '8px'
    return
  }
  const baseRightInset = Math.max(8, Math.round(hRect.right - mRect.right) + 8)
  const bottomInset = Math.max(8, Math.round(hRect.bottom - mRect.bottom) + 8)
  if (isLtx) {
    const occupied = measureLtxDetailBottomRightObstruction(host, banner, hRect, mRect)
    const rightInset = occupied > baseRightInset ? occupied : baseRightInset
    banner.style.right = `${rightInset}px`
    banner.style.maxWidth = `calc(100% - ${rightInset + 8}px)`
  } else {
    banner.style.right = `${baseRightInset}px`
    banner.style.maxWidth = 'calc(100% - 16px)'
  }
  banner.style.bottom = `${bottomInset}px`
}

function renderDetailBanner(detail: DetailPageInfo, item: CodeCheckItem, noteExpanded = false) {
  document.getElementById(DETAIL_BANNER_ID)?.remove()
  if (detailResizeHandler) {
    window.removeEventListener('resize', detailResizeHandler)
    detailResizeHandler = null
  }

  const host = detail.coverHost
  if (getComputedStyle(host).position === 'static') {
    host.style.position = 'relative'
  }

  const detailDisplayStatus = resolveCardDisplayStatus(activeAdapter?.id ?? 'javbus', item)
  const banner = document.createElement('div')
  banner.id = DETAIL_BANNER_ID
  banner.className = `lmm-ext-s3-overlay lmm-ext-detail-${detailDisplayStatus}`
  banner.addEventListener('click', (e) => e.stopPropagation())

  if (detailDisplayStatus === 'owned' || detailDisplayStatus === 'upgrade') {
    const isUpgrade = detailDisplayStatus === 'upgrade'
    const apiOnly = isApiOnlyServerUrl(currentConfig?.serverUrl)
    const pill = document.createElement(apiOnly ? 'span' : 'button')
    if (pill instanceof HTMLButtonElement) pill.type = 'button'
    pill.className = 'lmm-ext-s3-pill'
    pill.title = formatOwnedTooltip(detail.code, item, apiOnly, detailDisplayStatus)

    const dot = document.createElement('span')
    dot.className = isUpgrade ? 'lmm-ext-dot lmm-ext-dot-upgrade' : 'lmm-ext-dot lmm-ext-dot-owned'
    pill.appendChild(dot)
    pill.appendChild(document.createTextNode(isUpgrade ? '可替换' : '已入库'))

    const flags = buildOwnedEditionBadges(item).map(b => b.text)
    const meta = document.createElement('span')
    meta.className = 'lmm-ext-s3-meta'
    if (apiOnly) {
      meta.textContent = flags.length > 0 ? `${flags.join(' · ')} · 桌面端片库` : '桌面端片库'
    } else {
      meta.textContent = flags.length > 0 ? `${flags.join(' · ')} · 点此在 LMM 查看` : '点此在 LMM 查看'
      pill.addEventListener('click', (e) => {
        e.preventDefault()
        e.stopPropagation()
        void sendRuntime({ type: 'OPEN_LMM_MOVIE', movieId: item.movieId, code: detail.code })
      })
    }
    pill.appendChild(meta)
    banner.appendChild(pill)
  } else if (item.status === 'deleted') {
    const pill = document.createElement('span')
    pill.className = 'lmm-ext-s3-pill'
    pill.title = formatDeletedTooltip(item)

    const dot = document.createElement('span')
    dot.className = 'lmm-ext-dot lmm-ext-dot-deleted'
    pill.appendChild(dot)
    pill.appendChild(document.createTextNode('已删除'))

    const parts: string[] = []
    if (item.deletedAt) parts.push(item.deletedAt.slice(0, 10))
    if (item.lastRating && item.lastRating > 0) parts.push(`${item.lastRating}★`)
    if (item.reason) parts.push(item.reason)
    if (parts.length > 0) {
      const meta = document.createElement('span')
      meta.className = 'lmm-ext-s3-meta'
      meta.textContent = parts.join(' · ')
      pill.appendChild(meta)
    }
    banner.appendChild(pill)
  } else if (noteExpanded) {
    const pill = document.createElement('span')
    pill.className = 'lmm-ext-s3-pill lmm-ext-s3-editing'

    const dot = document.createElement('span')
    dot.className = 'lmm-ext-dot lmm-ext-dot-unowned'
    pill.appendChild(dot)

    const noteInput = document.createElement('input')
    noteInput.type = 'text'
    noteInput.className = 'lmm-ext-s3-input'
    noteInput.placeholder = '可选备注（如：不合口味）'
    noteInput.maxLength = 60
    pill.appendChild(noteInput)

    const confirmBtn = document.createElement('button')
    confirmBtn.type = 'button'
    confirmBtn.className = 'lmm-ext-s3-action lmm-ext-s3-action-ok'
    confirmBtn.textContent = '确定'
    const submitDeleted = async () => {
      confirmBtn.disabled = true
      confirmBtn.textContent = '记录中…'
      try {
        const reply = await sendRuntime<{ ok: boolean; error?: string }>({
          type: 'ADD_DELETED_HISTORY',
          payload: {
            code: detail.code,
            title: detail.title,
            actors: detail.actors,
            reason: noteInput.value.trim() || '浏览器插件手动标记',
          },
        })
        if (!reply?.ok) throw new Error(reply?.error || '写入失败')
        const updated: CodeCheckItem = {
          inputCode: detail.code,
          normalizedCode: detail.code,
          status: 'deleted',
          deletedAt: new Date().toISOString(),
          reason: noteInput.value.trim() || '浏览器插件手动标记',
        }
        statusByCode.set(detail.code.toUpperCase(), updated)
        renderDetailBanner(detail, updated, false)
      } catch (err) {
        confirmBtn.disabled = false
        confirmBtn.textContent = '确定'
        noteInput.placeholder = err instanceof Error ? err.message : '写入失败'
      }
    }
    confirmBtn.addEventListener('click', (e) => {
      e.preventDefault()
      e.stopPropagation()
      void submitDeleted()
    })
    noteInput.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') {
        e.preventDefault()
        void submitDeleted()
      } else if (e.key === 'Escape') {
        e.preventDefault()
        renderDetailBanner(detail, item, false)
      }
    })
    pill.appendChild(confirmBtn)

    const cancelBtn = document.createElement('button')
    cancelBtn.type = 'button'
    cancelBtn.className = 'lmm-ext-s3-action'
    cancelBtn.textContent = '×'
    cancelBtn.title = '取消'
    cancelBtn.addEventListener('click', (e) => {
      e.preventDefault()
      e.stopPropagation()
      renderDetailBanner(detail, item, false)
    })
    pill.appendChild(cancelBtn)

    banner.appendChild(pill)
    window.setTimeout(() => noteInput.focus(), 0)
  } else {
    const pill = document.createElement('span')
    pill.className = 'lmm-ext-s3-pill'
    const dot = document.createElement('span')
    dot.className = 'lmm-ext-dot lmm-ext-dot-unowned'
    pill.appendChild(dot)
    pill.appendChild(document.createTextNode('未入库'))
    banner.appendChild(pill)

    const addBtn = document.createElement('button')
    addBtn.type = 'button'
    addBtn.className = 'lmm-ext-s3-action'
    addBtn.textContent = '+ 记入已删除'
    addBtn.addEventListener('click', (e) => {
      e.preventDefault()
      e.stopPropagation()
      renderDetailBanner(detail, item, true)
    })
    banner.appendChild(addBtn)
  }

  host.appendChild(banner)
  const syncPos = () => alignDetailOverlay(banner, host, detail.coverMediaEl)
  syncPos()
  if (activeAdapter?.id === 'ltx') {
    window.setTimeout(syncPos, 280)
  }
  if (detail.coverMediaEl instanceof HTMLImageElement && !detail.coverMediaEl.complete) {
    detail.coverMediaEl.addEventListener('load', syncPos, { once: true })
  }
  detailResizeHandler = syncPos
  window.addEventListener('resize', syncPos)
}

function renderFloatingBar(errorMessage?: string) {
  if (!currentConfig || !currentConfig.showFloatingBar) {
    document.getElementById(FLOATING_BAR_ID)?.remove()
    return
  }
  const cards = activeAdapter ? activeAdapter.findCards() : []
  if (cards.length === 0 && !errorMessage) {
    document.getElementById(FLOATING_BAR_ID)?.remove()
    return
  }

  let bar = document.getElementById(FLOATING_BAR_ID)
  if (!bar) {
    bar = document.createElement('div')
    bar.id = FLOATING_BAR_ID
    bar.className = 'lmm-ext-floating-bar'
    document.body.appendChild(bar)
  }

  const collapsed = currentConfig.floatingBarCollapsed
  bar.classList.toggle('is-collapsed', collapsed)
  bar.innerHTML = ''

  if (collapsed) {
    const expandBtn = document.createElement('button')
    expandBtn.type = 'button'
    expandBtn.className = 'lmm-ext-fb-chip lmm-ext-fb-brand'
    expandBtn.title = '展开 LMM 列表控制条'
    expandBtn.textContent = `LMM · ${lastStats.owned}入/${lastStats.deleted}删`
    expandBtn.addEventListener('click', () => {
      void updateDisplayPatch({ floatingBarCollapsed: false })
    })
    bar.appendChild(expandBtn)
    return
  }

  const brand = document.createElement('span')
  brand.className = 'lmm-ext-fb-title'
  brand.textContent = 'LMM'
  bar.appendChild(brand)

  if (errorMessage) {
    const errEl = document.createElement('span')
    errEl.className = 'lmm-ext-fb-error'
    errEl.textContent = errorMessage
    bar.appendChild(errEl)
  } else {
    const summary = document.createElement('span')
    summary.className = 'lmm-ext-fb-stats'
    summary.textContent = `已入库 ${lastStats.owned} · 已删 ${lastStats.deleted} · 未入库 ${lastStats.notOwned}`
    bar.appendChild(summary)

    const hideOwnedBtn = document.createElement('button')
    hideOwnedBtn.type = 'button'
    hideOwnedBtn.className = `lmm-ext-fb-btn ${currentConfig.hideOwned ? 'is-active' : ''}`
    hideOwnedBtn.textContent = currentConfig.hideOwned ? '已隐入库' : '隐藏已入库'
    hideOwnedBtn.addEventListener('click', () => {
      void updateDisplayPatch({ hideOwned: !currentConfig!.hideOwned })
    })
    bar.appendChild(hideOwnedBtn)

    const hideDeletedBtn = document.createElement('button')
    hideDeletedBtn.type = 'button'
    hideDeletedBtn.className = `lmm-ext-fb-btn ${currentConfig.hideDeleted ? 'is-active' : ''}`
    hideDeletedBtn.textContent = currentConfig.hideDeleted ? '已隐已删' : '隐藏已删'
    hideDeletedBtn.addEventListener('click', () => {
      void updateDisplayPatch({ hideDeleted: !currentConfig!.hideDeleted })
    })
    bar.appendChild(hideDeletedBtn)
  }

  const collapseBtn = document.createElement('button')
  collapseBtn.type = 'button'
  collapseBtn.className = 'lmm-ext-fb-collapse'
  collapseBtn.title = '收起控制条'
  collapseBtn.textContent = '×'
  collapseBtn.addEventListener('click', () => {
    void updateDisplayPatch({ floatingBarCollapsed: true })
  })
  bar.appendChild(collapseBtn)
}

async function updateDisplayPatch(patch: Partial<ExtensionConfig>) {
  const reply = await sendRuntime<{ ok: boolean; config?: ExtensionConfig }>({
    type: 'SAVE_CONFIG',
    patch,
  })
  if (reply?.ok && reply.config) {
    currentConfig = reply.config
    applyRootDisplayAttrs(reply.config)
    renderFloatingBar()
  }
}

async function scanPage(bypassCache = false) {
  if (!currentConfig || !active || !activeAdapter) return
  const adapter = activeAdapter
  applyRootDisplayAttrs(currentConfig)

  const cards = adapter.findCards()
  const detail = adapter.extractDetailPage()

  const cardPairs: Array<{ el: HTMLElement; code: string }> = []
  const codes = new Set<string>()
  for (const card of cards) {
    const code = adapter.extractCardCode(card)
    if (!code) continue
    cardPairs.push({ el: card, code })
    codes.add(code)
  }
  if (detail) codes.add(detail.code)

  if (codes.size === 0) return

  if (!currentConfig.serverUrl || !currentConfig.token) {
    renderFloatingBar('未连接 LMM（请在设置页一键连接）')
    return
  }

  const paintAll = () => {
    let owned = 0
    let deleted = 0
    let notOwned = 0
    for (const { el, code } of cardPairs) {
      const item = statusByCode.get(code.toUpperCase())
      if (!item) continue
      renderCardOverlay(adapter, el, code, item)
      if (item.status === 'owned') owned++
      else if (item.status === 'deleted') deleted++
      else notOwned++
    }
    lastStats = { owned, deleted, notOwned, total: cardPairs.length }
    if (detail) {
      const detailItem = statusByCode.get(detail.code.toUpperCase())
      if (detailItem) renderDetailBanner(detail, detailItem)
    }
  }

  // Paint any already-cached cards synchronously (0ms) so Vue hydration / re-renders never flash untagged
  if (!bypassCache && statusByCode.size > 0) {
    paintAll()
  }

  const codesToQuery = bypassCache
    ? [...codes]
    : [...codes].filter(c => !statusByCode.has(c.toUpperCase()))

  if (codesToQuery.length === 0) {
    renderFloatingBar()
    return
  }

  try {
    const reply = await sendRuntime<CheckCodesReply>({
      type: 'CHECK_CODES',
      codes: codesToQuery,
      bypassCache,
    })
    if (!reply?.ok || !reply.result) {
      renderFloatingBar(reply?.error || '查询 LMM 失败')
      return
    }
    for (const item of reply.result.items) {
      statusByCode.set(item.inputCode.toUpperCase(), item)
      if (item.normalizedCode) statusByCode.set(item.normalizedCode.toUpperCase(), item)
    }
    // Fill any unreturned inputs with explicit not_owned so subsequent mutations won't re-query them
    for (const code of codesToQuery) {
      const key = code.toUpperCase()
      if (!statusByCode.has(key)) {
        statusByCode.set(key, { inputCode: code, normalizedCode: code, status: 'not_owned' })
      }
    }

    paintAll()
    renderFloatingBar()
  } catch (err) {
    renderFloatingBar(err instanceof Error ? err.message : '连接异常')
  }
}

function scheduleScan() {
  const now = Date.now()
  if (scanPendingSince === 0) scanPendingSince = now
  const elapsed = now - scanPendingSince
  const delay = elapsed >= SCAN_MAX_WAIT_MS ? 0 : Math.min(SCAN_DEBOUNCE_MS, SCAN_MAX_WAIT_MS - elapsed)
  if (scanTimer !== null) window.clearTimeout(scanTimer)
  scanTimer = window.setTimeout(() => {
    scanTimer = null
    scanPendingSince = 0
    void scanPage(false)
  }, delay)
}

function startObserver() {
  if (observer) return
  lastHref = window.location.href
  window.addEventListener('popstate', () => {
    lastHref = window.location.href
    scheduleScan()
  })
  observer = new MutationObserver((mutations) => {
    if (window.location.href !== lastHref) {
      lastHref = window.location.href
      scheduleScan()
      return
    }
    const adapter = activeAdapter
    if (!adapter) return
    for (const m of mutations) {
      if (m.type === 'attributes') {
        const target = m.target
        if (target instanceof HTMLElement && adapter.isRelevantMutationNode(target)) {
          scheduleScan()
          return
        }
        continue
      }
      for (const node of Array.from(m.addedNodes)) {
        if (!(node instanceof HTMLElement)) continue
        if (node.id === FLOATING_BAR_ID || node.id === DETAIL_BANNER_ID || node.classList.contains('lmm-ext-badge-bar')) {
          continue
        }
        if (adapter.isRelevantMutationNode(node)) {
          scheduleScan()
          return
        }
      }
    }
  })
  observer.observe(document.body, {
    childList: true,
    subtree: true,
    attributes: true,
    attributeFilter: ['href', 'data-code'],
  })
}

async function init(forceRescan = false) {
  try {
    const reply = await sendRuntime<GetConfigReply>({ type: 'GET_CONFIG' })
    if (!reply?.ok || !reply.config) return
    currentConfig = reply.config
    const matched = resolveAdapter(currentConfig)
    if (!matched) return
    activeAdapter = matched
    active = true
    applyRootDisplayAttrs(currentConfig)
    startObserver()
    await scanPage(forceRescan)
  } catch {
    // Silent on pages where runtime is unavailable
  }
}

chrome.storage?.onChanged?.addListener((changes, area) => {
  if (area !== 'local' || !changes[CONFIG_STORAGE_KEY]) return
  const next = changes[CONFIG_STORAGE_KEY].newValue as ExtensionConfig | undefined
  if (!next) return
  const serverChanged = currentConfig?.serverUrl !== next.serverUrl || currentConfig?.token !== next.token
  currentConfig = next
  if (!active) {
    const matched = resolveAdapter(next)
    if (!matched) return
    activeAdapter = matched
    active = true
    startObserver()
    void scanPage(true)
    return
  }
  applyRootDisplayAttrs(next)
  renderFloatingBar()
  if (serverChanged) {
    void scanPage(true)
  }
})

chrome.runtime?.onMessage?.addListener((message: { type?: string }, _sender, sendResponse) => {
  if (message?.type === 'LMM_RESCAN_PAGE') {
    void init(true).then(() => sendResponse({ ok: true }))
    return true
  }
  return false
})

void init(false)

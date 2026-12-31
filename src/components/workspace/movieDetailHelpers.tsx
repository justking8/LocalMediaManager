import { Box, Typography } from '@mui/material'
import type { WheelEvent } from 'react'
import { LMM_DATA_CHANGED_EVENT } from '@/services/bridge'
import { formatVisiblePath } from '@/services/visiblePath'
import { formatBytes } from '@/utils/format'
import type { ImageAsset, MovieDetail, NamedItem } from '@/types/media'
import type { MovieWallDisplaySettings } from '@/components/workspace/movieWallDisplay'

export const RATING_TAG_NAMES = new Set(['一星', '二星', '三星', '四星', '五星'])
export const RATING_TAG_BY_SCORE: Record<number, string> = { 1: '一星', 2: '二星', 3: '三星', 4: '四星', 5: '五星' }

export const date = (value?: string) => value?.slice(0, 10) || '未知'
export const formatDuration = (seconds: number) => {
  if (!seconds) return '未知'
  const hours = Math.floor(seconds / 3600)
  const minutes = Math.round((seconds % 3600) / 60)
  return hours ? `${hours} 小时 ${minutes} 分钟` : `${minutes} 分钟`
}
export const formatCaptureTime = (seconds: number) => {
  if (!Number.isFinite(seconds) || seconds < 0) return '00:00'
  const total = Math.floor(seconds)
  const h = Math.floor(total / 3600)
  const m = Math.floor((total % 3600) / 60)
  const s = total % 60
  return h > 0
    ? `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`
    : `${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`
}
export const MARKER_COLOR_HEX: Record<string, string> = {
  primary: '#38bdf8',
  amber: '#f59e0b',
  rose: '#fb7185',
  emerald: '#34d399',
  violet: '#a78bfa',
  cyan: '#22d3ee',
}

export function isUsableImageAsset(asset: ImageAsset): boolean {
  if (!asset.url) return false
  const status = (asset.validationStatus ?? '').trim().toLowerCase()
  return status !== 'missing' && status !== 'corrupt' && status !== 'unsupported'
}

export function resolveHeroImageUrl(movie: MovieDetail | undefined, imageAssets: ImageAsset[], detailImageSource: MovieWallDisplaySettings['detailImageSource'] = 'fanart') {
  const usable = imageAssets.filter(isUsableImageAsset)
  const manualDetail = usable.find(asset => asset.type === 'Fanart' && asset.provider === 'ManualDisplay')?.url
    ?? usable.find(asset => asset.type === 'Preview' && asset.provider === 'ManualDisplay')?.url
  if (manualDetail) return manualDetail
  const fanart = usable.find(asset => asset.type === 'Fanart' && asset.primary)?.url
    ?? usable.find(asset => asset.type === 'Fanart')?.url
  const poster = usable.find(asset => asset.type === 'Poster' && asset.primary)?.url
    ?? usable.find(asset => asset.type === 'Poster')?.url
  const generatedCard = usable.find(asset => asset.type === 'GeneratedCard' && asset.provider === 'ManualDisplay')?.url
    ?? usable.find(asset => asset.type === 'GeneratedCard')?.url
  const screenshot = usable.find(asset => asset.type === 'Screenshot' && asset.primary)?.url
    ?? usable.find(asset => asset.type === 'Screenshot')?.url
  const thumbnail = usable.find(asset => asset.type === 'Thumbnail' && asset.primary)?.url
    ?? usable.find(asset => asset.type === 'Thumbnail')?.url
    ?? usable.find(asset => asset.type === 'Poster' && asset.thumbnailUrl)?.thumbnailUrl
  const landscape = usable.find(asset => ['Landscape', 'Banner'].includes(asset.type))?.url
  const preview = usable.find(asset => asset.type === 'Preview')?.url
  if (detailImageSource === 'poster') return poster ?? generatedCard ?? fanart ?? screenshot ?? landscape ?? preview ?? movie?.coverUrl
  if (detailImageSource === 'thumbnail') return thumbnail ?? screenshot ?? poster ?? generatedCard ?? fanart ?? landscape ?? preview ?? movie?.coverUrl
  return fanart ?? screenshot ?? landscape ?? preview ?? generatedCard ?? poster ?? movie?.coverUrl
}

export type ActorAutocompleteOption = NamedItem & { isCreateOption?: boolean }

export type MovieDetailCacheEntry = { movie: MovieDetail; imageAssets: ImageAsset[]; expiresAt: number }
export const MOVIE_DETAIL_CACHE_TTL_MS = 30_000
export const MOVIE_DETAIL_CACHE_MAX = 16
export const movieDetailCache = new Map<number, MovieDetailCacheEntry>()

export function readMovieDetailCache(movieId: number): MovieDetailCacheEntry | undefined {
  const entry = movieDetailCache.get(movieId)
  if (!entry) return undefined
  if (entry.expiresAt <= Date.now()) {
    movieDetailCache.delete(movieId)
    return undefined
  }
  movieDetailCache.delete(movieId)
  movieDetailCache.set(movieId, entry)
  return entry
}

export function writeMovieDetailCache(movieId: number, movie: MovieDetail, imageAssets: ImageAsset[]) {
  movieDetailCache.delete(movieId)
  movieDetailCache.set(movieId, { movie, imageAssets, expiresAt: Date.now() + MOVIE_DETAIL_CACHE_TTL_MS })
  while (movieDetailCache.size > MOVIE_DETAIL_CACHE_MAX) {
    const oldest = movieDetailCache.keys().next().value
    if (oldest === undefined) break
    movieDetailCache.delete(oldest)
  }
}

export function invalidateMovieDetailCache(movieId?: number) {
  if (movieId === undefined) movieDetailCache.clear()
  else movieDetailCache.delete(movieId)
}

if (typeof window !== 'undefined' && typeof window.addEventListener === 'function') {
  const clearDetailCache = () => invalidateMovieDetailCache()
  const invalidateSpecificMovieCache = (event: Event) => {
    const movieId = (event as CustomEvent<{ movieId?: number }>).detail?.movieId
    invalidateMovieDetailCache(typeof movieId === 'number' && Number.isFinite(movieId) ? movieId : undefined)
  }
  window.addEventListener(LMM_DATA_CHANGED_EVENT, clearDetailCache)
  window.addEventListener('lmm:deletion-changed', clearDetailCache)
  window.addEventListener('lmm:cover-display-updated', clearDetailCache)
  window.addEventListener('lmm:user-state-updated', clearDetailCache)
  window.addEventListener('lmm:invalidate-movie-cache', invalidateSpecificMovieCache)
}

export type PlaybackFile = {
  id: number
  path?: string
  fileName: string
  extension?: string
  fileSize: number
  resolutionWidth?: number
  resolutionHeight?: number
  durationSeconds?: number
  primary: boolean
  existsState: string
  partIndex?: number
  edition?: string
  sourceType?: string
}

export function playbackFileTooltip(file: PlaybackFile, isPlaying: boolean, isSuspectDup = false) {
  const durationLabel = file.durationSeconds && file.durationSeconds > 0
    ? `${Math.max(1, Math.round(file.durationSeconds / 60))} 分钟`
    : '未知'
  const resolutionLabel = file.resolutionWidth && file.resolutionHeight
    ? ` · 分辨率：${file.resolutionWidth}×${file.resolutionHeight}`
    : ''
  const visiblePath = file.path ? formatVisiblePath(file.path) : ''
  return <Box sx={{ whiteSpace: 'pre-line', lineHeight: 1.45, maxWidth: 420 }}>
    <Typography variant="caption" sx={{ display: 'block', fontWeight: 700 }}>{file.fileName}</Typography>
    {visiblePath && <Typography variant="caption" sx={{ display: 'block', opacity: .88, overflowWrap: 'anywhere' }}>{visiblePath}</Typography>}
    <Typography variant="caption" sx={{ display: 'block' }}>
      大小：{formatBytes(file.fileSize)} · 时长：{durationLabel}{resolutionLabel}
    </Typography>
    {isSuspectDup && <Typography variant="caption" sx={{ display: 'block', color: 'warning.light', fontWeight: 700 }}>⚠ 与同版本其他文件时长接近，疑似重复副本</Typography>}
    {isPlaying && <Typography variant="caption" sx={{ display: 'block', color: 'success.light', fontWeight: 700 }}>● 当前正在播放此文件</Typography>}
  </Box>
}

export const stripStem = (fileName: string) => fileName.replace(/\.[^.]+$/, '')

export function sliceCodeHeadTail(stem: string, movieCode?: string | null): string | null {
  const head = stem.split('+')[0].trim()
  if (!head || !movieCode?.trim()) return null
  const upper = movieCode.trim().toUpperCase()
  const fc2 = /^FC2-PPV-(\d+)$/i.exec(upper)
  let pattern: string
  if (fc2) {
    pattern = `(?<![A-Z0-9])FC(?:2)?[\\s._-]*(?:PPV[\\s._-]*)?0*${fc2[1]}(?!\\d)`
  } else {
    const segs = upper.match(/[A-Z]+|\d+/g)
    if (!segs || segs.length === 0) return null
    const parts = segs.map((seg, idx) => {
      const esc = seg.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
      return idx === segs.length - 1 && /^\d+$/.test(seg) ? `0*${esc}` : esc
    })
    const boundary = /^\d+$/.test(segs[segs.length - 1]) ? '(?!\\d)' : '(?![A-Z])'
    pattern = `(?<![A-Z0-9])${parts.join('[\\s._-]*')}${boundary}`
  }
  const m = new RegExp(pattern, 'i').exec(head)
  return m ? head.slice(m.index + m[0].length) : null
}

export function hasSiblingLetterPartSet(files: PlaybackFile[], movieCode?: string | null): boolean {
  if (files.length < 2 || !movieCode?.trim()) return false
  let sawA = false
  let sawB = false
  for (const file of files) {
    let rem = sliceCodeHeadTail(stripStem(file.fileName), movieCode)
    if (rem === null) continue
    while (rem.length > 0) {
      const ed = /^[-_.\s]*(?:UC|CU|U)(?=$|[^A-Za-z0-9])/i.exec(rem)
      if (ed) { rem = rem.slice(ed[0].length); continue }
      const letter = /^[-_.]+([A-E])(?=$|[^A-Za-z0-9])/i.exec(rem)
      if (letter) {
        const ch = letter[1].toUpperCase()
        if (ch === 'A') sawA = true
        else if (ch === 'B') sawB = true
        break
      }
      const noise = PART_RESOLUTION_NOISE_RE.exec(rem)
      if (noise) { rem = rem.slice(noise[0].length); continue }
      break
    }
  }
  return sawA && sawB
}

export const PART_RESOLUTION_NOISE_RE = /^[-_.\s]*(?:AI4K|UPSCALE|2160P|1080P|720P|480P|HDR|REMASTER|FHD|UHD|HD|SD|4KS|8K|4K|2K|1K|VR)/i

export const playbackPartNumber = (file: PlaybackFile, movieCode?: string | null, allowLetterParts = false) => {
  if (Number.isFinite(file.partIndex) && (file.partIndex ?? 0) > 0) return file.partIndex as number
  const stem = stripStem(file.fileName)
  let rem = sliceCodeHeadTail(stem, movieCode)
  if (rem !== null) {
    while (rem.length > 0) {
      const uc = /^[-_.\s]*(?:UC|CU|U)(?=$|[^A-Za-z0-9])/i.exec(rem)
      if (uc) { rem = rem.slice(uc[0].length); continue }
      if (allowLetterParts) {
        const letter = /^[-_.]+([A-E])(?=$|[^A-Za-z0-9])/i.exec(rem)
        if (letter) return letter[1].toUpperCase().charCodeAt(0) - 64
      } else {
        const c = /^[-_.\s]*C(?=$|[^A-Za-z0-9])/i.exec(rem)
        if (c) { rem = rem.slice(c[0].length); continue }
      }
      const kw = /^[-_.\s]*(?:part|cd|disc|disk)[-_\s.]*(0?[1-9]|[1-9]\d)(?=$|[^A-Za-z0-9])/i.exec(rem)
      if (kw) return Number(kw[1])
      const num = /^[-_.]+(?!(?:19\d{2}|20\d{2}|480|720|1080|1440|2160)(?=$|[^A-Za-z0-9]))(0?[1-9])(?=$|[^A-Za-z0-9])(?!-\d{1,2}(?:$|[^0-9]))/i.exec(rem)
      if (num) return Number(num[1])
      const noise = PART_RESOLUTION_NOISE_RE.exec(rem)
      if (noise) { rem = rem.slice(noise[0].length); continue }
      break
    }
  }
  const value = /(?:[-_\s](?:part|cd|disc|disk)|[-_\s]?分集)[-_\s]*(0?[1-9]|[1-9]\d)(?:$|\s*\+)/i.exec(stem)?.[1]
  return value ? Number(value) : 0
}

export function playbackEditionKey(file: PlaybackFile) {
  const ed = (file.edition || '').trim()
  if (ed.includes('无码')) return 'uncensored'
  if (ed.includes('AI-破解') || ed.includes('破解')) return 'cracked'
  if (ed.includes('有码')) return 'censored'
  return 'other'
}

export function hasNearDuplicateDurations(files: PlaybackFile[], movieDurationSeconds?: number | null) {
  if (files.every(f => (f.durationSeconds ?? 0) > 0) && (movieDurationSeconds ?? 0) >= 600) {
    const sum = files.reduce((acc, f) => acc + (f.durationSeconds ?? 0), 0)
    if (Math.abs(sum - movieDurationSeconds!) / movieDurationSeconds! <= 0.15) return false
  }
  for (let i = 0; i < files.length; i++) {
    const da = files[i].durationSeconds ?? 0
    if (da < 600) continue
    for (let j = i + 1; j < files.length; j++) {
      const db = files[j].durationSeconds ?? 0
      if (db < 600) continue
      const diff = Math.abs(da - db)
      if (diff <= 15 || diff / Math.max(da, db) <= 0.02) return true
    }
  }
  return false
}

export function buildPlaybackLabelMap(files: PlaybackFile[], movieCode?: string | null, movieDurationSeconds?: number | null) {
  const result = new Map<number, { label: string; isSuspectDup: boolean; partNumber: number }>()
  if (files.length === 0) return result
  const allowLetterParts = hasSiblingLetterPartSet(files, movieCode)
  const groups = new Map<string, PlaybackFile[]>()
  for (const file of files) {
    const key = playbackEditionKey(file)
    const bucket = groups.get(key)
    if (bucket) bucket.push(file)
    else groups.set(key, [file])
  }
  const hasMixed = groups.size >= 2
  for (const [, groupFiles] of groups) {
    const parts = groupFiles.map(file => playbackPartNumber(file, movieCode, allowLetterParts))
    const isNearDup = groupFiles.length > 1 && hasNearDuplicateDurations(groupFiles, movieDurationSeconds)
    const isValidMultiPart = groupFiles.length > 1
      && !isNearDup
      && parts.every(p => p > 0)
      && new Set(parts).size === groupFiles.length
    groupFiles.forEach((file, idx) => {
      const part = parts[idx]
      const edition = file.edition?.trim() || (file.primary ? '原版' : (hasMixed ? '其他版本' : '标准版'))
      const source = file.sourceType === 'RemoteCloud' ? '远程' : file.sourceType === 'RemoteMount' ? '挂载' : ''
      const base = source
        ? (file.primary ? `主 · ${source} · ${edition}` : `${source} · ${edition}`)
        : (file.primary ? `主 · ${edition}` : edition)
      let label = base
      if (isValidMultiPart && part > 0) {
        label = `${base} · 第 ${part} 段`
      } else if (groupFiles.length > 1 && (!file.primary || idx > 0)) {
        label = `${base} · 文件 ${idx + 1}`
      }
      result.set(file.id, { label, isSuspectDup: isNearDup, partNumber: isValidMultiPart ? part : 0 })
    })
  }
  return result
}

export function playbackFileName(file: PlaybackFile) {
  return file.fileName || file.extension || '未命名文件'
}

export function horizontalWheel(event: WheelEvent<HTMLElement>) {
  event.stopPropagation()
  if (Math.abs(event.deltaY) <= Math.abs(event.deltaX)) return
  event.currentTarget.scrollLeft += event.deltaY
}

export const horizontalScrollSx = {
  scrollbarWidth: 'none',
  msOverflowStyle: 'none',
  overscrollBehaviorX: 'contain',
  overscrollBehaviorY: 'none',
  '&::-webkit-scrollbar': { display: 'none' },
}


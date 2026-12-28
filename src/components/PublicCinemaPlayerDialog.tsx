import CloseRoundedIcon from '@mui/icons-material/CloseRounded'
import FastForwardRoundedIcon from '@mui/icons-material/FastForwardRounded'
import FastRewindRoundedIcon from '@mui/icons-material/FastRewindRounded'
import FullscreenExitRoundedIcon from '@mui/icons-material/FullscreenExitRounded'
import FullscreenRoundedIcon from '@mui/icons-material/FullscreenRounded'
import PauseRoundedIcon from '@mui/icons-material/PauseRounded'
import PlayArrowRoundedIcon from '@mui/icons-material/PlayArrowRounded'
import SubtitlesRoundedIcon from '@mui/icons-material/SubtitlesRounded'
import VolumeOffRoundedIcon from '@mui/icons-material/VolumeOffRounded'
import VolumeUpRoundedIcon from '@mui/icons-material/VolumeUpRounded'
import {
  Alert,
  Box,
  ButtonBase,
  Chip,
  CircularProgress,
  Dialog,
  IconButton,
  Stack,
  Typography,
} from '@mui/material'
import { useCallback, useEffect, useMemo, useRef, useState, type MouseEvent as ReactMouseEvent, type PointerEvent as ReactPointerEvent } from 'react'
import { buildDirectStreamUrl, mountArtPlayerCore, type ArtPlayerCoreHandle } from '@/services/artPlayerCore'
import { bridge } from '@/services/bridge'
import type { PublicCinemaPlaybackPrefs, PublicCinemaStreamTicket } from '@/types/media'

type QualityChoice = 'auto' | 'original' | '1080' | '720' | '480'
const PLAYBACK_RATES = [0.5, 0.75, 1, 1.25, 1.5, 2] as const
const PUBLIC_PROGRESS_STORAGE_KEY = 'lmm.publicCinema.progress.v1'
const PUBLIC_VOLUME_STORAGE_KEY = 'lmm.publicCinema.volume.v1'

const DEFAULT_PREFS: PublicCinemaPlaybackPrefs = {
  seekForwardSeconds: 30,
  seekBackwardSeconds: 5,
  defaultMuted: false,
  rememberVolume: true,
  volume: 1,
  playbackRate: 1,
  rememberProgress: true,
  subtitleFontSize: 40,
  defaultMode: 'floating',
}

function appendMaxHeight(hlsUrl: string, maxHeight: number): string {
  try {
    const u = new URL(hlsUrl, typeof window !== 'undefined' ? window.location.href : 'http://localhost')
    u.searchParams.set('maxHeight', String(maxHeight))
    return u.toString()
  } catch {
    const sep = hlsUrl.includes('?') ? '&' : '?'
    return `${hlsUrl}${sep}maxHeight=${maxHeight}`
  }
}

function formatMediaTime(seconds: number): string {
  if (!Number.isFinite(seconds) || seconds < 0) return '00:00'
  const total = Math.floor(seconds)
  const h = Math.floor(total / 3600)
  const m = Math.floor((total % 3600) / 60)
  const s = total % 60
  const pad = (v: number) => String(v).padStart(2, '0')
  return h > 0 ? `${pad(h)}:${pad(m)}:${pad(s)}` : `${pad(m)}:${pad(s)}`
}

function readLocalProgress(movieId: number): number {
  try {
    const raw = window.localStorage.getItem(PUBLIC_PROGRESS_STORAGE_KEY)
    if (!raw) return 0
    const map = JSON.parse(raw) as Record<string, number>
    const val = map[String(movieId)]
    return typeof val === 'number' && Number.isFinite(val) && val > 2 ? val : 0
  } catch { return 0 }
}

function writeLocalProgress(movieId: number, seconds: number, duration: number) {
  try {
    const raw = window.localStorage.getItem(PUBLIC_PROGRESS_STORAGE_KEY)
    const map: Record<string, number> = raw ? (JSON.parse(raw) as Record<string, number>) : {}
    if (!Number.isFinite(seconds) || seconds < 2 || (duration > 30 && duration - seconds < 10)) {
      delete map[String(movieId)]
    } else {
      map[String(movieId)] = Math.floor(seconds)
    }
    const keys = Object.keys(map)
    if (keys.length > 100) {
      keys.slice(0, keys.length - 100).forEach(k => delete map[k])
    }
    window.localStorage.setItem(PUBLIC_PROGRESS_STORAGE_KEY, JSON.stringify(map))
  } catch { /* ignore storage quota */ }
}

function readLocalVolume(): number | null {
  try {
    const raw = window.localStorage.getItem(PUBLIC_VOLUME_STORAGE_KEY)
    if (raw === null) return null
    const val = Number(raw)
    return Number.isFinite(val) && val >= 0 && val <= 100 ? Math.round(val) : null
  } catch { return null }
}

function writeLocalVolume(percent: number) {
  try {
    window.localStorage.setItem(PUBLIC_VOLUME_STORAGE_KEY, String(Math.max(0, Math.min(100, Math.round(percent)))))
  } catch { /* ignore */ }
}

const POPUP_SX = {
  position: 'absolute',
  bottom: 'calc(100% + 8px)',
  right: 0,
  minWidth: 112,
  maxHeight: 240,
  overflowY: 'auto',
  py: 0.6,
  px: 0.5,
  borderRadius: 2,
  bgcolor: 'rgba(15,23,42,0.96)',
  border: '1px solid rgba(255,255,255,0.16)',
  boxShadow: '0 14px 36px rgba(0,0,0,0.55)',
  backdropFilter: 'blur(12px)',
  zIndex: 20,
} as const

export function PublicCinemaPlayerDialog({
  open,
  movieId,
  movieTitle,
  mediaFileId,
  onClose,
}: {
  open: boolean
  movieId: number | null
  movieTitle: string
  mediaFileId?: number
  onClose: () => void
}) {
  const stageRef = useRef<HTMLDivElement | null>(null)
  const containerRef = useRef<HTMLDivElement | null>(null)
  const progressRef = useRef<HTMLDivElement | null>(null)
  const playerHandleRef = useRef<ArtPlayerCoreHandle | null>(null)
  const activeTicketRef = useRef<string | undefined>(undefined)

  const [ticket, setTicket] = useState<PublicCinemaStreamTicket | null>(null)
  const [loading, setLoading] = useState(false)
  const [buffering, setBuffering] = useState(false)
  const [error, setError] = useState('')
  const [quality, setQuality] = useState<QualityChoice>('auto')
  const [subtitleIndex, setSubtitleIndex] = useState<number>(-1)
  const [fallbackToHls, setFallbackToHls] = useState(false)
  const [statusHint, setStatusHint] = useState('')
  const [directSeek, setDirectSeek] = useState<{ start: number; nonce: number }>({ start: 0, nonce: 0 })

  const [paused, setPaused] = useState(false)
  const [currentTime, setCurrentTime] = useState(0)
  const [duration, setDuration] = useState(0)
  const [bufferedPercent, setBufferedPercent] = useState(0)
  const [volume, setVolume] = useState(100)
  const [muted, setMuted] = useState(false)
  const [playbackRate, setPlaybackRate] = useState(1)
  const [isFullscreen, setIsFullscreen] = useState(false)
  const [controlsIdle, setControlsIdle] = useState(false)
  const [scrubbing, setScrubbing] = useState(false)
  const [hoverSeek, setHoverSeek] = useState<{ leftPercent: number; timeLabel: string } | null>(null)
  const [openMenu, setOpenMenu] = useState<'none' | 'quality' | 'speed' | 'subtitle'>('none')
  const [hud, setHud] = useState<{ text: string; percent?: number; visible: boolean }>({ text: '', visible: false })

  const currentTimeRef = useRef(0)
  const durationRef = useRef(0)
  const pausedRef = useRef(false)
  const prefsAppliedRef = useRef(false)
  const initialResumeAppliedRef = useRef(false)
  const lastProgressSaveRef = useRef(0)
  const idleTimerRef = useRef<number | undefined>(undefined)
  const hudTimerRef = useRef<number | undefined>(undefined)
  const clickTimerRef = useRef<number | undefined>(undefined)

  pausedRef.current = paused

  const prefs: PublicCinemaPlaybackPrefs = useMemo(() => {
    const raw = ticket?.playbackPrefs
    if (!raw) return DEFAULT_PREFS
    return {
      seekForwardSeconds: Math.max(1, Math.min(600, raw.seekForwardSeconds || 30)),
      seekBackwardSeconds: Math.max(1, Math.min(600, raw.seekBackwardSeconds || 5)),
      defaultMuted: Boolean(raw.defaultMuted),
      rememberVolume: raw.rememberVolume !== false,
      volume: Number.isFinite(raw.volume) ? Math.max(0, Math.min(1, raw.volume)) : 1,
      playbackRate: Number.isFinite(raw.playbackRate) && raw.playbackRate >= 0.5 && raw.playbackRate <= 2 ? raw.playbackRate : 1,
      rememberProgress: raw.rememberProgress !== false,
      subtitleFontSize: Math.max(16, Math.min(56, Math.round(raw.subtitleFontSize || 40))),
      defaultMode: raw.defaultMode === 'fullscreen' ? 'fullscreen' : 'floating',
    }
  }, [ticket?.playbackPrefs])
  const prefsRef = useRef(prefs)
  prefsRef.current = prefs

  const isDirectStream = Boolean(
    ticket && quality === 'auto' && !fallbackToHls && ticket.playbackMode === 'direct-stream',
  )
  const isDirectStreamRef = useRef(isDirectStream)
  isDirectStreamRef.current = isDirectStream
  const directSeekStartRef = useRef(directSeek.start)
  directSeekStartRef.current = directSeek.start

  const showHud = useCallback((text: string, percent?: number) => {
    setHud({ text, percent, visible: true })
    if (hudTimerRef.current !== undefined) window.clearTimeout(hudTimerRef.current)
    hudTimerRef.current = window.setTimeout(() => {
      setHud(prev => ({ ...prev, visible: false }))
    }, 950)
  }, [])

  const bumpIdle = useCallback(() => {
    setControlsIdle(false)
    if (idleTimerRef.current !== undefined) window.clearTimeout(idleTimerRef.current)
    if (!pausedRef.current) {
      idleTimerRef.current = window.setTimeout(() => setControlsIdle(true), 2600)
    }
  }, [])

  const persistProgressNow = useCallback(() => {
    if (!movieId || !prefsRef.current.rememberProgress) return
    if (currentTimeRef.current > 2) {
      writeLocalProgress(movieId, currentTimeRef.current, durationRef.current)
    }
  }, [movieId])

  const stopActiveSession = useCallback(() => {
    persistProgressNow()
    if (idleTimerRef.current !== undefined) window.clearTimeout(idleTimerRef.current)
    if (hudTimerRef.current !== undefined) window.clearTimeout(hudTimerRef.current)
    if (clickTimerRef.current !== undefined) window.clearTimeout(clickTimerRef.current)
    try {
      playerHandleRef.current?.destroy()
    } catch { /* ignore */ }
    playerHandleRef.current = null
    if (activeTicketRef.current) {
      bridge.publicCinemaStopHls(activeTicketRef.current)
      activeTicketRef.current = undefined
    }
  }, [persistProgressNow])

  useEffect(() => {
    if (!open || !movieId) {
      stopActiveSession()
      setTicket(null)
      setError('')
      setStatusHint('')
      setFallbackToHls(false)
      setQuality('auto')
      setSubtitleIndex(-1)
      setCurrentTime(0)
      setDuration(0)
      setBufferedPercent(0)
      setPaused(false)
      setBuffering(false)
      setOpenMenu('none')
      setDirectSeek({ start: 0, nonce: 0 })
      currentTimeRef.current = 0
      durationRef.current = 0
      prefsAppliedRef.current = false
      initialResumeAppliedRef.current = false
      return
    }
    const controller = new AbortController()
    setLoading(true)
    setError('')
    setStatusHint('')
    setFallbackToHls(false)
    setQuality('auto')
    setOpenMenu('none')
    prefsAppliedRef.current = false
    initialResumeAppliedRef.current = false

    bridge.publicCinemaStreamTicket(movieId, mediaFileId, controller.signal)
      .then(result => {
        if (controller.signal.aborted) return
        activeTicketRef.current = result.token
        const nextPrefs = result.playbackPrefs
        const initialVol = nextPrefs?.rememberVolume !== false
          ? (readLocalVolume() ?? Math.round((nextPrefs?.volume ?? 1) * 100))
          : 100
        setVolume(initialVol)
        setMuted(Boolean(nextPrefs?.defaultMuted))
        setPlaybackRate(nextPrefs?.playbackRate && nextPrefs.playbackRate >= 0.5 && nextPrefs.playbackRate <= 2 ? nextPrefs.playbackRate : 1)
        const savedPos = nextPrefs?.rememberProgress !== false ? readLocalProgress(movieId) : 0
        if (result.playbackMode === 'direct-stream' && savedPos > 2) {
          setDirectSeek({ start: Math.floor(savedPos), nonce: 0 })
          currentTimeRef.current = Math.floor(savedPos)
          setCurrentTime(Math.floor(savedPos))
        } else {
          setDirectSeek({ start: 0, nonce: 0 })
        }
        if (result.durationSeconds > 0) {
          durationRef.current = result.durationSeconds
          setDuration(result.durationSeconds)
        }
        setTicket(result)
        setSubtitleIndex(result.subtitles.length > 0 ? result.subtitles[0].index : -1)
      })
      .catch(reason => {
        if (controller.signal.aborted) return
        setError(reason instanceof Error ? reason.message : '无法加载视频流，请检查媒体文件连接。')
      })
      .finally(() => {
        if (!controller.signal.aborted) setLoading(false)
      })
    return () => {
      controller.abort()
      stopActiveSession()
    }
  }, [open, movieId, mediaFileId, stopActiveSession])

  useEffect(() => {
    const onPageHide = () => stopActiveSession()
    window.addEventListener('pagehide', onPageHide)
    return () => window.removeEventListener('pagehide', onPageHide)
  }, [stopActiveSession])

  useEffect(() => {
    const onFsChange = () => {
      setIsFullscreen(Boolean(document.fullscreenElement))
      setControlsIdle(false)
    }
    document.addEventListener('fullscreenchange', onFsChange)
    return () => document.removeEventListener('fullscreenchange', onFsChange)
  }, [])

  // Mount ArtPlayer core whenever ticket, quality, HLS fallback, or direct-stream seek changes
  useEffect(() => {
    if (!open || !ticket || !containerRef.current) return

    const savedPos = !initialResumeAppliedRef.current && movieId && prefsRef.current.rememberProgress
      ? readLocalProgress(movieId)
      : 0
    const prevTime = (() => {
      if (currentTimeRef.current > 1) return currentTimeRef.current
      return savedPos > 2 ? savedPos : 0
    })()

    try { playerHandleRef.current?.destroy() } catch { /* ignore */ }
    playerHandleRef.current = null

    let src = bridge.resolvePublicCinemaUrl(ticket.url)
    let isHls = false
    if (quality === '1080' && ticket.transcodeHlsUrl) {
      src = bridge.resolvePublicCinemaUrl(appendMaxHeight(ticket.transcodeHlsUrl, 1080))
      isHls = true
      setStatusHint('1080P 转码')
    } else if (quality === '720' && ticket.transcodeHlsUrl) {
      src = bridge.resolvePublicCinemaUrl(appendMaxHeight(ticket.transcodeHlsUrl, 720))
      isHls = true
      setStatusHint('720P 流畅')
    } else if (quality === '480' && ticket.transcodeHlsUrl) {
      src = bridge.resolvePublicCinemaUrl(appendMaxHeight(ticket.transcodeHlsUrl, 480))
      isHls = true
      setStatusHint('480P 省流')
    } else if (quality === 'original') {
      src = bridge.resolvePublicCinemaUrl(ticket.url)
      isHls = false
      setStatusHint('原画直出')
    } else if (!fallbackToHls && ticket.playbackMode === 'direct-stream') {
      src = bridge.resolvePublicCinemaUrl(buildDirectStreamUrl(ticket.url, directSeek.start))
      isHls = false
      setStatusHint('')
    } else if ((fallbackToHls || ticket.hlsUrl) && (ticket.hlsUrl || ticket.transcodeHlsUrl)) {
      src = bridge.resolvePublicCinemaUrl((fallbackToHls ? ticket.transcodeHlsUrl : ticket.hlsUrl) || ticket.transcodeHlsUrl!)
      isHls = true
      setStatusHint(fallbackToHls ? '兼容转码流' : (ticket.repairReason || '自适应转码'))
    } else {
      setStatusHint('')
    }

    setBuffering(true)
    const handle = mountArtPlayerCore({
      container: containerRef.current,
      src,
      isHls,
      startPosition: isHls && prevTime > 1 ? prevTime : undefined,
      showArtControls: false,
      subtitleFontSize: prefsRef.current.subtitleFontSize,
      onReady: (video) => {
        if (!prefsAppliedRef.current) {
          prefsAppliedRef.current = true
          const initialVol = prefsRef.current.rememberVolume
            ? (readLocalVolume() ?? Math.round(prefsRef.current.volume * 100))
            : 100
          video.volume = Math.max(0, Math.min(1, initialVol / 100))
          video.muted = prefsRef.current.defaultMuted
          video.playbackRate = prefsRef.current.playbackRate
          setVolume(initialVol)
          setMuted(video.muted)
          setPlaybackRate(video.playbackRate)
        } else {
          video.volume = Math.max(0, Math.min(1, volume / 100))
          video.muted = muted
          video.playbackRate = playbackRate
        }
        if (!isHls && !isDirectStreamRef.current && prevTime > 1 && Number.isFinite(video.duration) && video.duration > prevTime + 1) {
          try { video.currentTime = prevTime } catch { /* ignore */ }
        }
        initialResumeAppliedRef.current = true
        void video.play().catch(() => undefined)
      },
      onLoadedMetadata: (video) => {
        const videoDur = Number.isFinite(video.duration) && video.duration > 0 ? video.duration : 0
        const ticketDur = ticket.durationSeconds > 0 ? ticket.durationSeconds : 0
        const d = isDirectStreamRef.current
          ? Math.max(ticketDur, videoDur > 0 ? directSeekStartRef.current + videoDur : 0)
          : Math.max(ticketDur, videoDur)
        if (d > 0) {
          durationRef.current = d
          setDuration(d)
        }
      },
      onPlay: () => {
        setPaused(false)
        setBuffering(false)
        bumpIdle()
      },
      onPlaying: () => {
        setPaused(false)
        setBuffering(false)
      },
      onWaiting: () => setBuffering(true),
      onCanPlay: () => setBuffering(false),
      onSeeked: () => setBuffering(false),
      onPause: () => {
        setPaused(true)
        setControlsIdle(false)
        persistProgressNow()
      },
      onTimeUpdate: (video) => {
        const t = (isDirectStreamRef.current ? directSeekStartRef.current : 0) + (Number.isFinite(video.currentTime) ? video.currentTime : 0)
        currentTimeRef.current = t
        setCurrentTime(t)
        if (durationRef.current <= 0 && Number.isFinite(video.duration) && video.duration > 0) {
          durationRef.current = video.duration
          setDuration(video.duration)
        }
        const now = Date.now()
        if (movieId && prefsRef.current.rememberProgress && now - lastProgressSaveRef.current >= 5000) {
          lastProgressSaveRef.current = now
          writeLocalProgress(movieId, t, durationRef.current)
        }
      },
      onProgress: (video) => {
        const effDur = durationRef.current > 0 ? durationRef.current : (Number.isFinite(video.duration) ? video.duration : 0)
        if (effDur > 0 && video.buffered.length > 0) {
          const end = (isDirectStreamRef.current ? directSeekStartRef.current : 0) + video.buffered.end(video.buffered.length - 1)
          setBufferedPercent(Math.max(0, Math.min(100, (end / effDur) * 100)))
        }
      },
      onVolumeChange: (video) => {
        setMuted(video.muted || video.volume === 0)
        setVolume(Math.round(video.volume * 100))
      },
      onEnded: () => {
        setPaused(true)
        setControlsIdle(false)
        if (movieId) writeLocalProgress(movieId, 0, durationRef.current)
      },
      onError: () => {
        setBuffering(false)
        if (!isHls && !fallbackToHls && ticket.transcodeHlsUrl) {
          setFallbackToHls(true)
        } else {
          setError('视频播放失败，请尝试切换画质档位或检查文件状态。')
        }
      },
      onFatalError: (msg) => {
        setBuffering(false)
        setError(msg || '转码播放出现异常，请稍后重试。')
      },
    })

    playerHandleRef.current = handle
    return () => {
      try { handle.destroy() } catch { /* ignore */ }
      if (playerHandleRef.current === handle) playerHandleRef.current = null
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open, ticket, quality, fallbackToHls, directSeek])

  // Sync external WebVTT subtitle track on the active <video> element
  useEffect(() => {
    const video = playerHandleRef.current?.video
    if (!video || !ticket) return
    const existingTracks = Array.from(video.querySelectorAll('track[data-lmm-public-sub="1"]'))
    existingTracks.forEach(node => node.remove())
    for (let i = 0; i < video.textTracks.length; i++) {
      video.textTracks[i].mode = 'disabled'
    }
    if (subtitleIndex < 0) return
    const matched = ticket.subtitles.find(item => item.index === subtitleIndex)
    if (!matched) return
    const trackEl = document.createElement('track')
    trackEl.kind = 'subtitles'
    trackEl.label = matched.label
    trackEl.srclang = matched.language || 'zh'
    trackEl.src = bridge.resolvePublicCinemaUrl(matched.url)
    trackEl.default = true
    trackEl.setAttribute('data-lmm-public-sub', '1')
    video.appendChild(trackEl)
    window.setTimeout(() => {
      try {
        for (let i = 0; i < video.textTracks.length; i++) {
          video.textTracks[i].mode = video.textTracks[i].label === matched.label ? 'showing' : 'disabled'
        }
      } catch { /* ignore */ }
    }, 80)
  }, [ticket, subtitleIndex, quality, fallbackToHls, directSeek])

  const togglePlay = useCallback(() => {
    const video = playerHandleRef.current?.video
    if (!video) return
    if (video.paused) {
      void video.play().catch(() => undefined)
      showHud('播放')
    } else {
      video.pause()
      showHud('暂停')
    }
    bumpIdle()
  }, [bumpIdle, showHud])

  const seekToTime = useCallback((targetSeconds: number, hudPrefix?: string) => {
    const video = playerHandleRef.current?.video
    if (!video) return
    const effDur = durationRef.current > 0
      ? durationRef.current
      : (Number.isFinite(video.duration) && video.duration > 0 ? video.duration : Infinity)
    const nextTime = Math.max(0, Math.min(effDur, targetSeconds))
    if (isDirectStreamRef.current) {
      const offsetInStream = nextTime - directSeekStartRef.current
      let bufferedHit = false
      if (offsetInStream >= 0) {
        for (let i = 0; i < video.buffered.length; i += 1) {
          if (offsetInStream >= video.buffered.start(i) && offsetInStream <= video.buffered.end(i)) {
            bufferedHit = true
            break
          }
        }
      }
      if (bufferedHit) {
        video.currentTime = offsetInStream
      } else {
        const startSec = Math.max(0, Math.floor(nextTime))
        setBuffering(true)
        setDirectSeek(prev => ({ start: startSec, nonce: prev.nonce + 1 }))
      }
    } else {
      try { video.currentTime = nextTime } catch { /* ignore */ }
    }
    currentTimeRef.current = nextTime
    setCurrentTime(nextTime)
    if (hudPrefix) {
      showHud(`${hudPrefix} · ${formatMediaTime(nextTime)}`)
    }
    bumpIdle()
  }, [bumpIdle, showHud])

  const seekBySeconds = useCallback((deltaSeconds: number) => {
    const video = playerHandleRef.current?.video
    if (!video) return
    const base = isDirectStreamRef.current
      ? directSeekStartRef.current + (Number.isFinite(video.currentTime) ? video.currentTime : 0)
      : (Number.isFinite(video.currentTime) ? video.currentTime : currentTimeRef.current)
    const label = deltaSeconds >= 0 ? `快进 +${deltaSeconds}s` : `快退 ${deltaSeconds}s`
    seekToTime(base + deltaSeconds, label)
  }, [seekToTime])

  const setVolumePercent = useCallback((nextPercent: number, withHud = false) => {
    const clamped = Math.max(0, Math.min(100, Math.round(nextPercent)))
    const video = playerHandleRef.current?.video
    if (video) {
      video.volume = clamped / 100
      if (clamped > 0 && video.muted) video.muted = false
    }
    setVolume(clamped)
    setMuted(clamped === 0)
    if (prefsRef.current.rememberVolume) writeLocalVolume(clamped)
    if (withHud) showHud(`音量 ${clamped}%`, clamped)
    bumpIdle()
  }, [bumpIdle, showHud])

  const toggleMute = useCallback(() => {
    const video = playerHandleRef.current?.video
    if (!video) return
    const nextMuted = !video.muted
    video.muted = nextMuted
    if (!nextMuted && video.volume === 0) {
      video.volume = 0.6
      setVolume(60)
    }
    setMuted(nextMuted)
    showHud(nextMuted ? '已静音' : `音量 ${Math.round(video.volume * 100)}%`)
    bumpIdle()
  }, [bumpIdle, showHud])

  const applyPlaybackRate = useCallback((rate: number) => {
    const video = playerHandleRef.current?.video
    if (video) video.playbackRate = rate
    setPlaybackRate(rate)
    setOpenMenu('none')
    showHud(`倍速 ${rate}x`)
    bumpIdle()
  }, [bumpIdle, showHud])

  const stepPlaybackRate = useCallback((direction: 1 | -1) => {
    const idx = PLAYBACK_RATES.findIndex(r => Math.abs(r - playbackRate) < 0.01)
    const cur = idx >= 0 ? idx : 2
    const next = PLAYBACK_RATES[Math.max(0, Math.min(PLAYBACK_RATES.length - 1, cur + direction))]
    if (next !== playbackRate) applyPlaybackRate(next)
  }, [applyPlaybackRate, playbackRate])

  const toggleFullscreen = useCallback(() => {
    const host = stageRef.current
    if (!host) return
    if (document.fullscreenElement) {
      void document.exitFullscreen().catch(() => undefined)
    } else if (host.requestFullscreen) {
      void host.requestFullscreen().catch(() => undefined)
    }
    bumpIdle()
  }, [bumpIdle])

  const closePlayer = useCallback(() => {
    if (document.fullscreenElement) {
      void document.exitFullscreen().catch(() => undefined)
    }
    stopActiveSession()
    onClose()
  }, [onClose, stopActiveSession])

  // Keyboard shortcuts matching FloatingCinemaPlayer (capture phase, works in windowed & fullscreen)
  useEffect(() => {
    if (!open) return
    const onKey = (event: KeyboardEvent) => {
      if (event.defaultPrevented || event.altKey || event.ctrlKey || event.metaKey) return
      const target = event.target
      if (target instanceof HTMLElement && (target.isContentEditable || /^(input|textarea|select)$/.test(target.tagName.toLowerCase()))) {
        if (!(target instanceof HTMLInputElement && target.type === 'range')) return
      }
      let handled = true
      switch (event.key) {
        case 'Escape':
          if (openMenu !== 'none') {
            setOpenMenu('none')
          } else if (document.fullscreenElement) {
            void document.exitFullscreen().catch(() => undefined)
          } else {
            closePlayer()
          }
          break
        case ' ':
        case 'k':
        case 'K':
          togglePlay()
          break
        case 'ArrowLeft':
          seekBySeconds(-prefsRef.current.seekBackwardSeconds)
          break
        case 'ArrowRight':
          seekBySeconds(prefsRef.current.seekForwardSeconds)
          break
        case 'ArrowUp':
          setVolumePercent((playerHandleRef.current?.video ? Math.round(playerHandleRef.current.video.volume * 100) : volume) + 5, true)
          break
        case 'ArrowDown':
          setVolumePercent((playerHandleRef.current?.video ? Math.round(playerHandleRef.current.video.volume * 100) : volume) - 5, true)
          break
        case 'm':
        case 'M':
          toggleMute()
          break
        case 'f':
        case 'F':
          toggleFullscreen()
          break
        case '[':
          stepPlaybackRate(-1)
          break
        case ']':
          stepPlaybackRate(1)
          break
        default:
          handled = false
      }
      if (handled) {
        event.preventDefault()
        event.stopImmediatePropagation()
      }
    }
    window.addEventListener('keydown', onKey, true)
    return () => window.removeEventListener('keydown', onKey, true)
  }, [open, openMenu, closePlayer, togglePlay, seekBySeconds, setVolumePercent, toggleMute, toggleFullscreen, stepPlaybackRate, volume])

  const handleStageClick = (event: ReactMouseEvent<HTMLDivElement>) => {
    const el = event.target as HTMLElement
    if (el.closest('[data-player-ui="true"]')) return
    if (openMenu !== 'none') {
      setOpenMenu('none')
      return
    }
    if (clickTimerRef.current !== undefined) window.clearTimeout(clickTimerRef.current)
    clickTimerRef.current = window.setTimeout(() => {
      clickTimerRef.current = undefined
      togglePlay()
    }, 210)
  }

  const handleStageDoubleClick = (event: ReactMouseEvent<HTMLDivElement>) => {
    const el = event.target as HTMLElement
    if (el.closest('[data-player-ui="true"]')) return
    if (clickTimerRef.current !== undefined) {
      window.clearTimeout(clickTimerRef.current)
      clickTimerRef.current = undefined
    }
    toggleFullscreen()
  }

  const seekByClientX = (clientX: number, commit: boolean) => {
    const bar = progressRef.current
    const effDur = durationRef.current
    if (!bar || effDur <= 0) return
    const rect = bar.getBoundingClientRect()
    const ratio = Math.max(0, Math.min(1, (clientX - rect.left) / Math.max(1, rect.width)))
    const nextTime = ratio * effDur
    setHoverSeek({ leftPercent: ratio * 100, timeLabel: formatMediaTime(nextTime) })
    if (commit) {
      seekToTime(nextTime)
    } else {
      currentTimeRef.current = nextTime
      setCurrentTime(nextTime)
    }
  }

  const handleProgressPointerDown = (event: ReactPointerEvent<HTMLDivElement>) => {
    event.stopPropagation()
    event.currentTarget.setPointerCapture(event.pointerId)
    setScrubbing(true)
    seekByClientX(event.clientX, !isDirectStreamRef.current)
  }

  const handleProgressPointerMove = (event: ReactPointerEvent<HTMLDivElement>) => {
    const bar = progressRef.current
    const effDur = durationRef.current
    if (!bar || effDur <= 0) return
    const rect = bar.getBoundingClientRect()
    const ratio = Math.max(0, Math.min(1, (event.clientX - rect.left) / Math.max(1, rect.width)))
    setHoverSeek({ leftPercent: ratio * 100, timeLabel: formatMediaTime(ratio * effDur) })
    if (scrubbing) seekByClientX(event.clientX, !isDirectStreamRef.current)
  }

  const handleProgressPointerUp = (event: ReactPointerEvent<HTMLDivElement>) => {
    if (!scrubbing) return
    event.stopPropagation()
    setScrubbing(false)
    seekByClientX(event.clientX, true)
  }

  const canSwitchQuality = Boolean(ticket?.transcodeHlsUrl && !ticket.isRemoteCloud)
  const videoHeight = ticket?.videoHeight ?? 0
  const qualityOptions: Array<{ value: QualityChoice; label: string; shortLabel: string }> = [
    { value: 'auto', label: '自动画质', shortLabel: '自动' },
    { value: 'original', label: videoHeight >= 2000 ? '原画 · 4K' : videoHeight > 0 ? `原画 · ${videoHeight}p` : '原画直出', shortLabel: '原画' },
    ...((videoHeight === 0 || videoHeight > 1080) ? [{ value: '1080' as const, label: '1080p 超清', shortLabel: '1080p' }] : []),
    ...((videoHeight === 0 || videoHeight > 720) ? [{ value: '720' as const, label: '720p 流畅', shortLabel: '720p' }] : []),
    ...((videoHeight === 0 || videoHeight > 480) ? [{ value: '480' as const, label: '480p 省流', shortLabel: '480p' }] : []),
  ]
  const currentQualityLabel = qualityOptions.find(o => o.value === quality)?.shortLabel ?? '自动'
  const playedPercent = duration > 0 ? Math.max(0, Math.min(100, (currentTime / duration) * 100)) : 0
  const showChrome = !controlsIdle || paused || scrubbing || openMenu !== 'none' || Boolean(error)

  return (
    <Dialog
      open={open}
      onClose={closePlayer}
      maxWidth="lg"
      fullWidth
      slotProps={{
        paper: {
          sx: {
            bgcolor: '#000',
            color: '#f8fafc',
            borderRadius: 2.5,
            overflow: 'hidden',
            border: '1px solid rgba(255,255,255,0.12)',
          },
        },
      }}
    >
      {/* Unified Fullscreen-Capable Cinema Stage */}
      <Box
        ref={stageRef}
        onMouseMove={bumpIdle}
        onClick={handleStageClick}
        onDoubleClick={handleStageDoubleClick}
        sx={{
          position: 'relative',
          width: '100%',
          aspectRatio: isFullscreen ? 'auto' : '16 / 9',
          height: isFullscreen ? '100vh' : 'auto',
          bgcolor: '#000',
          userSelect: 'none',
          cursor: showChrome ? 'default' : 'none',
          overflow: 'hidden',
        }}
      >
        <Box
          ref={containerRef}
          data-player-engine="artplayer"
          sx={{
            width: '100%',
            height: '100%',
            bgcolor: '#000',
            position: 'relative',
            zIndex: 1,
            isolation: 'isolate',
            '& .art-video-player': {
              width: '100% !important',
              height: '100% !important',
              background: '#000 !important',
              zIndex: '0 !important',
              pointerEvents: 'none',
            },
            '& .art-video': {
              width: '100% !important',
              height: '100% !important',
              objectFit: 'contain',
              background: '#000',
              zIndex: '0 !important',
              pointerEvents: 'none',
            },
            '& .art-bottom, & .art-mask, & .art-loading, & .art-notice, & .art-state, & .art-info, & .art-contextmenus, & .art-layers': {
              display: 'none !important',
            },
          }}
        />

        {/* Top Bar (auto-hides with controls, stays available in fullscreen) */}
        <Box
          data-player-ui="true"
          sx={{
            position: 'absolute',
            top: 0,
            left: 0,
            right: 0,
            px: 2,
            py: 1.25,
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'space-between',
            gap: 1.5,
            background: 'linear-gradient(180deg, rgba(0,0,0,0.78) 0%, rgba(0,0,0,0) 100%)',
            opacity: showChrome ? 1 : 0,
            pointerEvents: showChrome ? 'auto' : 'none',
            transition: 'opacity 180ms ease',
            zIndex: 10,
          }}
        >
          <Stack direction="row" spacing={1} sx={{ alignItems: 'center', minWidth: 0, flex: 1 }}>
            <Typography variant="subtitle1" noWrap sx={{ fontWeight: 750, color: '#fff', textShadow: '0 1px 4px rgba(0,0,0,0.7)' }}>
              {movieTitle}
            </Typography>
            {statusHint && (
              <Chip
                size="small"
                label={statusHint}
                sx={{ height: 22, fontSize: '0.72rem', bgcolor: 'rgba(56,189,248,0.2)', color: '#e0f2fe', backdropFilter: 'blur(6px)' }}
              />
            )}
          </Stack>
          <IconButton
            size="small"
            aria-label="关闭播放器"
            onClick={closePlayer}
            sx={{ color: '#fff', bgcolor: 'rgba(0,0,0,0.35)', '&:hover': { bgcolor: 'rgba(255,255,255,0.18)' } }}
          >
            <CloseRoundedIcon fontSize="small"/>
          </IconButton>
        </Box>

        {/* Loading / Buffering Overlay */}
        {(loading || buffering) && !error && (
          <Stack
            spacing={1}
            sx={{
              position: 'absolute',
              inset: 0,
              alignItems: 'center',
              justifyContent: 'center',
              bgcolor: loading ? 'rgba(0,0,0,0.68)' : 'transparent',
              pointerEvents: 'none',
              zIndex: 6,
            }}
          >
            <CircularProgress size={34} sx={{ color: '#38bdf8' }}/>
            {loading && <Typography variant="caption" sx={{ color: 'rgba(255,255,255,0.85)' }}>正在准备视频流…</Typography>}
          </Stack>
        )}

        {/* Centered Feedback HUD */}
        {hud.visible && (
          <Box
            sx={{
              position: 'absolute',
              top: '50%',
              left: '50%',
              transform: 'translate(-50%, -50%)',
              px: 2.25,
              py: 1.1,
              borderRadius: 2.5,
              bgcolor: 'rgba(15,23,42,0.84)',
              border: '1px solid rgba(255,255,255,0.15)',
              backdropFilter: 'blur(10px)',
              color: '#fff',
              pointerEvents: 'none',
              zIndex: 12,
              minWidth: 112,
              textAlign: 'center',
            }}
          >
            <Typography variant="body2" sx={{ fontWeight: 700, whiteSpace: 'nowrap', fontVariantNumeric: 'tabular-nums' }}>
              {hud.text}
            </Typography>
            {typeof hud.percent === 'number' && (
              <Box sx={{ mt: 0.75, height: 4, borderRadius: 99, bgcolor: 'rgba(255,255,255,0.2)', overflow: 'hidden' }}>
                <Box sx={{ width: `${hud.percent}%`, height: '100%', bgcolor: '#38bdf8', borderRadius: 99 }}/>
              </Box>
            )}
          </Box>
        )}

        {/* Error Banner */}
        {error && (
          <Box data-player-ui="true" sx={{ position: 'absolute', left: 16, right: 16, bottom: 76, zIndex: 15 }}>
            <Alert severity="error" variant="filled">{error}</Alert>
          </Box>
        )}

        {/* Bottom Cinema Control Bar (matches FloatingCinemaPlayer shortcuts & prefs) */}
        <Box
          data-player-ui="true"
          sx={{
            position: 'absolute',
            left: 0,
            right: 0,
            bottom: 0,
            px: { xs: 1.25, sm: 2 },
            pt: 3.5,
            pb: { xs: 1, sm: 1.25 },
            background: 'linear-gradient(0deg, rgba(0,0,0,0.86) 0%, rgba(0,0,0,0.45) 62%, rgba(0,0,0,0) 100%)',
            opacity: showChrome ? 1 : 0,
            pointerEvents: showChrome ? 'auto' : 'none',
            transition: 'opacity 180ms ease',
            zIndex: 10,
          }}
        >
          {/* Scrubber Progress Bar */}
          <Box
            ref={progressRef}
            onPointerDown={handleProgressPointerDown}
            onPointerMove={handleProgressPointerMove}
            onPointerUp={handleProgressPointerUp}
            onPointerLeave={() => { if (!scrubbing) setHoverSeek(null) }}
            sx={{
              position: 'relative',
              height: 18,
              display: 'flex',
              alignItems: 'center',
              cursor: 'pointer',
              mb: 0.4,
              '&:hover .lmm-pub-track': { height: 6 },
              '&:hover .lmm-pub-thumb': { transform: 'translate(-50%, -50%) scale(1)' },
            }}
          >
            {hoverSeek && (
              <Box
                sx={{
                  position: 'absolute',
                  bottom: 20,
                  left: `${Math.max(4, Math.min(96, hoverSeek.leftPercent))}%`,
                  transform: 'translateX(-50%)',
                  px: 0.9,
                  py: 0.25,
                  borderRadius: 1.25,
                  bgcolor: 'rgba(15,23,42,0.94)',
                  border: '1px solid rgba(255,255,255,0.16)',
                  color: '#fff',
                  fontSize: '0.72rem',
                  fontWeight: 700,
                  fontVariantNumeric: 'tabular-nums',
                  pointerEvents: 'none',
                  whiteSpace: 'nowrap',
                }}
              >
                {hoverSeek.timeLabel}
              </Box>
            )}
            <Box
              className="lmm-pub-track"
              sx={{
                position: 'relative',
                width: '100%',
                height: scrubbing ? 6 : 4,
                borderRadius: 99,
                bgcolor: 'rgba(255,255,255,0.24)',
                transition: 'height 120ms ease',
              }}
            >
              <Box
                sx={{
                  position: 'absolute',
                  inset: 0,
                  width: `${bufferedPercent}%`,
                  borderRadius: 99,
                  bgcolor: 'rgba(255,255,255,0.38)',
                }}
              />
              <Box
                sx={{
                  position: 'absolute',
                  inset: 0,
                  width: `${playedPercent}%`,
                  borderRadius: 99,
                  bgcolor: '#38bdf8',
                }}
              />
              <Box
                className="lmm-pub-thumb"
                sx={{
                  position: 'absolute',
                  top: '50%',
                  left: `${playedPercent}%`,
                  width: 13,
                  height: 13,
                  borderRadius: '50%',
                  bgcolor: '#fff',
                  boxShadow: '0 0 8px rgba(56,189,248,0.85)',
                  transform: scrubbing ? 'translate(-50%, -50%) scale(1)' : 'translate(-50%, -50%) scale(0)',
                  transition: 'transform 120ms ease',
                }}
              />
            </Box>
          </Box>

          {/* Controls Row */}
          <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap', rowGap: 0.5 }}>
            {/* Left: Play/Pause, Seek Back/Forward, Volume, Time */}
            <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center' }}>
              <IconButton size="small" aria-label={paused ? '播放' : '暂停'} onClick={togglePlay} sx={{ color: '#fff' }}>
                {paused ? <PlayArrowRoundedIcon/> : <PauseRoundedIcon/>}
              </IconButton>
              <ButtonBase
                aria-label={`快退 ${prefs.seekBackwardSeconds} 秒`}
                title={`快退 ${prefs.seekBackwardSeconds} 秒 (←)`}
                onClick={() => seekBySeconds(-prefs.seekBackwardSeconds)}
                sx={{
                  px: 0.75,
                  py: 0.35,
                  borderRadius: 1.5,
                  color: 'rgba(255,255,255,0.9)',
                  fontSize: '0.74rem',
                  fontWeight: 700,
                  gap: 0.25,
                  '&:hover': { bgcolor: 'rgba(255,255,255,0.14)' },
                }}
              >
                <FastRewindRoundedIcon sx={{ fontSize: 16 }}/>
                <span>-{prefs.seekBackwardSeconds}s</span>
              </ButtonBase>
              <ButtonBase
                aria-label={`快进 ${prefs.seekForwardSeconds} 秒`}
                title={`快进 ${prefs.seekForwardSeconds} 秒 (→)`}
                onClick={() => seekBySeconds(prefs.seekForwardSeconds)}
                sx={{
                  px: 0.75,
                  py: 0.35,
                  borderRadius: 1.5,
                  color: 'rgba(255,255,255,0.9)',
                  fontSize: '0.74rem',
                  fontWeight: 700,
                  gap: 0.25,
                  '&:hover': { bgcolor: 'rgba(255,255,255,0.14)' },
                }}
              >
                <span>+{prefs.seekForwardSeconds}s</span>
                <FastForwardRoundedIcon sx={{ fontSize: 16 }}/>
              </ButtonBase>

              <IconButton size="small" aria-label={muted ? '取消静音' : '静音'} title="静音切换 (M)" onClick={toggleMute} sx={{ color: '#fff' }}>
                {muted || volume === 0 ? <VolumeOffRoundedIcon fontSize="small"/> : <VolumeUpRoundedIcon fontSize="small"/>}
              </IconButton>
              <Box sx={{ display: { xs: 'none', sm: 'flex' }, alignItems: 'center', width: 72, mr: 0.75 }}>
                <input
                  type="range"
                  min={0}
                  max={100}
                  value={muted ? 0 : volume}
                  aria-label="音量"
                  onChange={e => setVolumePercent(Number(e.target.value), false)}
                  style={{ width: '100%', accentColor: '#38bdf8', cursor: 'pointer', height: 4 }}
                />
              </Box>

              <Typography variant="caption" sx={{ color: 'rgba(255,255,255,0.92)', fontWeight: 600, fontVariantNumeric: 'tabular-nums', whiteSpace: 'nowrap', px: 0.5 }}>
                {formatMediaTime(currentTime)} / {formatMediaTime(duration)}
              </Typography>
            </Stack>

            {/* Right: Quality, Speed, Subtitles, Fullscreen */}
            <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center' }}>
              {canSwitchQuality && (
                <Box sx={{ position: 'relative' }}>
                  <ButtonBase
                    onClick={() => setOpenMenu(m => m === 'quality' ? 'none' : 'quality')}
                    sx={{
                      px: 1,
                      py: 0.45,
                      borderRadius: 1.5,
                      color: '#fff',
                      fontSize: '0.76rem',
                      fontWeight: 700,
                      '&:hover': { bgcolor: 'rgba(255,255,255,0.14)' },
                    }}
                  >
                    {currentQualityLabel}
                  </ButtonBase>
                  {openMenu === 'quality' && (
                    <Stack spacing={0.25} sx={POPUP_SX}>
                      {qualityOptions.map(opt => (
                        <ButtonBase
                          key={opt.value}
                          onClick={() => {
                            setError('')
                            setQuality(opt.value)
                            setOpenMenu('none')
                            showHud(`画质 · ${opt.label}`)
                          }}
                          sx={{
                            justifyContent: 'flex-start',
                            px: 1.25,
                            py: 0.65,
                            borderRadius: 1.25,
                            fontSize: '0.78rem',
                            fontWeight: quality === opt.value ? 750 : 500,
                            color: quality === opt.value ? '#38bdf8' : '#f1f5f9',
                            bgcolor: quality === opt.value ? 'rgba(56,189,248,0.15)' : 'transparent',
                            whiteSpace: 'nowrap',
                            '&:hover': { bgcolor: 'rgba(255,255,255,0.1)' },
                          }}
                        >
                          {opt.label}
                        </ButtonBase>
                      ))}
                    </Stack>
                  )}
                </Box>
              )}

              {/* Speed Menu */}
              <Box sx={{ position: 'relative' }}>
                <ButtonBase
                  title="播放倍速 ([ / ])"
                  onClick={() => setOpenMenu(m => m === 'speed' ? 'none' : 'speed')}
                  sx={{
                    px: 1,
                    py: 0.45,
                    borderRadius: 1.5,
                    color: '#fff',
                    fontSize: '0.76rem',
                    fontWeight: 700,
                    fontVariantNumeric: 'tabular-nums',
                    '&:hover': { bgcolor: 'rgba(255,255,255,0.14)' },
                  }}
                >
                  {playbackRate}x
                </ButtonBase>
                {openMenu === 'speed' && (
                  <Stack spacing={0.25} sx={{ ...POPUP_SX, minWidth: 84 }}>
                    {PLAYBACK_RATES.map(rate => (
                      <ButtonBase
                        key={rate}
                        onClick={() => applyPlaybackRate(rate)}
                        sx={{
                          justifyContent: 'center',
                          px: 1.25,
                          py: 0.55,
                          borderRadius: 1.25,
                          fontSize: '0.78rem',
                          fontWeight: Math.abs(playbackRate - rate) < 0.01 ? 750 : 500,
                          color: Math.abs(playbackRate - rate) < 0.01 ? '#38bdf8' : '#f1f5f9',
                          bgcolor: Math.abs(playbackRate - rate) < 0.01 ? 'rgba(56,189,248,0.15)' : 'transparent',
                          '&:hover': { bgcolor: 'rgba(255,255,255,0.1)' },
                        }}
                      >
                        {rate}x
                      </ButtonBase>
                    ))}
                  </Stack>
                )}
              </Box>

              {/* Subtitles Menu */}
              {ticket && ticket.subtitles.length > 0 && (
                <Box sx={{ position: 'relative' }}>
                  <ButtonBase
                    title="外挂字幕"
                    onClick={() => setOpenMenu(m => m === 'subtitle' ? 'none' : 'subtitle')}
                    sx={{
                      px: 0.9,
                      py: 0.45,
                      borderRadius: 1.5,
                      color: subtitleIndex >= 0 ? '#38bdf8' : 'rgba(255,255,255,0.85)',
                      fontSize: '0.76rem',
                      fontWeight: 700,
                      gap: 0.4,
                      '&:hover': { bgcolor: 'rgba(255,255,255,0.14)' },
                    }}
                  >
                    <SubtitlesRoundedIcon sx={{ fontSize: 17 }}/>
                    <span>字幕</span>
                  </ButtonBase>
                  {openMenu === 'subtitle' && (
                    <Stack spacing={0.25} sx={{ ...POPUP_SX, minWidth: 140, maxWidth: 240 }}>
                      <ButtonBase
                        onClick={() => { setSubtitleIndex(-1); setOpenMenu('none'); showHud('已关闭字幕') }}
                        sx={{
                          justifyContent: 'flex-start',
                          px: 1.25,
                          py: 0.65,
                          borderRadius: 1.25,
                          fontSize: '0.78rem',
                          fontWeight: subtitleIndex === -1 ? 750 : 500,
                          color: subtitleIndex === -1 ? '#38bdf8' : '#f1f5f9',
                          bgcolor: subtitleIndex === -1 ? 'rgba(56,189,248,0.15)' : 'transparent',
                          '&:hover': { bgcolor: 'rgba(255,255,255,0.1)' },
                        }}
                      >
                        关闭字幕
                      </ButtonBase>
                      {ticket.subtitles.map(sub => (
                        <ButtonBase
                          key={sub.index}
                          onClick={() => {
                            setSubtitleIndex(sub.index)
                            setOpenMenu('none')
                            showHud(`字幕 · ${sub.label || `#${sub.index + 1}`}`)
                          }}
                          sx={{
                            justifyContent: 'flex-start',
                            px: 1.25,
                            py: 0.65,
                            borderRadius: 1.25,
                            fontSize: '0.78rem',
                            fontWeight: subtitleIndex === sub.index ? 750 : 500,
                            color: subtitleIndex === sub.index ? '#38bdf8' : '#f1f5f9',
                            bgcolor: subtitleIndex === sub.index ? 'rgba(56,189,248,0.15)' : 'transparent',
                            textAlign: 'left',
                            '&:hover': { bgcolor: 'rgba(255,255,255,0.1)' },
                          }}
                        >
                          <Typography variant="inherit" noWrap>{sub.label || `字幕 #${sub.index + 1}`}</Typography>
                        </ButtonBase>
                      ))}
                    </Stack>
                  )}
                </Box>
              )}

              <IconButton size="small" aria-label={isFullscreen ? '退出全屏' : '全屏'} title="全屏切换 (F)" onClick={toggleFullscreen} sx={{ color: '#fff' }}>
                {isFullscreen ? <FullscreenExitRoundedIcon fontSize="small"/> : <FullscreenRoundedIcon fontSize="small"/>}
              </IconButton>
            </Stack>
          </Stack>
        </Box>
      </Box>
    </Dialog>
  )
}

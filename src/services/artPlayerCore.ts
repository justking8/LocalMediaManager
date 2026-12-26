import Artplayer from 'artplayer'
import { attachMediaSource } from '@/services/hlsPlayer'

Artplayer.LOG_VERSION = false
Artplayer.CONTEXTMENU = false
Artplayer.DBCLICK_FULLSCREEN = false
Artplayer.MOBILE_CLICK_PLAY = false
Artplayer.MOBILE_DBCLICK_PLAY = false
Artplayer.REMOVE_SRC_WHEN_DESTROY = true

export interface ArtPlayerHighlightItem {
  time: number
  text: string
}

export interface ArtPlayerCoreCallbacks {
  onReady?: (video: HTMLVideoElement, art: Artplayer) => void
  onFatalError?: (message: string) => void
  onPlay?: (video: HTMLVideoElement) => void
  onPlaying?: (video: HTMLVideoElement) => void
  onWaiting?: (video: HTMLVideoElement) => void
  onSeeked?: (video: HTMLVideoElement) => void
  onLoadedData?: (video: HTMLVideoElement) => void
  onCanPlay?: (video: HTMLVideoElement) => void
  onPause?: (video: HTMLVideoElement) => void
  onVolumeChange?: (video: HTMLVideoElement) => void
  onLoadedMetadata?: (video: HTMLVideoElement) => void
  onTimeUpdate?: (video: HTMLVideoElement) => void
  onProgress?: (video: HTMLVideoElement) => void
  onError?: (video: HTMLVideoElement) => void
  onEnded?: (video: HTMLVideoElement) => void
}

export interface ArtPlayerCoreOptions extends ArtPlayerCoreCallbacks {
  container: HTMLDivElement
  src: string
  isHls: boolean
  startPosition?: number
  subtitleFontSize?: number
  showArtControls?: boolean
  highlights?: ArtPlayerHighlightItem[]
  className?: string
  preload?: 'auto' | 'metadata' | 'none'
}

export interface ArtPlayerCoreHandle {
  art: Artplayer
  video: HTMLVideoElement
  setHighlights: (items: ArtPlayerHighlightItem[]) => void
  setSubtitleFontSize: (px: number) => void
  destroy: () => void
}

export function buildDirectStreamUrl(baseUrl: string, startSeconds: number): string {
  const floored = Number.isFinite(startSeconds) && startSeconds > 0.5 ? Math.floor(startSeconds) : 0
  try {
    const parsed = new URL(baseUrl, typeof window !== 'undefined' ? window.location.href : 'http://localhost')
    parsed.searchParams.set('directStream', '1')
    parsed.searchParams.delete('compat')
    if (floored > 0) parsed.searchParams.set('start', String(floored))
    else parsed.searchParams.delete('start')
    return parsed.toString()
  } catch {
    const sep = baseUrl.includes('?') ? '&' : '?'
    return floored > 0
      ? `${baseUrl}${sep}directStream=1&start=${floored}`
      : `${baseUrl}${sep}directStream=1`
  }
}

export function mountArtPlayerCore(options: ArtPlayerCoreOptions): ArtPlayerCoreHandle {
  const {
    container,
    src,
    isHls,
    startPosition,
    subtitleFontSize = 40,
    showArtControls = false,
    highlights = [],
    className = 'lmm-cinema-video',
    preload = 'auto',
  } = options

  let detachMedia: (() => void) | null = null
  let destroyed = false

  const art = new Artplayer({
    container,
    url: src,
    type: isHls ? 'm3u8' : '',
    autoplay: true,
    playsInline: true,
    hotkey: false,
    mutex: true,
    backdrop: false,
    gesture: showArtControls,
    setting: showArtControls,
    playbackRate: showArtControls,
    fullscreen: showArtControls,
    fullscreenWeb: false,
    pip: false,
    miniProgressBar: false,
    theme: '#2e86ff',
    lang: 'zh-cn',
    highlight: highlights,
    moreVideoAttr: {
      crossOrigin: 'anonymous',
      playsInline: true,
      preload,
      controls: false,
    },
    customType: {
      m3u8: (video: HTMLVideoElement, url: string) => {
        detachMedia?.()
        detachMedia = attachMediaSource(video, {
          src: url,
          isHls: true,
          startPosition,
          onReady: () => {
            if (!destroyed) options.onReady?.(video, art)
          },
          onFatalError: (msg) => {
            if (!destroyed) options.onFatalError?.(msg)
          },
        })
      },
    },
  })

  const video = art.video
  video.crossOrigin = 'anonymous'
  video.playsInline = true
  video.classList.add(className)
  video.style.width = '100%'
  video.style.height = '100%'
  video.style.display = 'block'
  video.style.objectFit = 'contain'
  video.style.background = '#000'
  video.style.setProperty('--lmm-subtitle-size', `${subtitleFontSize}px`)
  if (!showArtControls) {
    // Desktop FloatingCinemaPlayer owns single-click play/pause and double-click fullscreen.
    // Disabling pointer events on ArtPlayer's internal video wrapper prevents ArtPlayer's
    // built-in click toggle from firing right before our outer handleStageClick (double-toggle).
    art.template.$player.style.pointerEvents = 'none'
    video.style.pointerEvents = 'none'
  }

  if (!isHls) {
    art.once('ready', () => {
      if (!destroyed) options.onReady?.(video, art)
    })
    // Also trigger onReady promptly so non-HLS sources apply preferences before playback starts
    queueMicrotask(() => {
      if (!destroyed) options.onReady?.(video, art)
    })
  }

  art.on('video:play', () => { if (!destroyed) options.onPlay?.(video) })
  art.on('video:playing', () => { if (!destroyed) options.onPlaying?.(video) })
  art.on('video:waiting', () => { if (!destroyed) options.onWaiting?.(video) })
  art.on('video:seeked', () => { if (!destroyed) options.onSeeked?.(video) })
  art.on('video:loadeddata', () => { if (!destroyed) options.onLoadedData?.(video) })
  art.on('video:canplay', () => { if (!destroyed) options.onCanPlay?.(video) })
  art.on('video:pause', () => { if (!destroyed) options.onPause?.(video) })
  art.on('video:volumechange', () => { if (!destroyed) options.onVolumeChange?.(video) })
  art.on('video:loadedmetadata', () => { if (!destroyed) options.onLoadedMetadata?.(video) })
  art.on('video:timeupdate', () => { if (!destroyed) options.onTimeUpdate?.(video) })
  art.on('video:progress', () => { if (!destroyed) options.onProgress?.(video) })
  art.on('video:error', () => { if (!destroyed) options.onError?.(video) })
  art.on('video:ended', () => { if (!destroyed) options.onEnded?.(video) })

  return {
    art,
    video,
    setHighlights: (items) => {
      if (destroyed) return
      art.option.highlight = items
    },
    setSubtitleFontSize: (px) => {
      if (destroyed) return
      video.style.setProperty('--lmm-subtitle-size', `${px}px`)
    },
    destroy: () => {
      if (destroyed) return
      destroyed = true
      try {
        detachMedia?.()
      } catch {
        // ignore media detach errors
      }
      detachMedia = null
      try {
        art.destroy(true)
      } catch {
        // ignore artplayer destroy errors
      }
    },
  }
}

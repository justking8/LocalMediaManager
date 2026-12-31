import CloseRoundedIcon from '@mui/icons-material/CloseRounded'
import { Alert, Box, Button, CircularProgress, IconButton, Stack, Typography } from '@mui/material'
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { FloatingCinemaPlayer, clampFreeRect, type PlayerWindowRect } from '@/components/FloatingCinemaPlayer'
import { bridge } from '@/services/bridge'
import type { WebPlaybackLaunchDetail } from '@/services/desktopPlayback'
import type { PublicCinemaPlaybackPrefs, PublicCinemaStreamTicket, VideoSubtitleTrack } from '@/types/media'
import type { PlaybackSettings } from '@/types/settings'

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

function computeCenteredPublicRect(): PlayerWindowRect {
  const vw = typeof window !== 'undefined' ? window.innerWidth : 1280
  const vh = typeof window !== 'undefined' ? window.innerHeight : 720
  const width = Math.min(1180, Math.max(360, Math.round(vw * 0.86)))
  const height = Math.min(720, Math.max(240, Math.round(vh * 0.84)))
  return clampFreeRect({
    x: Math.round((vw - width) / 2),
    y: Math.round((vh - height) / 2),
    width,
    height,
  }, vw, vh)
}

const noop = () => undefined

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
  const activeTicketRef = useRef<string | undefined>(undefined)
  const [ticket, setTicket] = useState<PublicCinemaStreamTicket | null>(null)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')
  const [resumePos, setResumePos] = useState(0)
  const [localRate, setLocalRate] = useState<number | null>(null)
  const [localFontSize, setLocalFontSize] = useState<number | null>(null)

  const stopActiveSession = useCallback(() => {
    if (activeTicketRef.current) {
      bridge.publicCinemaStopHls(activeTicketRef.current)
      activeTicketRef.current = undefined
    }
  }, [])

  useEffect(() => {
    if (!open || !movieId) {
      stopActiveSession()
      setTicket(null)
      setError('')
      setResumePos(0)
      setLocalRate(null)
      setLocalFontSize(null)
      return
    }
    const controller = new AbortController()
    setLoading(true)
    setError('')
    setTicket(null)
    setLocalRate(null)
    setLocalFontSize(null)

    bridge.publicCinemaStreamTicket(movieId, mediaFileId, controller.signal)
      .then(result => {
        if (controller.signal.aborted) return
        activeTicketRef.current = result.token
        const saved = result.playbackPrefs?.rememberProgress !== false ? readLocalProgress(movieId) : 0
        setResumePos(saved)
        setTicket(result)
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

  const playbackSettings = useMemo<PlaybackSettings>(() => {
    const raw = ticket?.playbackPrefs ?? DEFAULT_PREFS
    const rememberVolume = raw.rememberVolume !== false
    const storedVol = rememberVolume ? readLocalVolume() : null
    const volume = storedVol !== null
      ? storedVol / 100
      : (Number.isFinite(raw.volume) ? Math.max(0, Math.min(1, raw.volume)) : 1)
    return {
      useSystemDefault: false,
      playerPath: '',
      rememberPosition: false,
      rememberSize: false,
      defaultMode: raw.defaultMode === 'fullscreen' ? 'fullscreen' : 'floating',
      seekForwardSeconds: Math.max(1, Math.min(600, raw.seekForwardSeconds || 30)),
      seekBackwardSeconds: Math.max(1, Math.min(600, raw.seekBackwardSeconds || 5)),
      rememberProgress: raw.rememberProgress !== false,
      playbackRate: localRate ?? (Number.isFinite(raw.playbackRate) && raw.playbackRate >= 0.5 && raw.playbackRate <= 2 ? raw.playbackRate : 1),
      autoPlayNext: false,
      rememberVolume,
      defaultMuted: Boolean(raw.defaultMuted),
      volume,
      subtitleFontSize: localFontSize ?? Math.max(16, Math.min(56, Math.round(raw.subtitleFontSize || 40))),
      windowX: 0,
      windowY: 0,
      windowWidth: 1080,
      windowHeight: 640,
    }
  }, [localFontSize, localRate, ticket?.playbackPrefs])

  const playbackDetail = useMemo<WebPlaybackLaunchDetail | null>(() => {
    if (!ticket || !movieId) return null
    return {
      movieId,
      mediaFileId: ticket.mediaFileId ?? mediaFileId,
      url: bridge.resolvePublicCinemaUrl(ticket.url),
      hlsUrl: ticket.hlsUrl ? bridge.resolvePublicCinemaUrl(ticket.hlsUrl) : undefined,
      transcodeHlsUrl: ticket.transcodeHlsUrl ? bridge.resolvePublicCinemaUrl(ticket.transcodeHlsUrl) : undefined,
      playbackMode: ticket.playbackMode as WebPlaybackLaunchDetail['playbackMode'],
      durationSeconds: ticket.durationSeconds,
      repairReason: ticket.repairReason ?? undefined,
      videoHeight: ticket.videoHeight ?? undefined,
      displayName: movieTitle || '影片播放',
      lastPositionSeconds: resumePos,
      isMultiFile: false,
      sourceType: ticket.isRemoteCloud ? 'RemoteCloud' : 'Local',
    }
  }, [mediaFileId, movieId, movieTitle, resumePos, ticket])

  const presetSubtitles = useMemo<VideoSubtitleTrack[]>(() => {
    if (!ticket?.subtitles?.length) return []
    return ticket.subtitles.map(sub => ({
      index: sub.index,
      fileName: sub.label,
      label: sub.label,
      language: sub.language,
      format: sub.format,
      url: bridge.resolvePublicCinemaUrl(sub.url),
      source: 'sidecar',
    }))
  }, [ticket?.subtitles])

  const initialRect = useMemo(() => computeCenteredPublicRect(), [open])

  const handleSavePosition = useCallback((seconds: number) => {
    if (!movieId || !playbackSettings.rememberProgress) return
    writeLocalProgress(movieId, seconds, ticket?.durationSeconds ?? 0)
  }, [movieId, playbackSettings.rememberProgress, ticket?.durationSeconds])

  const handleEnded = useCallback(() => {
    if (movieId) writeLocalProgress(movieId, 0, ticket?.durationSeconds ?? 0)
  }, [movieId, ticket?.durationSeconds])

  const handleSavePreference = useCallback((next: PlaybackSettings) => {
    if (next.rememberVolume && Number.isFinite(next.volume)) {
      writeLocalVolume(Math.round(next.volume * 100))
    }
    if (Number.isFinite(next.playbackRate)) setLocalRate(next.playbackRate)
    if (typeof next.subtitleFontSize === 'number' && Number.isFinite(next.subtitleFontSize)) {
      setLocalFontSize(next.subtitleFontSize)
    }
  }, [])

  const handleClose = useCallback(() => {
    stopActiveSession()
    onClose()
  }, [onClose, stopActiveSession])

  if (!open || !movieId) return null

  return (
    <>
      <Box
        onClick={handleClose}
        sx={{
          position: 'fixed',
          inset: 0,
          zIndex: 1490,
          bgcolor: 'rgba(2, 6, 23, 0.78)',
          backdropFilter: 'blur(4px)',
        }}
      />
      {playbackDetail ? (
        <FloatingCinemaPlayer
          publicReadOnly
          zIndexOverride={1500}
          playback={playbackDetail}
          playbackSettings={playbackSettings}
          presetSubtitleTracks={presetSubtitles}
          initialRect={initialRect}
          resumePosition={resumePos}
          pinned={false}
          playerError={error}
          onStopHls={bridge.publicCinemaStopHls}
          onPlayerError={setError}
          onTogglePin={() => false}
          onOpenSettings={noop}
          onClose={handleClose}
          onPersistRect={noop}
          onSavePreference={handleSavePreference}
          onPlayQueueOffset={noop}
          onPlaybackStarted={noop}
          onSavePosition={handleSavePosition}
          onEnded={handleEnded}
        />
      ) : (
        <Box
          onClick={(e) => e.stopPropagation()}
          sx={{
            position: 'fixed',
            left: '50%',
            top: '50%',
            transform: 'translate(-50%, -50%)',
            zIndex: 1500,
            width: 'min(520px, calc(100vw - 32px))',
            borderRadius: 3,
            bgcolor: '#0b1120',
            border: '1px solid rgba(255,255,255,0.14)',
            boxShadow: '0 24px 64px rgba(0,0,0,0.65)',
            color: '#fff',
            p: 2.5,
          }}
        >
          <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between', mb: 1.5 }}>
            <Typography noWrap sx={{ fontWeight: 700, fontSize: 14 }}>{movieTitle || '影片播放'}</Typography>
            <IconButton size="small" onClick={handleClose} sx={{ color: 'rgba(255,255,255,0.85)' }}>
              <CloseRoundedIcon fontSize="small" />
            </IconButton>
          </Stack>
          {loading ? (
            <Stack direction="row" spacing={1.5} sx={{ alignItems: 'center', justifyContent: 'center', py: 5 }}>
              <CircularProgress size={22} sx={{ color: '#60a5fa' }} />
              <Typography variant="body2" sx={{ color: 'rgba(255,255,255,0.85)' }}>正在连接公开影院播放源…</Typography>
            </Stack>
          ) : (
            <Stack spacing={1.5}>
              <Alert severity="warning">{error || '无法加载视频流。'}</Alert>
              <Stack direction="row" sx={{ justifyContent: 'flex-end' }}>
                <Button size="small" variant="outlined" color="inherit" onClick={handleClose}>关闭</Button>
              </Stack>
            </Stack>
          )}
        </Box>
      )}
    </>
  )
}

import AddRoundedIcon from '@mui/icons-material/AddRounded'
import BrokenImageRoundedIcon from '@mui/icons-material/BrokenImageRounded'
import CheckRoundedIcon from '@mui/icons-material/CheckRounded'
import EditRoundedIcon from '@mui/icons-material/EditRounded'
import PlayArrowRoundedIcon from '@mui/icons-material/PlayArrowRounded'
import StarBorderRoundedIcon from '@mui/icons-material/StarBorderRounded'
import StarRoundedIcon from '@mui/icons-material/StarRounded'
import { Box, Button, ButtonBase, Chip, IconButton, Stack, ToggleButton, ToggleButtonGroup, Tooltip, Typography } from '@mui/material'
import { alpha } from '@mui/material/styles'
import { useEffect, useRef, useState, type MouseEvent as ReactMouseEvent, type PointerEvent as ReactPointerEvent, type ReactNode } from 'react'
import { ResourceAvatar } from '@/components/ResourceAvatar'
import { SmartImage } from '@/components/SmartImage'
import { formatCaptureTime, horizontalScrollSx, horizontalWheel } from '@/components/workspace/movieDetailHelpers'
import { actorAvatarUrl } from '@/services/imageResources'
import type { ImageAsset, NamedItem } from '@/types/media'

export function DetailActorRail({ actors, onOpen, onEdit, onToggleFavorite, onContextMenu }: {
  actors: NamedItem[]
  onOpen: (actorId: number) => void
  onEdit?: () => void
  onToggleFavorite?: (actor: NamedItem) => void
  onContextMenu?: (event: ReactMouseEvent<HTMLElement>, actor: NamedItem) => void
}) {
  return <Box onWheel={horizontalWheel} sx={{ display: 'flex', gap: { xs: 1.25, md: 2 }, overflowX: 'auto', pb: .25, pt: 0.4, alignItems: 'flex-start', ...horizontalScrollSx }}>
    {actors.length ? actors.map(actor => <Box key={actor.id} sx={{
      position: 'relative',
      flex: { xs: '0 0 64px', md: '0 0 84px' },
      minWidth: 0,
      '&:hover .actor-fav-btn, &:focus-within .actor-fav-btn': {
        opacity: 1,
        pointerEvents: 'auto',
      },
    }}>
      <Tooltip title={actor.name} enterDelay={300}>
        <Box
          onClick={() => onOpen(actor.id)}
          onContextMenu={onContextMenu ? (event) => onContextMenu(event, actor) : undefined}
          sx={{
            textAlign: 'center',
            cursor: 'pointer',
            color: actor.isFavorite ? 'warning.main' : 'primary.main',
            '&:hover': { color: actor.isFavorite ? 'warning.light' : 'primary.light' },
          }}
        >
          <ResourceAvatar
            src={actorAvatarUrl(actor.id)}
            alt={actor.name}
            sx={{
              width: { xs: 44, md: 64 },
              height: { xs: 44, md: 64 },
              mx: 'auto',
              mb: { xs: .4, md: .75 },
              bgcolor: 'action.hover',
              color: 'text.secondary',
              border: actor.isFavorite ? '1.5px solid' : 1,
              borderColor: actor.isFavorite ? 'warning.main' : 'divider',
            }}
          >
            {actor.name.slice(0, 1)}
          </ResourceAvatar>
          <Typography variant="body2" noWrap sx={{ fontWeight: { xs: 700, md: 750 } }}>{actor.name}</Typography>
        </Box>
      </Tooltip>
      {onToggleFavorite && (
        <Tooltip title={actor.isFavorite ? '取消收藏演员' : '收藏演员'} enterDelay={250}>
          <IconButton
            className="actor-fav-btn"
            size="small"
            aria-label={actor.isFavorite ? `取消收藏${actor.name}` : `收藏${actor.name}`}
            onClick={(event) => {
              event.stopPropagation()
              onToggleFavorite(actor)
            }}
            sx={theme => ({
              position: 'absolute',
              top: -2,
              right: { xs: 2, md: 6 },
              zIndex: 1,
              width: 22,
              height: 22,
              p: 0,
              bgcolor: 'background.paper',
              border: 1,
              borderColor: actor.isFavorite ? 'warning.main' : 'divider',
              color: actor.isFavorite ? 'warning.main' : 'text.secondary',
              boxShadow: 1,
              opacity: actor.isFavorite ? 1 : { xs: 0.72, md: 0 },
              pointerEvents: actor.isFavorite ? 'auto' : { xs: 'auto', md: 'none' },
              transition: theme.transitions.create(['opacity', 'border-color', 'color'], { duration: theme.transitions.duration.shortest }),
              '&:hover': { opacity: 1, pointerEvents: 'auto', color: 'warning.main', borderColor: 'warning.main', bgcolor: 'background.paper' },
            })}
          >
            {actor.isFavorite ? <StarRoundedIcon sx={{ fontSize: 15 }}/> : <StarBorderRoundedIcon sx={{ fontSize: 15 }}/>}
          </IconButton>
        </Tooltip>
      )}
    </Box>) : <Typography variant="body2" color="text.secondary" sx={{ alignSelf: 'center' }}>暂无演员信息</Typography>}
    {onEdit && (
      <Tooltip title="编辑演员" placement="top">
        <Box
          component="button"
          type="button"
          onClick={onEdit}
          sx={{
            flex: '0 0 64px',
            appearance: 'none',
            border: 0,
            bgcolor: 'transparent',
            p: 0,
            textAlign: 'center',
            cursor: 'pointer',
            color: 'primary.main',
            font: 'inherit',
            '&:hover .actor-edit-circle': {
              bgcolor: 'action.selected',
              borderColor: 'primary.main',
            },
          }}
        >
          <Box
            className="actor-edit-circle"
            sx={{
              width: 64,
              height: 64,
              mx: 'auto',
              mb: .75,
              borderRadius: '50%',
              border: '1px dashed',
              borderColor: 'divider',
              bgcolor: 'action.hover',
              display: 'grid',
              placeItems: 'center',
              transition: theme => theme.transitions.create(['background-color', 'border-color'], { duration: theme.transitions.duration.shortest }),
            }}
          >
            <EditRoundedIcon fontSize="small"/>
          </Box>
          <Typography variant="caption" sx={{ display: 'block', fontWeight: 750 }}>编辑</Typography>
        </Box>
      </Tooltip>
    )}
  </Box>
}

export function DetailImageRail({ imageTab, stillsCount, screenshotsCount, gifsCount, displayedImages, activeImageUrl, defaultHeroUrl, onImageTabChange, onUploadForTab, onSelect, onOpenViewer, onPlayAtSeconds, onScreenshotContextMenu, onSetScreenshotTarget, busy }: {
  imageTab: 'stills' | 'screenshots' | 'gifs'
  stillsCount: number
  screenshotsCount: number
  gifsCount: number
  displayedImages: ImageAsset[]
  activeImageUrl?: string
  defaultHeroUrl?: string
  onImageTabChange: (_: unknown, value: 'stills' | 'screenshots' | 'gifs' | null) => void
  onUploadForTab?: (tab: 'stills' | 'screenshots' | 'gifs') => void
  onSelect: (asset: ImageAsset) => void
  onOpenViewer: (index: number) => void
  onPlayAtSeconds?: (seconds: number) => void
  onScreenshotContextMenu?: (event: ReactMouseEvent<HTMLElement>, asset: ImageAsset) => void
  onSetScreenshotTarget?: (asset: ImageAsset, target: 'wall' | 'detail' | 'both') => void
  busy?: boolean
}) {
  const railRef = useRef<HTMLDivElement | null>(null)
  const trackRef = useRef<HTMLDivElement | null>(null)
  const [scrollMetrics, setScrollMetrics] = useState({ canScroll: false, thumbPercent: 100, thumbLeftPercent: 0 })
  const [draggingScroll, setDraggingScroll] = useState(false)
  const [failedTiles, setFailedTiles] = useState<Record<string, boolean>>({})

  useEffect(() => {
    const active = railRef.current?.querySelector<HTMLElement>('[data-active-thumb="true"]')
    active?.scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'nearest' })
  }, [activeImageUrl, imageTab])

  useEffect(() => {
    const rail = railRef.current
    if (!rail) return
    const syncScroll = () => {
      const maxScroll = rail.scrollWidth - rail.clientWidth
      if (maxScroll <= 2 || rail.scrollWidth <= 0) {
        setScrollMetrics(prev => prev.canScroll ? { canScroll: false, thumbPercent: 100, thumbLeftPercent: 0 } : prev)
        return
      }
      const thumbPercent = Math.max(12, Math.min(100, (rail.clientWidth / rail.scrollWidth) * 100))
      const thumbLeftPercent = (rail.scrollLeft / maxScroll) * (100 - thumbPercent)
      setScrollMetrics({ canScroll: true, thumbPercent, thumbLeftPercent })
    }
    syncScroll()
    rail.addEventListener('scroll', syncScroll, { passive: true })
    const observer = typeof ResizeObserver === 'function' ? new ResizeObserver(syncScroll) : undefined
    observer?.observe(rail)
    return () => {
      rail.removeEventListener('scroll', syncScroll)
      observer?.disconnect()
    }
  }, [displayedImages.length, imageTab])

  const handleTrackPointerDown = (event: ReactPointerEvent<HTMLDivElement>) => {
    const rail = railRef.current
    const track = trackRef.current
    if (!rail || !track) return
    const maxScroll = rail.scrollWidth - rail.clientWidth
    if (maxScroll <= 2) return
    event.preventDefault()
    const trackRect = track.getBoundingClientRect()
    const thumbWidth = Math.max(36, (scrollMetrics.thumbPercent / 100) * trackRect.width)
    const currentThumbLeft = (scrollMetrics.thumbLeftPercent / 100) * trackRect.width
    const clickX = event.clientX - trackRect.left
    const insideThumb = clickX >= currentThumbLeft && clickX <= currentThumbLeft + thumbWidth
    const grabOffset = insideThumb ? clickX - currentThumbLeft : thumbWidth / 2
    const applyClientX = (clientX: number) => {
      const movable = Math.max(1, trackRect.width - thumbWidth)
      const leftPx = Math.max(0, Math.min(movable, clientX - trackRect.left - grabOffset))
      rail.scrollLeft = (leftPx / movable) * maxScroll
    }
    if (!insideThumb) applyClientX(event.clientX)
    setDraggingScroll(true)
    track.setPointerCapture(event.pointerId)
    const onMove = (ev: PointerEvent) => applyClientX(ev.clientX)
    const onUp = () => {
      setDraggingScroll(false)
      track.removeEventListener('pointermove', onMove)
      track.removeEventListener('pointerup', onUp)
      track.removeEventListener('pointercancel', onUp)
    }
    track.addEventListener('pointermove', onMove)
    track.addEventListener('pointerup', onUp)
    track.addEventListener('pointercancel', onUp)
  }

  return <Box>
    <Stack direction="row" spacing={1} sx={{ alignItems: 'center', justifyContent: 'space-between', mb: .5, flexWrap: 'wrap' }}>
      <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center' }}>
        <ToggleButtonGroup
          exclusive
          size="small"
          value={imageTab}
          onChange={onImageTabChange}
          sx={{
            alignSelf: 'flex-start',
            '& .MuiToggleButton-root': {
              minHeight: { xs: 26, md: 31 },
              minWidth: { xs: 74, md: 96 },
              px: { xs: 1.25, md: 2 },
              py: 0.25,
              fontWeight: 600,
              whiteSpace: 'nowrap',
              '&.Mui-selected': {
                bgcolor: 'primary.main',
                color: 'primary.contrastText',
                borderColor: 'primary.main',
                '&:hover': {
                  bgcolor: 'primary.dark',
                },
              },
            },
          }}
        >
          <ToggleButton value="stills" data-guide-target="movie-detail-gallery">{`剧照 (${stillsCount})`}</ToggleButton>
          <ToggleButton value="screenshots">{`截图 (${screenshotsCount})`}</ToggleButton>
          <ToggleButton value="gifs">{`GIF (${gifsCount})`}</ToggleButton>
        </ToggleButtonGroup>
      </Stack>
      {(imageTab === 'screenshots' || imageTab === 'stills' || imageTab === 'gifs') && displayedImages.length > 0 && (
        <Typography variant="caption" color="text.secondary" sx={{ display: { xs: 'none', md: 'block' } }}>
          {imageTab === 'screenshots'
            ? '悬停或右键截图可设为封面或删除'
            : imageTab === 'stills'
              ? '悬停或右键剧照可设为封面或删除'
              : '双击可放大播放，右键可删除 GIF'}
        </Typography>
      )}
    </Stack>
    <Box ref={railRef} onWheel={horizontalWheel} sx={{ display: 'flex', gap: { xs: 1, md: 1.25 }, overflowX: 'auto', pb: 0, minHeight: { xs: 82, md: 180 }, ...horizontalScrollSx }}>
      {displayedImages.length ? displayedImages.map((asset, index) => {
        const isActive = Boolean(activeImageUrl && asset.url === activeImageUrl)
        const isPinnedUserShot = asset.type === 'Screenshot' && (asset.locked || asset.ownership === 'User')
        const isDefaultHeroThumb = imageTab === 'stills' && index === 0 && Boolean(defaultHeroUrl && asset.url === defaultHeroUrl)
        const tileKey = `${asset.type}-${asset.id}-${asset.url ?? ''}`
        const tileFailed = Boolean(failedTiles[tileKey])
        return <Box
          key={tileKey}
          data-active-thumb={isActive ? 'true' : undefined}
          onClick={() => onSelect(asset)}
          onDoubleClick={() => onOpenViewer(index)}
          onContextMenu={(event) => {
            if (asset.type === 'Screenshot' || asset.type === 'Preview' || asset.type === 'ExtraPic' || asset.type === 'GIF') {
              onScreenshotContextMenu?.(event, asset)
            }
          }}
          sx={{
            position: 'relative',
            flex: { xs: '0 0 124px', md: '0 0 189px' },
            height: { xs: 78, md: 180 },
            bgcolor: 'background.default',
            border: 1,
            borderColor: isActive ? 'primary.main' : isPinnedUserShot ? 'warning.main' : 'divider',
            borderRadius: 1,
            overflow: 'hidden',
            cursor: 'pointer',
            ...(!isActive ? { '&:hover': { borderColor: 'primary.light' } } : {
              '&::after': {
                content: '""',
                position: 'absolute',
                inset: 0,
                borderRadius: 'inherit',
                border: '3px solid',
                borderColor: 'primary.main',
                boxShadow: (theme) => `inset 0 0 0 2px ${alpha(theme.palette.common.white, 0.85)}`,
                pointerEvents: 'none',
                zIndex: 2,
              },
            }),
            '&:hover .shot-cover-actions, &:focus-within .shot-cover-actions': { opacity: 1 },
            '&:hover .shot-capture-time-auto, &:focus-within .shot-capture-time-auto': { opacity: 1, pointerEvents: 'auto' },
          }}
        >
        <SmartImage
          src={asset.thumbnailUrl || asset.url}
          alt={asset.type}
          bgcolor="background.default"
          onError={() => setFailedTiles(current => current[tileKey] ? current : { ...current, [tileKey]: true })}
          onLoad={() => setFailedTiles(current => {
            if (!current[tileKey]) return current
            const next = { ...current }
            delete next[tileKey]
            return next
          })}
        />
        {tileFailed && (
          <Box
            sx={{
              position: 'absolute',
              inset: 0,
              zIndex: 2,
              display: 'flex',
              flexDirection: 'column',
              alignItems: 'center',
              justifyContent: 'center',
              gap: 0.4,
              bgcolor: 'action.hover',
              color: 'text.secondary',
              pointerEvents: 'none',
            }}
          >
            <BrokenImageRoundedIcon sx={{ fontSize: { xs: 20, md: 26 } }}/>
            <Typography variant="caption" sx={{ fontWeight: 700, fontSize: { xs: '0.66rem', md: '0.74rem' } }}>图片损坏</Typography>
          </Box>
        )}
        {isDefaultHeroThumb && !isPinnedUserShot && (
          <Box
            component="span"
            className="cover-role-badge"
            sx={{
              position: 'absolute',
              top: 6,
              left: 6,
              zIndex: 3,
              px: 0.75,
              py: 0.2,
              borderRadius: 999,
              bgcolor: 'rgba(10, 14, 22, 0.74)',
              color: '#fff',
              fontSize: '0.68rem',
              fontWeight: 750,
              lineHeight: 1.3,
              pointerEvents: 'none',
            }}
          >
            封面
          </Box>
        )}
        {isPinnedUserShot && (
          <Box
            sx={{
              position: 'absolute',
              top: 6,
              left: 6,
              zIndex: 3,
              px: 0.7,
              py: 0.2,
              borderRadius: 1,
              bgcolor: 'rgba(217, 119, 6, 0.9)',
              color: '#fff',
              fontSize: '0.68rem',
              fontWeight: 750,
              lineHeight: 1.25,
              pointerEvents: 'none',
            }}
          >
            置顶锁定
          </Box>
        )}
        {isActive && (
          <Box
            aria-label="当前展示"
            sx={{
              position: 'absolute',
              top: 6,
              right: 6,
              zIndex: 3,
              width: 22,
              height: 22,
              borderRadius: '50%',
              bgcolor: 'primary.main',
              color: 'primary.contrastText',
              display: 'grid',
              placeItems: 'center',
              boxShadow: 2,
              pointerEvents: 'none',
            }}
          >
            <CheckRoundedIcon sx={{ fontSize: 14 }}/>
          </Box>
        )}
        {typeof asset.captureSeconds === 'number' && Number.isFinite(asset.captureSeconds) && asset.captureSeconds >= 0 && (() => {
          const isAutoShot = asset.type === 'Screenshot' && asset.ownership !== 'User' && !asset.locked
          const hasTopLeftTag = isPinnedUserShot || (isDefaultHeroThumb && !isPinnedUserShot)
          return (
            <Tooltip title={`点击从 ${formatCaptureTime(asset.captureSeconds)} 播放`}>
              <ButtonBase
                className={isAutoShot ? 'shot-capture-time-pill shot-capture-time-auto' : 'shot-capture-time-pill'}
                data-auto-shot-time={isAutoShot ? '1' : '0'}
                onClick={(event) => {
                  event.stopPropagation()
                  onPlayAtSeconds?.(asset.captureSeconds!)
                }}
                aria-label={`从 ${formatCaptureTime(asset.captureSeconds)} 播放`}
                sx={{
                  position: 'absolute',
                  left: 6,
                  top: hasTopLeftTag ? 28 : 6,
                  zIndex: 4,
                  display: 'inline-flex',
                  alignItems: 'center',
                  gap: 0.3,
                  px: 0.85,
                  py: 0.22,
                  borderRadius: 99,
                  bgcolor: 'rgba(10, 14, 22, 0.84)',
                  border: '1px solid rgba(255,255,255,0.28)',
                  boxShadow: '0 3px 10px rgba(0,0,0,0.42)',
                  color: '#fff',
                  fontSize: '0.72rem',
                  fontWeight: 750,
                  fontFamily: 'ui-monospace, monospace',
                  lineHeight: 1.15,
                  whiteSpace: 'nowrap',
                  backdropFilter: 'blur(6px)',
                  opacity: isAutoShot ? 0 : 1,
                  pointerEvents: isAutoShot ? 'none' : 'auto',
                  transition: 'opacity .15s ease, background-color .15s ease, border-color .15s ease, transform .15s ease',
                  '&:hover': { bgcolor: 'primary.main', borderColor: 'primary.main', transform: 'scale(1.05)' },
                }}
              >
                <PlayArrowRoundedIcon sx={{ fontSize: 13 }}/>
                <span>{formatCaptureTime(asset.captureSeconds)}</span>
              </ButtonBase>
            </Tooltip>
          )
        })()}
        {(asset.type === 'Screenshot' || asset.type === 'Preview' || asset.type === 'ExtraPic') && onSetScreenshotTarget && (
          <Stack
            className="shot-cover-actions"
            direction="row"
            spacing={0.5}
            onClick={(event) => event.stopPropagation()}
            sx={{
              display: { xs: 'none', md: 'flex' },
              position: 'absolute',
              left: 0,
              right: 0,
              bottom: 0,
              p: 0.5,
              justifyContent: 'center',
              background: 'linear-gradient(transparent, rgba(0,0,0,0.78))',
              opacity: 0,
              transition: 'opacity .15s ease',
            }}
          >
            <Button size="small" variant="contained" disabled={busy} onClick={() => onSetScreenshotTarget(asset, 'wall')} sx={{ minWidth: 0, px: 0.8, py: 0.2, fontSize: '0.7rem', lineHeight: 1.4 }}>影片墙</Button>
            <Button size="small" variant="contained" color="secondary" disabled={busy} onClick={() => onSetScreenshotTarget(asset, 'detail')} sx={{ minWidth: 0, px: 0.8, py: 0.2, fontSize: '0.7rem', lineHeight: 1.4 }}>详情图</Button>
          </Stack>
        )}
      </Box>
      }) : (!onUploadForTab ? (
        <Box sx={{ flex: 1, minWidth: 0, minHeight: { xs: 78, md: 180 }, display: 'grid', placeItems: 'center', border: 1, borderColor: 'divider', borderRadius: 1, bgcolor: 'action.hover' }}>
          <Typography color="text.secondary">{imageTab === 'stills' ? '暂无剧照' : imageTab === 'screenshots' ? '暂无截图' : '暂无 GIF'}</Typography>
        </Box>
      ) : null)}
      {onUploadForTab && (
        <Tooltip title={imageTab === 'stills' ? '上传剧照' : imageTab === 'screenshots' ? '上传截图' : '上传 GIF'} placement="top" arrow>
          <ButtonBase
            disabled={busy}
            aria-label={imageTab === 'stills' ? '上传剧照' : imageTab === 'screenshots' ? '上传截图' : '上传 GIF'}
            onClick={() => onUploadForTab(imageTab)}
            sx={{
              flex: { xs: '0 0 92px', md: '0 0 132px' },
              height: { xs: 78, md: 180 },
              border: '1.5px dashed',
              borderColor: 'divider',
              borderRadius: 1,
              bgcolor: 'action.hover',
              color: 'text.secondary',
              display: 'flex',
              flexDirection: 'column',
              alignItems: 'center',
              justifyContent: 'center',
              gap: 0.5,
              transition: 'border-color .15s ease, color .15s ease, background-color .15s ease',
              '&:hover': { borderColor: 'primary.main', color: 'primary.main', bgcolor: (theme) => alpha(theme.palette.primary.main, 0.08) },
              '&.Mui-disabled': { opacity: 0.5 },
            }}
          >
            <AddRoundedIcon sx={{ fontSize: { xs: 24, md: 30 } }}/>
            <Typography variant="caption" sx={{ fontWeight: 700, fontSize: { xs: '0.68rem', md: '0.75rem' } }}>
              {imageTab === 'stills' ? '上传剧照' : imageTab === 'screenshots' ? '上传截图' : '上传 GIF'}
            </Typography>
          </ButtonBase>
        </Tooltip>
      )}
    </Box>
    {scrollMetrics.canScroll && (
      <Box
        ref={trackRef}
        data-testid="detail-image-rail-scrollbar"
        onPointerDown={handleTrackPointerDown}
        sx={{
          mt: 0.75,
          height: 14,
          display: 'flex',
          alignItems: 'center',
          cursor: draggingScroll ? 'grabbing' : 'pointer',
          touchAction: 'none',
          '&:hover .detail-rail-thumb': {
            bgcolor: 'primary.main',
          },
        }}
      >
        <Box
          sx={{
            position: 'relative',
            width: '100%',
            height: 6,
            borderRadius: 999,
            bgcolor: (theme) => alpha(theme.palette.text.primary, theme.palette.mode === 'dark' ? 0.14 : 0.1),
            overflow: 'hidden',
          }}
        >
          <Box
            className="detail-rail-thumb"
            sx={{
              position: 'absolute',
              top: 0,
              bottom: 0,
              left: `${scrollMetrics.thumbLeftPercent}%`,
              width: `${scrollMetrics.thumbPercent}%`,
              minWidth: 36,
              borderRadius: 999,
              bgcolor: draggingScroll
                ? 'primary.main'
                : (theme) => alpha(theme.palette.text.primary, theme.palette.mode === 'dark' ? 0.36 : 0.28),
              transition: draggingScroll ? 'background-color .12s ease' : 'background-color .15s ease',
            }}
          />
        </Box>
      </Box>
    )}
  </Box>
}

export function SectionTitle({ icon, title }: { icon: ReactNode; title: string }) {
  return <Stack direction="row" spacing={.75} sx={{ alignItems: 'center', mb: .75 }}>
    <Box sx={{ color: 'primary.main', display: 'flex' }}>{icon}</Box>
    <Typography variant="subtitle1" sx={{ fontWeight: 850, lineHeight: 1.2 }}>{title}</Typography>
  </Stack>
}

export function LinkText({ children, title, onClick, onContextMenu, highlighted, startIcon }: {
  children: ReactNode
  title?: string
  onClick: () => void
  onContextMenu?: (event: ReactMouseEvent<HTMLElement>) => void
  highlighted?: boolean
  startIcon?: ReactNode
}) {
  const tooltipText = title ?? (typeof children === 'string' ? children : '')
  const button = <Typography component="button" type="button" onClick={onClick} onContextMenu={onContextMenu} sx={theme => ({
    appearance: 'none',
    border: 1,
    borderColor: highlighted ? 'warning.main' : 'divider',
    borderRadius: 1,
    bgcolor: highlighted ? alpha(theme.palette.warning.main, 0.1) : 'action.hover',
    color: highlighted ? 'text.primary' : 'primary.main',
    cursor: 'pointer',
    fontFamily: 'inherit',
    fontSize: '0.78rem',
    fontWeight: 600,
    lineHeight: 1.35,
    display: startIcon ? 'inline-flex' : 'inline-block',
    alignItems: 'center',
    gap: 0.4,
    verticalAlign: 'middle',
    maxWidth: 'min(100%, 220px)',
    whiteSpace: 'nowrap',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    px: 0.9,
    py: 0.25,
    textAlign: 'left',
    transition: theme.transitions.create(['background-color', 'border-color', 'color'], { duration: theme.transitions.duration.shortest }),
    '&:hover': {
      bgcolor: highlighted ? alpha(theme.palette.warning.main, 0.16) : 'action.selected',
      borderColor: highlighted ? 'warning.main' : 'primary.main',
      color: highlighted ? 'text.primary' : 'primary.light',
    },
  })}>
    {startIcon}
    <Box component="span" sx={{ overflow: 'hidden', textOverflow: 'ellipsis' }}>{children}</Box>
  </Typography>
  return tooltipText ? <Tooltip title={tooltipText} enterDelay={300}>{button}</Tooltip> : button
}

export function DetailField({ label, children, compact = false, noBorder = false }: { label: string; children: ReactNode; compact?: boolean; noBorder?: boolean }) {
  return <Box sx={{
    display: 'grid',
    gridTemplateColumns: compact
      ? { xs: '76px minmax(0,1fr)', sm: '60px minmax(0,1fr)' }
      : { xs: '76px minmax(0,1fr)', sm: '80px minmax(0,1fr)' },
    columnGap: compact ? { xs: 1.5, sm: 1 } : 1.5,
    alignItems: 'start',
    py: .5,
    borderBottom: noBorder ? 0 : 1,
    borderColor: 'divider',
  }}>
    <Typography variant="body2" color="text.secondary" sx={{ fontWeight: 800, lineHeight: 1.7 }}>{label}</Typography>
    <Box sx={{ minHeight: 24, minWidth: 0 }}>{children}</Box>
  </Box>
}

export function DetailFieldPair({ leftLabel, left, rightLabel, right }: { leftLabel: string; left: ReactNode; rightLabel: string; right: ReactNode }) {
  return <Box sx={{
    display: 'grid',
    gridTemplateColumns: { xs: '1fr', sm: 'minmax(0,1fr) minmax(0,1fr)' },
    columnGap: 2,
    borderBottomStyle: 'solid',
    borderBottomWidth: { xs: 0, sm: 1 },
    borderBottomColor: 'divider',
  }}>
    <Box sx={{ borderBottomStyle: 'solid', borderBottomWidth: { xs: 1, sm: 0 }, borderBottomColor: 'divider' }}>
      <DetailField label={leftLabel} noBorder>{left}</DetailField>
    </Box>
    <Box sx={{ borderBottomStyle: 'solid', borderBottomWidth: { xs: 1, sm: 0 }, borderBottomColor: 'divider' }}>
      <DetailField label={rightLabel} compact noBorder>{right}</DetailField>
    </Box>
  </Box>
}

export function SourceLink({ value, onOpen }: { value?: string; onOpen: (value: string) => void }) {
  if (!value) return <Typography variant="body2" color="text.disabled">暂无</Typography>
  return <Typography
    component="button"
    type="button"
    onClick={() => onOpen(value)}
    variant="body2"
    color="primary"
    sx={{
      appearance: 'none',
      border: 0,
      bgcolor: 'transparent',
      cursor: 'pointer',
      display: 'inline-block',
      lineHeight: 1.7,
      maxWidth: '100%',
      overflowWrap: 'anywhere',
      p: 0,
      textAlign: 'left',
      textDecoration: 'none',
      '&:hover': { textDecoration: 'underline' },
    }}
  >
    {value}
  </Typography>
}

export function InlineEntityList({ items, empty = '暂无', onOpen, trailing, maxVisible, resetKey, onToggleFavorite, onItemContextMenu, touchFavoriteMode }: {
  items: NamedItem[]
  empty?: string
  onOpen: (item: NamedItem) => void
  trailing?: ReactNode
  maxVisible?: number
  resetKey?: string | number
  onToggleFavorite?: (item: NamedItem) => void
  onItemContextMenu?: (event: ReactMouseEvent<HTMLElement>, item: NamedItem) => void
  touchFavoriteMode?: boolean
}) {
  const [expanded, setExpanded] = useState(false)
  useEffect(() => { setExpanded(false) }, [resetKey])

  const seen = new Set<number>()
  const readable = (items ?? []).filter((item) => {
    if (!item.name || item.name.includes('\uFFFD') || seen.has(item.id)) return false
    seen.add(item.id)
    return true
  })
  if (!readable.length && !trailing) return <Typography variant="body2" color="text.disabled">{empty}</Typography>
  const hasHidden = Boolean(maxVisible && readable.length > maxVisible)
  const displayed = hasHidden && !expanded ? readable.slice(0, maxVisible) : readable
  return <Stack direction="row" spacing={.75} useFlexGap sx={{ flexWrap: 'wrap', alignItems: 'center' }}>
    {displayed.map((item) => <Box key={item.id} sx={{
      position: 'relative',
      display: 'inline-flex',
      alignItems: 'center',
      maxWidth: '100%',
      '&:hover .inline-fav-btn, &:focus-within .inline-fav-btn': {
        opacity: 1,
        pointerEvents: 'auto',
      },
    }}>
      <LinkText
        title={item.name}
        highlighted={Boolean(onToggleFavorite && item.isFavorite)}
        startIcon={onToggleFavorite && item.isFavorite ? <StarRoundedIcon sx={{ fontSize: 14, color: 'warning.main', flexShrink: 0 }}/> : undefined}
        onClick={() => onOpen(item)}
        onContextMenu={onItemContextMenu ? (event) => onItemContextMenu(event, item) : undefined}
      >
        {item.name}
      </LinkText>
      {onToggleFavorite && (touchFavoriteMode ? (
        <Tooltip title={item.isFavorite ? '取消收藏' : '加入收藏'}>
          <IconButton
            size="small"
            aria-label={item.isFavorite ? `取消收藏${item.name}` : `收藏${item.name}`}
            onClick={(event) => {
              event.stopPropagation()
              onToggleFavorite(item)
            }}
            sx={{
              ml: 0.25,
              width: 24,
              height: 24,
              p: 0,
              border: 1,
              borderColor: item.isFavorite ? 'warning.main' : 'divider',
              color: item.isFavorite ? 'warning.main' : 'text.secondary',
              bgcolor: 'background.paper',
            }}
          >
            {item.isFavorite ? <StarRoundedIcon sx={{ fontSize: 15 }}/> : <StarBorderRoundedIcon sx={{ fontSize: 15 }}/>}
          </IconButton>
        </Tooltip>
      ) : (
        <Tooltip title={item.isFavorite ? '取消收藏' : '加入收藏'} enterDelay={250}>
          <IconButton
            className="inline-fav-btn"
            size="small"
            aria-label={item.isFavorite ? `取消收藏${item.name}` : `收藏${item.name}`}
            onClick={(event) => {
              event.stopPropagation()
              onToggleFavorite(item)
            }}
            sx={theme => ({
              position: 'absolute',
              top: -8,
              right: -8,
              zIndex: 2,
              width: 20,
              height: 20,
              p: 0,
              bgcolor: 'background.paper',
              border: 1,
              borderColor: item.isFavorite ? 'warning.main' : 'divider',
              color: item.isFavorite ? 'warning.main' : 'text.secondary',
              boxShadow: 1,
              opacity: 0,
              pointerEvents: 'none',
              transition: theme.transitions.create(['opacity', 'border-color', 'color'], { duration: theme.transitions.duration.shortest }),
              '&:hover': { opacity: 1, pointerEvents: 'auto', color: 'warning.main', borderColor: 'warning.main', bgcolor: 'background.paper' },
            })}
          >
            {item.isFavorite ? <StarRoundedIcon sx={{ fontSize: 13 }}/> : <StarBorderRoundedIcon sx={{ fontSize: 13 }}/>}
          </IconButton>
        </Tooltip>
      ))}
    </Box>)}
    {hasHidden && (
      <Tooltip title={expanded ? '收起列表' : `展开全部 ${readable.length} 项`}>
        <Chip
          clickable
          size="small"
          color="primary"
          variant="outlined"
          label={expanded ? '收起' : `+${readable.length - (maxVisible ?? 0)} 展开`}
          onClick={() => setExpanded(value => !value)}
          sx={{ fontWeight: 650, fontSize: '0.75rem', height: 24 }}
        />
      </Tooltip>
    )}
    {trailing}
  </Stack>
}


import CloudQueueRoundedIcon from '@mui/icons-material/CloudQueueRounded'
import CollectionsBookmarkRoundedIcon from '@mui/icons-material/CollectionsBookmarkRounded'
import FolderRoundedIcon from '@mui/icons-material/FolderRounded'
import StorageRoundedIcon from '@mui/icons-material/StorageRounded'
import MoreVertRoundedIcon from '@mui/icons-material/MoreVertRounded'
import PersonRoundedIcon from '@mui/icons-material/PersonRounded'
import PlayArrowRoundedIcon from '@mui/icons-material/PlayArrowRounded'
import { Box, Card, CardContent, Checkbox, IconButton, Rating, Tooltip, Typography } from '@mui/material'
import { alpha } from '@mui/material/styles'
import { Children, memo, useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type MouseEvent, type ReactNode } from 'react'
import { SmartImage } from '@/components/SmartImage'
import { useMobileLayout } from '@/hooks/useMobileLayout'
import { movieWallCompactCard, movieWallGridGap, movieWallGridTemplate } from '@/components/workspace/movieWallGrid'
import { movieWallPageCapacity } from '@/components/workspace/movieWallPageCapacity'
import { defaultMovieWallDisplay, movieWallAspectRatio, type MovieWallDisplaySettings } from '@/components/workspace/movieWallDisplay'
import type { CoverCrop, MediaItem } from '@/types/media'
import { coverCropForMovie, getCachedCoverCrop, invalidateCoverCrop, subscribeCoverCropUpdate, type CoverCropBatchScope } from '@/services/coverCropBatch'
import { movieWallDiagnostic } from '@/components/workspace/movieWallDiagnostics'
import { formatBytes } from '@/utils/format'

const isRecent = (value: string) => {
  if (!value) return false
  const time = new Date(value).getTime()
  return Number.isFinite(time) && Date.now() - time < 30 * 24 * 60 * 60 * 1000
}

const BADGE_BASE_HEIGHT = 18
const BADGE_BASE_FONT_SIZE = 9.5
const BADGE_DARK_GLASS_BG = 'rgba(10, 14, 22, 0.50)'
const BADGE_DARK_GLASS_BORDER = '1px solid rgba(255, 255, 255, 0.12)'
const BADGE_DARK_GLASS_TEXT = 'rgba(241, 245, 249, 0.90)'

function computeOverlayBadgeMetrics(cardScale: number, isMobile: boolean) {
  const factor = isMobile
    ? 0.84
    : cardScale <= 100
      ? 1 - (100 - cardScale) * 0.0073
      : 1 + (cardScale - 100) * 0.0044
  return {
    height: +(BADGE_BASE_HEIGHT * factor).toFixed(1),
    fontSize: +(Math.max(7.6, BADGE_BASE_FONT_SIZE * factor)).toFixed(1),
    px: +(Math.max(3.5, 5 * factor)).toFixed(1),
    radius: +(Math.max(3.5, 4.5 * factor)).toFixed(1),
    gap: +(Math.max(2, 3 * factor)).toFixed(1),
    dotGap: +(Math.max(2.5, 3.5 * factor)).toFixed(1),
    dotSize: +(Math.max(3.8, 5 * factor)).toFixed(1),
    inset: +(Math.max(4, 5.5 * factor)).toFixed(1),
    iconSize: +(Math.max(9, 10.5 * factor)).toFixed(1),
  }
}

type OverlayBadgeMetrics = ReturnType<typeof computeOverlayBadgeMetrics>

function OverlayBadge({
  label,
  dotColor,
  borderColor,
  icon,
  metrics,
}: {
  label: string
  dotColor?: string
  borderColor?: string
  icon?: ReactNode
  metrics: OverlayBadgeMetrics
}) {
  return (
    <Box
      component="span"
      sx={{
        height: `${metrics.height}px`,
        px: `${metrics.px}px`,
        borderRadius: `${metrics.radius}px`,
        fontSize: `${metrics.fontSize}px`,
        fontWeight: 500,
        lineHeight: 1,
        display: 'inline-flex',
        alignItems: 'center',
        gap: `${metrics.dotGap}px`,
        bgcolor: BADGE_DARK_GLASS_BG,
        border: borderColor ? `1px solid ${borderColor}` : BADGE_DARK_GLASS_BORDER,
        color: BADGE_DARK_GLASS_TEXT,
        whiteSpace: 'nowrap',
        userSelect: 'none',
      }}
    >
      {icon}
      {!icon && dotColor && (
        <Box
          component="span"
          aria-hidden="true"
          sx={{
            width: `${metrics.dotSize}px`,
            height: `${metrics.dotSize}px`,
            borderRadius: '50%',
            bgcolor: dotColor,
            flexShrink: 0,
          }}
        />
      )}
      {label}
    </Box>
  )
}

function originalPosterUrl(url: string) {
  try {
    const parsed = new URL(url, typeof window === 'undefined' ? 'http://localhost' : window.location.href)
    parsed.searchParams.set('variant', 'original')
    parsed.searchParams.set('source', 'poster')
    parsed.searchParams.delete('ticket')
    return parsed.toString()
  } catch {
    return url
  }
}

function resolveDisplayCoverUrl(url: string | undefined, wallImageSource: MovieWallDisplaySettings['wallImageSource']) {
  if (!url) return url
  try {
    const parsed = new URL(url, typeof window === 'undefined' ? 'http://localhost' : window.location.href)
    const currentSource = parsed.searchParams.get('source')
    const currentVariant = parsed.searchParams.get('variant')
    if (currentSource === wallImageSource && (wallImageSource !== 'fanart' || currentVariant === 'original')) return url
    if (!parsed.pathname.includes('/images/')) return url
    parsed.searchParams.set('source', wallImageSource)
    if (wallImageSource === 'fanart') {
      parsed.searchParams.set('variant', 'original')
    }
    parsed.searchParams.delete('ticket')
    return parsed.toString()
  } catch {
    return url
  }
}

export function MediaCardGrid({ children, display = defaultMovieWallDisplay, onPageCapacityChange, measureOnly = false, diagnostic = movieWallDiagnostic }: { children?: ReactNode; display?: MovieWallDisplaySettings; onPageCapacityChange?: (capacity: number) => void; measureOnly?: boolean; diagnostic?: typeof movieWallDiagnostic }) {
  const gridRef = useRef<HTMLDivElement>(null)
  const hasItems = measureOnly || Children.count(children) > 0
  const cardScale = display.cardScale ?? 100
  useLayoutEffect(() => {
    const grid = gridRef.current
    if (!grid || !onPageCapacityChange || !hasItems) return
    let lastWidth = -1
    let lastViewportHeight = -1
    let lastCardHeight = -1
    const aspectRatio = display.posterOrientation === 'landscape' ? (2 / 3) : (3 / 2)
    const estimatedFooterHeight = display.posterOrientation === 'landscape' ? 56 : 82
    const updateCapacity = () => {
      const currentWidth = grid.clientWidth
      const currentViewportHeight = window.innerHeight
      const card = grid.firstElementChild as HTMLElement | null
      diagnostic('MOVIEWALL_RESIZE_OBSERVER_CALLBACK', { target: 'grid', width: grid.clientWidth, height: grid.clientHeight })
      if (!card) return
      const styles = window.getComputedStyle(grid)
      const gap = Number.parseFloat(styles.columnGap) || 0
      const rowGap = Number.parseFloat(styles.rowGap) || gap
      const gridRect = grid.getBoundingClientRect()
      const cardRect = card.getBoundingClientRect()
      const nominalCardHeight = !measureOnly && cardRect.height > 40
        ? cardRect.height
        : (cardRect.width > 0 ? cardRect.width * aspectRatio + estimatedFooterHeight : cardRect.height)
      if (Math.abs(currentWidth - lastWidth) < 1
        && Math.abs(currentViewportHeight - lastViewportHeight) < 1
        && Math.abs(nominalCardHeight - lastCardHeight) < 2) return
      const main = grid.closest('main')
      const scrollTop = main ? main.scrollTop : window.scrollY
      const stableTop = Math.max(0, gridRect.top + scrollTop)
      // When scrolled down to the bottom of a paginated wall, the page header scrolls off-screen
      // and only the sticky filter bar remains (~96px). Cap containerTop so compact small-scale
      // cards fill the full viewport without leaving an empty bottom void.
      const effectiveTop = Math.min(stableTop, 96)
      diagnostic('MOVIEWALL_MEASURE_EFFECT_ENTER', { containerRef: true, measureCardRef: true, containerClientWidth: grid.clientWidth, containerClientHeight: grid.clientHeight, containerRect: { width: gridRect.width, height: gridRect.height }, cardClientWidth: card.clientWidth, cardClientHeight: card.clientHeight, cardRect: { width: cardRect.width, height: nominalCardHeight } })
      const capacity = movieWallPageCapacity({
        containerWidth: gridRect.width, cardWidth: cardRect.width, cardHeight: nominalCardHeight,
        containerTop: effectiveTop, viewportHeight: currentViewportHeight, columnGap: gap,
        rowGap,
      })
      diagnostic('MOVIEWALL_CAPACITY_INPUT', { containerWidth: gridRect.width, containerHeight: gridRect.height, cardWidth: cardRect.width, cardHeight: nominalCardHeight, gap, rowGap, containerTop: effectiveTop, viewportHeight: currentViewportHeight })
      if (capacity === undefined) diagnostic('MOVIEWALL_CAPACITY_UNDEFINED', { reasons: { containerWidth: gridRect.width <= 0, containerHeight: gridRect.height <= 0, cardWidth: cardRect.width <= 0, cardHeight: nominalCardHeight <= 0 } })
      else {
        lastWidth = currentWidth
        lastViewportHeight = currentViewportHeight
        lastCardHeight = nominalCardHeight
        diagnostic('MOVIEWALL_CAPACITY_RESULT', { capacity })
        onPageCapacityChange(capacity)
      }
    }
    const observer = new ResizeObserver(updateCapacity)
    diagnostic('MOVIEWALL_RESIZE_OBSERVER_CREATE', { width: grid.clientWidth, height: grid.clientHeight })
    observer.observe(grid)
    window.addEventListener('resize', updateCapacity)
    updateCapacity()
    return () => { observer.disconnect(); diagnostic('MOVIEWALL_RESIZE_OBSERVER_DISCONNECT'); window.removeEventListener('resize', updateCapacity) }
  }, [hasItems, display.posterOrientation, display.posterSize, cardScale, onPageCapacityChange, measureOnly])

  return <Box ref={gridRef} sx={{
    display: 'grid',
    gridTemplateColumns: {
      xs: display.posterOrientation === 'portrait' ? 'repeat(3, minmax(0, 1fr))' : 'repeat(2, minmax(0, 1fr))',
      sm: movieWallGridTemplate(display.posterOrientation, display.posterSize, cardScale),
    },
    gap: { xs: 0.75, md: movieWallGridGap(cardScale) },
    alignItems: 'stretch',
    minWidth: 0,
    width: '100%',
  }}>{measureOnly ? <Box aria-hidden sx={{ width: '100%', '&::before': { content: '""', display: 'block', aspectRatio: movieWallAspectRatio[display.posterOrientation] }, '&::after': { content: '""', display: 'block', height: display.posterOrientation === 'landscape' ? 56 : 82 } }} /> : children}</Box>
}

const isInteractiveCardControl = (target: EventTarget | null) =>
  Boolean((target as HTMLElement | null)?.closest('button, input, [role="checkbox"], .MuiRating-root, .media-play'))

const formatCoverPosition = (crop?: CoverCrop | null) =>
  crop ? `${(crop.focusX * 100).toFixed(2)}% ${(crop.focusY * 100).toFixed(2)}%` : '50% 50%'

export const MediaCard = memo(function MediaCard({ item, display = defaultMovieWallDisplay, onPlay, onOpen, selected, onSelect, onRatingClick, onContextMenu, coverCropScope }: { item: MediaItem; display?: MovieWallDisplaySettings; onPlay: (item: MediaItem) => void; onOpen?: (item: MediaItem) => void; selected?: boolean; onSelect?: (item: MediaItem, selected: boolean) => void; onRatingClick?: (item: MediaItem, value: number | null) => void; onContextMenu?: (event: MouseEvent, item: MediaItem) => void; coverCropScope?: CoverCropBatchScope }) {
  const { isMobile } = useMobileLayout()
  const resolvedSourceCoverUrl = useMemo(
    () => resolveDisplayCoverUrl(item.coverUrl, display.wallImageSource),
    [display.wallImageSource, item.coverUrl],
  )
  const [coverFailed, setCoverFailed] = useState(false)
  const [coverUrl, setCoverUrl] = useState(resolvedSourceCoverUrl)
  const [coverFallback, setCoverFallback] = useState(false)
  const [coverPosition, setCoverPosition] = useState(() => formatCoverPosition(item.coverCrop ?? getCachedCoverCrop(item.dataId)))
  const [animateCrop, setAnimateCrop] = useState(false)
  const coverVisible = useRef(false)
  const coverScopeRef = useRef<CoverCropBatchScope | undefined>(coverCropScope)
  const prevCoverRef = useRef({ id: item.dataId, url: resolvedSourceCoverUrl })
  const pointerDownOnControlRef = useRef(false)
  if (import.meta.env.DEV) console.debug('[MediaCard] Render Start', { id: item.dataId, code: item.code })
  useEffect(() => {
    setCoverFailed(false)
    setCoverFallback(false)
    setCoverUrl(resolvedSourceCoverUrl)
  }, [resolvedSourceCoverUrl])
  useEffect(() => {
    const coverChanged = prevCoverRef.current.id === item.dataId && prevCoverRef.current.url !== resolvedSourceCoverUrl
    prevCoverRef.current = { id: item.dataId, url: resolvedSourceCoverUrl }
    if (coverChanged && !item.coverCrop) {
      invalidateCoverCrop(item.dataId)
      coverVisible.current = false
    }
    setAnimateCrop(false)
    setCoverPosition(formatCoverPosition(item.coverCrop ?? getCachedCoverCrop(item.dataId)))
  }, [item.coverCrop, item.dataId, resolvedSourceCoverUrl])
  const resolveCoverFocus = useCallback((animate = false) => coverCropForMovie(item.dataId, coverCropScope)
    .then(crop => {
      setAnimateCrop(animate)
      setCoverPosition(formatCoverPosition(crop))
    })
    .catch(() => undefined), [coverCropScope, item.dataId])
  const handleCoverVisible = useCallback(() => {
    if (coverScopeRef.current !== coverCropScope) {
      coverScopeRef.current = coverCropScope
      coverVisible.current = false
    }
    if (coverVisible.current) return
    coverVisible.current = true
    if (item.coverCrop || getCachedCoverCrop(item.dataId)) return
    void resolveCoverFocus(false)
  }, [coverCropScope, item.coverCrop, item.dataId, resolveCoverFocus])
  useEffect(() => { coverVisible.current = false }, [coverUrl, item.dataId])
  useEffect(() => {
    return subscribeCoverCropUpdate(item.dataId, (crop) => {
      if (crop) {
        setAnimateCrop(true)
        setCoverPosition(formatCoverPosition(crop))
        return
      }
      if (coverVisible.current) {
        invalidateCoverCrop(item.dataId)
        void resolveCoverFocus(true)
      }
    })
  }, [coverCropScope, item.dataId, resolveCoverFocus])
  const handleCoverError = useCallback(() => {
    if (!coverFallback && item.coverUrl) {
      const fallback = originalPosterUrl(item.coverUrl)
      if (fallback !== coverUrl) {
        setCoverFallback(true)
        setCoverUrl(fallback)
        return
      }
    }
    setCoverFailed(true)
  }, [coverFallback, coverUrl, item.coverUrl])
  const recent = isRecent(item.importedAt)
  const cardScale = display.cardScale ?? 100
  const compact = movieWallCompactCard(cardScale)
  const badgeMetrics = useMemo(() => computeOverlayBadgeMetrics(cardScale, isMobile), [cardScale, isMobile])
  const isCollection = Boolean(item.isFolderCollection)
  const isStandardLibrary = !item.libraryType || item.libraryType === 'Standard'
  const metadataStatus = item.metadataStatus
  const showCardBadges = display.showCardBadges !== false
  const showCardActors = display.showCardActors !== false
  const actorText = !isCollection && showCardActors && item.actors?.trim() ? item.actors.trim() : ''
  const hasStorageBadge = !isCollection && Boolean(item.storageType) && item.storageType !== 'local'
  const hasMultiFiles = !isCollection && ((item.fileCount ?? 1) > 1 || (item.segmentCount ?? 0) > 1)
  const showMetadataStatusBadge = !isCollection && !isMobile && isStandardLibrary && metadataStatus.state !== 'complete'
  const specMosaic = !isCollection && showCardBadges
    && (item.mosaicEdition === '无码' || item.mosaicEdition === '破解')
    ? item.mosaicEdition
    : null
  const specSub = !isCollection && showCardBadges && Boolean(item.hasChineseSubtitle)
  const specRes = !isCollection && showCardBadges && item.resolutionLabel?.trim()
    ? item.resolutionLabel.trim()
    : null
  const hasAnyBottomOverlayBadge = hasStorageBadge
    || isCollection
    || Boolean(specMosaic)
    || specSub
    || Boolean(specRes)
    || (!isCollection && recent)
    || showMetadataStatusBadge
    || hasMultiFiles
  const displayTitle = item.title && !item.title.includes('\uFFFD') ? item.title : ''
  const primaryText = isCollection
    ? (displayTitle || item.folderPath || item.code || `合集 ${item.dataId}`)
    : (item.code || displayTitle || `影片 ${item.dataId}`)
  const secondaryTitle = isCollection
    ? `${item.folderSubfolderCount ? `${item.folderSubfolderCount} 个子目录 · ` : ''}${item.folderLibraryName || '文件夹合集'}`
    : (displayTitle && displayTitle !== item.code ? displayTitle : '')
  const episodeCount = item.folderItemCount ?? item.fileCount ?? 0
  const metadataStatusTooltip = metadataStatus.state === 'partial' && metadataStatus.missingItems.length > 0
    ? `${metadataStatus.label}：${metadataStatus.missingItems.join('、')}`
    : metadataStatus.label
  return (
    <Card data-lmm-movie-card role={onOpen ? 'button' : undefined} tabIndex={onOpen ? 0 : undefined} onContextMenu={(event) => { if (!isCollection) onContextMenu?.(event, item) }} onKeyDown={(event) => { if (event.target !== event.currentTarget) return; if (onOpen && (event.key === 'Enter' || event.key === ' ')) { event.preventDefault(); onOpen(item) } }}
      onPointerDown={(event) => { pointerDownOnControlRef.current = isInteractiveCardControl(event.target) }}
      data-card-scale={display.cardScale ?? 100}
      onClick={(event) => {
        const startedOnControl = pointerDownOnControlRef.current
        pointerDownOnControlRef.current = false
        if (startedOnControl || event.defaultPrevented || isInteractiveCardControl(event.target)) return
        if (onOpen) onOpen(item)
      }} sx={{ overflow: 'hidden', minWidth: 0, height: '100%', display: 'flex', flexDirection: 'column', cursor: onOpen ? 'pointer' : 'default', position: 'relative', borderRadius: compact ? 1.75 : 2.25, borderColor: selected && !isCollection ? 'primary.main' : undefined,
        contentVisibility: 'auto', containIntrinsicSize: `auto ${display.posterOrientation === 'landscape' ? 330 : 390}px`,
        transition: 'transform .24s cubic-bezier(.2,.8,.2,1), border-color .22s ease, box-shadow .24s ease',
        ...(!isMobile && onOpen ? {
          '@media (hover: hover) and (pointer: fine)': {
            '&:hover': { transform: 'translateY(-6px) scale(1.01)', borderColor: 'primary.main', boxShadow: (theme) => `0 20px 42px ${alpha(theme.palette.common.black, theme.palette.mode === 'dark' ? .52 : .16)}` },
            '&:hover .media-play': { opacity: 1 },
            '&:hover .media-image': { transform: 'scale(1.05)' },
            '&:hover .media-vignette': { opacity: 1 },
          },
        } : undefined),
        '@media (prefers-reduced-motion: reduce)': { transition: 'none', '& .media-image, & .media-play, & .media-vignette': { transition: 'none' } } }}>
      <Box sx={{ position: 'relative', aspectRatio: movieWallAspectRatio[display.posterOrientation], bgcolor: 'action.hover', overflow: 'hidden' }}>
        {coverUrl && !coverFailed ? (
          <Box className="media-image" sx={{ position: 'absolute', inset: 0, transition: 'transform .38s cubic-bezier(.2,.8,.2,1)' }}>
            <SmartImage src={coverUrl} alt={primaryText} position={display.posterOrientation === 'landscape' ? '50% 50%' : coverPosition} animatePosition={display.posterOrientation === 'landscape' ? false : animateCrop} onVisible={handleCoverVisible} onError={handleCoverError}/>
          </Box>
        ) : (
          <Box sx={{ height: '100%', display: 'flex', flexDirection: 'column', alignItems: 'center', justifyContent: 'center', gap: 0.75, color: 'text.disabled', px: 1.5, textAlign: 'center', bgcolor: 'action.hover' }}>
            {isCollection && <FolderRoundedIcon sx={{ fontSize: isMobile ? 28 : 42, opacity: 0.45 }}/>}
            <Typography variant="caption" color="inherit">{isCollection ? '暂无封面' : '暂无海报'}</Typography>
          </Box>
        )}
        {hasAnyBottomOverlayBadge && (
          <Box
            aria-hidden="true"
            sx={{
              position: 'absolute',
              left: 0,
              right: 0,
              bottom: 0,
              height: '32%',
              background: 'linear-gradient(180deg, rgba(6,8,14,0) 0%, rgba(6,8,14,0.16) 52%, rgba(6,8,14,0.54) 100%)',
              pointerEvents: 'none',
              zIndex: 1,
            }}
          />
        )}
        {!isMobile && <Box className="media-vignette" aria-hidden="true" sx={{ position: 'absolute', inset: 0, zIndex: 1, pointerEvents: 'none', opacity: 0, transition: 'opacity .24s ease', background: 'linear-gradient(180deg, rgba(6,8,14,.14) 0%, rgba(6,8,14,0) 42%, rgba(6,8,14,.58) 100%)' }}/>}
        {onSelect && !isCollection && (
          <Checkbox
            checked={Boolean(selected)}
            onClick={(event) => event.stopPropagation()}
            onChange={(_, checked) => onSelect(item, checked)}
            slotProps={{ input: { 'aria-label': `选择 ${primaryText}` } }}
            sx={{ position: 'absolute', top: isMobile ? 4 : 5, left: isMobile ? 4 : 5, zIndex: 3, p: isMobile ? .25 : .5, bgcolor: 'rgba(10,13,20,.78)', borderRadius: 1.5, color: 'common.white', '&.Mui-checked': { color: 'primary.light' } }}
          />
        )}
        {hasAnyBottomOverlayBadge && (
          <Box
            data-lmm-card-bottom-badges="1"
            sx={{
              position: 'absolute',
              zIndex: 2,
              bottom: `${badgeMetrics.inset}px`,
              left: `${badgeMetrics.inset}px`,
              right: isMobile ? 34 : `${badgeMetrics.inset}px`,
              display: 'flex',
              flexWrap: 'wrap-reverse',
              alignItems: 'center',
              alignContent: 'flex-end',
              justifyContent: isMobile ? 'flex-start' : 'center',
              gap: `${badgeMetrics.gap}px`,
              pointerEvents: 'none',
              '& > *': { pointerEvents: 'auto', flexShrink: 0 },
            }}
          >
            {hasStorageBadge && (
              <Tooltip title={item.storageType === 'cloud_mount' ? '网盘挂载' : '远程网盘'}>
                <Box sx={{
                  width: `${badgeMetrics.height}px`,
                  height: `${badgeMetrics.height}px`,
                  borderRadius: `${badgeMetrics.radius}px`,
                  display: 'grid',
                  placeItems: 'center',
                  bgcolor: BADGE_DARK_GLASS_BG,
                  color: BADGE_DARK_GLASS_TEXT,
                  border: BADGE_DARK_GLASS_BORDER,
                }}>
                  {item.storageType === 'cloud_mount'
                    ? <StorageRoundedIcon sx={{ fontSize: `${badgeMetrics.iconSize}px` }}/>
                    : <CloudQueueRoundedIcon sx={{ fontSize: `${badgeMetrics.iconSize}px`, color: '#a5f3fc' }}/>}
                </Box>
              </Tooltip>
            )}
            {isCollection && (
              <OverlayBadge
                label={isMobile ? `${episodeCount}集` : `合集 · ${episodeCount} 集`}
                icon={isMobile ? undefined : <CollectionsBookmarkRoundedIcon sx={{ fontSize: `${badgeMetrics.iconSize}px`, color: '#2dd4bf', flexShrink: 0 }}/>}
                dotColor={isMobile ? '#2dd4bf' : undefined}
                metrics={badgeMetrics}
              />
            )}
            {specMosaic === '无码' && (
              <OverlayBadge label="无码" dotColor="#fb7185" metrics={badgeMetrics} />
            )}
            {specMosaic === '破解' && (
              <OverlayBadge label="破解" dotColor="#c084fc" metrics={badgeMetrics} />
            )}
            {specSub && (
              <OverlayBadge label="中字" dotColor="#fbbf24" metrics={badgeMetrics} />
            )}
            {specRes && (
              <OverlayBadge
                label={specRes}
                dotColor={specRes === '4K' ? '#fde047' : specRes === '2K' ? '#38bdf8' : undefined}
                metrics={badgeMetrics}
              />
            )}
            {!isCollection && recent && (
              <OverlayBadge label={isMobile ? '新' : '新加入'} dotColor="#34d399" metrics={badgeMetrics} />
            )}
            {showMetadataStatusBadge && (
              <Tooltip title={metadataStatusTooltip}>
                <Box component="span" sx={{ display: 'inline-flex' }}>
                  <OverlayBadge
                    label={metadataStatus.label}
                    dotColor={metadataStatus.state === 'partial' ? '#fbbf24' : '#94a3b8'}
                    borderColor={metadataStatus.state === 'partial' ? 'rgba(251, 191, 36, 0.30)' : undefined}
                    metrics={badgeMetrics}
                  />
                </Box>
              </Tooltip>
            )}
            {hasMultiFiles && (
              <OverlayBadge
                label={(item.segmentCount ?? 0) > 1 ? (isMobile ? `${item.segmentCount}段` : `${item.segmentCount} 个分段`) : (isMobile ? `${item.fileCount ?? 0}文件` : `${item.fileCount ?? 0} 个文件`)}
                metrics={badgeMetrics}
              />
            )}
          </Box>
        )}
        {onContextMenu && isMobile && !isCollection && (
          <IconButton
            size="small"
            aria-label="更多操作"
            onClick={(event) => { event.stopPropagation(); onContextMenu(event, item) }}
            onDoubleClick={(event) => event.stopPropagation()}
            sx={{ position: 'absolute', top: 4, right: 4, zIndex: 2, width: 24, height: 24, bgcolor: 'rgba(10,13,20,.72)', color: 'common.white', '&:hover': { bgcolor: 'rgba(10,13,20,.9)' } }}
          >
            <MoreVertRoundedIcon sx={{ fontSize: 15 }}/>
          </IconButton>
        )}
        <Box
          sx={
            isMobile
              ? { position: 'absolute', zIndex: 3, right: 5, bottom: 5, pointerEvents: 'none' }
              : { position: 'absolute', inset: 0, zIndex: 3, display: 'flex', alignItems: 'center', justifyContent: 'center', pointerEvents: 'none' }
          }
        >
          <Tooltip title={isCollection ? '播放首集' : '播放'} disableInteractive slotProps={{ popper: { sx: { pointerEvents: 'none' } } }}>
            <IconButton
              className="media-play"
              onPointerDown={(event) => event.stopPropagation()}
              onMouseDown={(event) => event.stopPropagation()}
              onClick={(event) => { event.preventDefault(); event.stopPropagation(); onPlay(item) }}
              onDoubleClick={(event) => event.stopPropagation()}
              color="primary"
              sx={{
                pointerEvents: 'auto',
                opacity: isMobile ? 1 : 0,
                transition: 'opacity .22s ease, background-color .18s ease, box-shadow .2s ease, scale .14s cubic-bezier(.2,.8,.2,1)',
                bgcolor: 'rgba(15,23,42,.82)',
                border: '1px solid rgba(255,255,255,.26)',
                color: 'common.white',
                width: isMobile ? 28 : 48,
                height: isMobile ? 28 : 48,
                boxShadow: '0 8px 22px rgba(0,0,0,.38)',
                '&:hover': { bgcolor: 'primary.main', borderColor: 'primary.light', color: 'primary.contrastText', boxShadow: '0 10px 26px rgba(0,0,0,.48)' },
              }}
            >
              <PlayArrowRoundedIcon sx={{ fontSize: isMobile ? 16 : 26 }} />
            </IconButton>
          </Tooltip>
        </Box>
      </Box>
      <CardContent sx={isMobile
        ? { p: compact ? 0.4 : 0.55, flex: '1 1 auto', display: 'flex', flexDirection: 'column', '&:last-child': { pb: compact ? 0.45 : 0.6 } }
        : display.posterOrientation === 'landscape'
          ? { px: compact ? 0.85 : 1.15, pt: compact ? 0.55 : 0.7, pb: compact ? 0.5 : 0.65, flex: '1 1 auto', display: 'flex', flexDirection: 'column', gap: 0.3, '&:last-child': { pb: compact ? 0.5 : 0.65 } }
          : { px: compact ? 0.65 : 1, pt: compact ? 0.45 : 0.65, pb: compact ? 0.5 : 0.65, flex: '1 1 auto', display: 'flex', flexDirection: 'column', '&:last-child': { pb: compact ? 0.5 : 0.65 } }}>
        {!isMobile && display.posterOrientation === 'landscape' ? (
          (() => {
            const hasDistinctCode = !isCollection && Boolean(item.code) && item.code !== displayTitle
            const landscapeRow1Left = isCollection
              ? (item.importedAt?.slice(0, 10) || '日期未知')
              : (item.releaseDate?.slice(0, 10) || item.importedAt?.slice(0, 10) || '日期未知')
            const landscapeRow1Center = isCollection
              ? primaryText
              : (hasDistinctCode ? item.code : (displayTitle || item.code || `影片 ${item.dataId}`))
            const landscapeRow2Text = isCollection
              ? ([
                  item.folderTotalBytes ? formatBytes(item.folderTotalBytes) : '',
                  item.folderSubfolderCount
                    ? `${item.folderSubfolderCount} 个子目录`
                    : (item.folderLibraryName || '文件夹合集'),
                ].filter(Boolean).join(' · ') || '\u00A0')
              : (hasDistinctCode
                  ? (secondaryTitle || '\u00A0')
                  : (item.fileSizeBytes ? formatBytes(item.fileSizeBytes) : '\u00A0'))
            return <>
              <Box
                data-lmm-landscape-row1="1"
                sx={{
                  display: 'grid',
                  gridTemplateColumns: 'auto minmax(0, 1fr) auto',
                  alignItems: 'center',
                  columnGap: 0.75,
                  minWidth: 0,
                }}
              >
                <Typography
                  variant="caption"
                  color="text.secondary"
                  noWrap
                  sx={{
                    fontSize: compact ? '0.68rem' : '0.73rem',
                    lineHeight: 1.25,
                    fontVariantNumeric: 'tabular-nums',
                  }}
                >
                  {landscapeRow1Left}
                </Typography>
                <Tooltip title={landscapeRow1Center} placement="top">
                  <Typography
                    align="center"
                    noWrap
                    sx={{
                      fontWeight: 850,
                      fontSize: compact ? '0.82rem' : '0.9rem',
                      lineHeight: 1.25,
                      minWidth: 0,
                    }}
                  >
                    {landscapeRow1Center}
                  </Typography>
                </Tooltip>
                <Box
                  onClick={(event) => event.stopPropagation()}
                  onDoubleClick={(event) => event.stopPropagation()}
                  sx={{ display: 'inline-flex', alignItems: 'center', justifySelf: 'end', flexShrink: 0 }}
                >
                  <Tooltip title={onRatingClick && !isCollection ? '收藏评分：点击 1–5 星自动加入「我的收藏」' : ''}>
                    <Box sx={{ display: 'inline-flex' }}>
                      <Rating
                        size="small"
                        readOnly={!onRatingClick || isCollection}
                        value={Math.max(0, Math.min(5, item.grade))}
                        onChange={(_, value) => onRatingClick?.(item, value)}
                        sx={{ display: 'flex', '& .MuiRating-icon': { mx: .02, fontSize: compact ? '0.9rem' : '1rem' } }}
                      />
                    </Box>
                  </Tooltip>
                </Box>
              </Box>
              {actorText ? (
                <Box
                  data-lmm-landscape-row2="1"
                  sx={{
                    display: 'flex',
                    alignItems: 'center',
                    justifyContent: 'space-between',
                    gap: 1,
                    mt: 'auto',
                    minWidth: 0,
                  }}
                >
                  <Tooltip title={landscapeRow2Text.trim() || primaryText} placement="top">
                    <Typography
                      variant="caption"
                      color="text.secondary"
                      align="left"
                      noWrap
                      sx={{
                        flex: '1 1 auto',
                        minWidth: 0,
                        fontWeight: 400,
                        fontSize: compact ? '0.72rem' : '0.78rem',
                        lineHeight: 1.3,
                      }}
                    >
                      {landscapeRow2Text}
                    </Typography>
                  </Tooltip>
                  <Tooltip title={actorText} placement="top">
                    <Box
                      sx={{
                        display: 'inline-flex',
                        alignItems: 'center',
                        gap: 0.35,
                        color: 'primary.main',
                        fontWeight: 700,
                        fontSize: compact ? '0.68rem' : '0.72rem',
                        lineHeight: 1.3,
                        flexShrink: 0,
                        maxWidth: '44%',
                        minWidth: 0,
                        overflow: 'hidden',
                      }}
                    >
                      <PersonRoundedIcon sx={{ fontSize: 12, flexShrink: 0, opacity: 0.88 }} />
                      <Box component="span" sx={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                        {actorText}
                      </Box>
                    </Box>
                  </Tooltip>
                </Box>
              ) : (
                <Tooltip title={landscapeRow2Text.trim() || primaryText} placement="top">
                  <Typography
                    data-lmm-landscape-row2="1"
                    variant="caption"
                    color="text.secondary"
                    align="center"
                    noWrap
                    sx={{
                      display: 'block',
                      width: '100%',
                      fontWeight: 400,
                      fontSize: compact ? '0.72rem' : '0.78rem',
                      lineHeight: 1.3,
                      mt: 'auto',
                    }}
                  >
                    {landscapeRow2Text}
                  </Typography>
                </Tooltip>
              )}
            </>
          })()
        ) : (
          <>
            <Tooltip title={primaryText} placement="top"><Typography align="center" noWrap sx={isMobile ? { fontWeight: 700, fontSize: compact ? '0.68rem' : '0.74rem', lineHeight: 1.25, height: compact ? 15 : 16 } : { fontWeight: 800, fontSize: compact ? '0.8rem' : '0.94rem', lineHeight: 1.25, height: compact ? 17 : 19 }}>{isCollection ? primaryText : (item.code || `#${item.dataId}`)}</Typography></Tooltip>
            <Tooltip title={secondaryTitle || primaryText} placement="top"><Typography variant="caption" color="text.secondary" noWrap align="center" sx={{ display: 'block', mt: .1, height: isMobile ? 14 : 15, ...(isMobile ? { fontSize: '0.65rem', lineHeight: 1.2 } : { lineHeight: 1.25 }) }}>{secondaryTitle || '\u00A0'}</Typography></Tooltip>
            {isMobile ? (
              <Box sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 0.35, mt: .2, px: .1, height: 16, minWidth: 0 }}>
                {(() => {
                  const rawMobileDate = isCollection
                    ? (item.importedAt?.slice(0, 10) || '文件夹合集')
                    : (item.releaseDate?.slice(0, 10) || item.importedAt?.slice(0, 10) || '日期未知')
                  const mobileDateText = actorText && rawMobileDate.length === 10 && rawMobileDate[4] === '-'
                    ? rawMobileDate.slice(5)
                    : rawMobileDate
                  return (
                    <>
                      <Typography variant="caption" color="text.secondary" noWrap sx={{ fontSize: '0.64rem', flexShrink: 0, fontVariantNumeric: 'tabular-nums' }}>
                        {mobileDateText}
                      </Typography>
                      {actorText && (
                        <Typography variant="caption" noWrap sx={{ fontSize: '0.63rem', fontWeight: 700, color: 'primary.main', minWidth: 0, flex: '1 1 auto', textAlign: 'center' }}>
                          {actorText}
                        </Typography>
                      )}
                      {item.grade > 0 && (
                        <Typography variant="caption" sx={{ fontWeight: 750, color: 'warning.main', fontSize: '0.66rem', flexShrink: 0 }}>
                          {actorText ? `★${item.grade}` : `★ ${item.grade}`}
                        </Typography>
                      )}
                    </>
                  )
                })()}
              </Box>
            ) : (
              <Box sx={{ mt: 'auto' }}>
                {(() => {
                  const portraitDateText = isCollection
                    ? `${item.importedAt?.slice(0, 10) || '日期未知'}${item.folderTotalBytes ? ` · ${formatBytes(item.folderTotalBytes)}` : ''}`
                    : (item.releaseDate?.slice(0, 10) || item.importedAt?.slice(0, 10) || '日期未知')
                  return actorText ? (
                    <Box sx={{ display: 'flex', alignItems: 'center', justifyContent: 'center', gap: 0.5, mt: .2, height: 17, minWidth: 0 }}>
                      <Typography variant="body2" color="text.secondary" noWrap sx={{ fontSize: compact ? '0.72rem' : '0.78rem', lineHeight: 1.25, flexShrink: 0, fontVariantNumeric: 'tabular-nums' }}>
                        {portraitDateText}
                      </Typography>
                      <Typography variant="body2" color="text.disabled" sx={{ fontSize: compact ? '0.72rem' : '0.78rem', lineHeight: 1.25, flexShrink: 0 }}>·</Typography>
                      <Tooltip title={actorText} placement="top">
                        <Box sx={{ display: 'inline-flex', alignItems: 'center', gap: 0.3, color: 'primary.main', fontWeight: 700, fontSize: compact ? '0.7rem' : '0.76rem', lineHeight: 1.25, minWidth: 0, overflow: 'hidden' }}>
                          <PersonRoundedIcon sx={{ fontSize: 12, flexShrink: 0, opacity: 0.88 }} />
                          <Box component="span" sx={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                            {actorText}
                          </Box>
                        </Box>
                      </Tooltip>
                    </Box>
                  ) : (
                    <Typography variant="body2" color="text.secondary" noWrap align="center" sx={{ mt: .2, fontSize: compact ? '0.72rem' : '0.78rem', lineHeight: 1.25, height: 17, fontVariantNumeric: 'tabular-nums' }}>
                      {portraitDateText}
                    </Typography>
                  )
                })()}
                <Box onClick={(event) => event.stopPropagation()} onDoubleClick={(event) => event.stopPropagation()} sx={{ display: 'flex', justifyContent: 'center', height: compact ? 20 : 23 }}>
                  <Tooltip title={onRatingClick && !isCollection ? '收藏评分：点击 1–5 星自动加入「我的收藏」' : ''}>
                    <Box sx={{ display: 'inline-flex' }}>
                      <Rating size="medium" readOnly={!onRatingClick || isCollection} value={Math.max(0, Math.min(5, item.grade))} onChange={(_, value) => onRatingClick?.(item, value)} sx={{ mt: .2, display: 'flex', '& .MuiRating-icon': { mx: .05, fontSize: compact ? '1rem' : '1.15rem' } }} />
                    </Box>
                  </Tooltip>
                </Box>
              </Box>
            )}
          </>
        )}
      </CardContent>
    </Card>
  )
})

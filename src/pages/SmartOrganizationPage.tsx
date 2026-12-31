import BlockRoundedIcon from '@mui/icons-material/BlockRounded'
import BrokenImageRoundedIcon from '@mui/icons-material/BrokenImageRounded'
import BuildRoundedIcon from '@mui/icons-material/BuildRounded'
import ContentCopyRoundedIcon from '@mui/icons-material/ContentCopyRounded'
import DeleteSweepRoundedIcon from '@mui/icons-material/DeleteSweepRounded'
import DescriptionRoundedIcon from '@mui/icons-material/DescriptionRounded'
import ExpandMoreRoundedIcon from '@mui/icons-material/ExpandMoreRounded'
import FolderOffRoundedIcon from '@mui/icons-material/FolderOffRounded'
import FolderRoundedIcon from '@mui/icons-material/FolderRounded'
import SubtitlesRoundedIcon from '@mui/icons-material/SubtitlesRounded'
import SyncRoundedIcon from '@mui/icons-material/SyncRounded'
import TravelExploreRoundedIcon from '@mui/icons-material/TravelExploreRounded'
import { Alert, Box, Button, Card, CardActionArea, CardContent, Checkbox, Chip, CircularProgress, Dialog, DialogActions, DialogContent, DialogTitle, LinearProgress, Menu, MenuItem, Pagination, Paper, Stack, Table, TableBody, TableCell, TableContainer, TableHead, TableRow, Tooltip, Typography } from '@mui/material'
import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { useNavigate, useSearchParams } from 'react-router'
import { HelpTip } from '@/components/HelpTip'
import { EmptyState } from '@/components/ProductComponents'
import { AutoTagBackfillDialog } from '@/components/AutoTagBackfillDialog'
import { MissingMoviesCleanupDialog } from '@/components/MissingMoviesCleanupDialog'
import { WorkspacePage, refreshAction } from '@/components/workspace/Workspace'
import { bridge, isUserStateOrPlaybackPath, LMM_DATA_CHANGED_EVENT, LMM_DELETION_CHANGED_EVENT } from '@/services/bridge'
import { serialPoll } from '@/services/serialPoll'
import { showToast } from '@/services/toast'
import { scrollMainTo } from '@/utils/mainScroll'
import { formatTaskStatusLabel } from '@/utils/taskStatusLabel'
import type { BatchNumberRepairPreview, MetadataRepairPreview, MetadataRepairScanCommand, OrphanResourceSummary, SmartDuplicateBreakdown, SmartImageRepairBreakdown, SmartOrganizationCategoryKey, SmartOrganizationIssue, SmartOrganizationReport } from '@/types/media'

const OrphanResourcePanel = lazy(() => import('@/components/workspace/OrphanResourcePanel'))
const DuplicateOrganizerView = lazy(() => import('@/pages/OrganizerPage').then(module => ({ default: module.DuplicateOrganizerView })))
const embeddedFallback = <Box sx={{ display: 'grid', placeItems: 'center', minHeight: 160 }}><CircularProgress size={28}/></Box>

type OrganizationViewCategoryKey = SmartOrganizationCategoryKey | 'orphans'
type OrganizationViewCategory = { key: OrganizationViewCategoryKey; label: string; count: number; stale?: boolean }
type MetadataSubFilter = 'all' | 'unscraped' | 'partial' | 'un-web-enriched' | 'ignored'
type ImageSubFilter = 'all' | 'cover-fanart' | 'preview' | 'screenshot' | 'local-shot' | 'un-web-enriched' | 'no-number' | 'ignored'
type SubtitleSubFilter = 'all' | 'ignored'

const isLocalScreenshotIssue = (item: SmartOrganizationIssue) => item.category === 'images' && item.title === '缺少截图或封面'
const hasMissingImageField = (item: SmartOrganizationIssue, label: string) => Boolean(item.missingFields?.includes(label))
const isNoNumberImageIssue = (item: SmartOrganizationIssue) => item.category === 'images' && !isLocalScreenshotIssue(item) && !item.movieCode
const canAiEnrichImageIssue = (item: SmartOrganizationIssue) => item.category === 'images' && !isLocalScreenshotIssue(item) && Boolean(item.movieCode)

const icons: Record<SmartOrganizationCategoryKey, ReactNode> = {
  duplicates: <ContentCopyRoundedIcon fontSize="small"/>,
  'missing-media': <FolderOffRoundedIcon fontSize="small"/>,
  metadata: <DescriptionRoundedIcon fontSize="small"/>,
  images: <BrokenImageRoundedIcon fontSize="small"/>,
  subtitles: <SubtitlesRoundedIcon fontSize="small"/>,
  tasks: <BlockRoundedIcon fontSize="small"/>,
}
const orphanIcon = <DeleteSweepRoundedIcon fontSize="small"/>

export default function SmartOrganizationPage() {
  const navigate = useNavigate()
  const [params, setParams] = useSearchParams()
  const [data, setData] = useState<SmartOrganizationReport>()
  const [orphanSummary, setOrphanSummary] = useState<OrphanResourceSummary>()
  const routeCategory = params.get('category')
  const category: OrganizationViewCategoryKey | undefined = routeCategory === 'orphans'
    ? 'orphans'
    : routeCategory === 'missing-media' || routeCategory === 'metadata' || routeCategory === 'images' || routeCategory === 'subtitles' || routeCategory === 'duplicates'
      ? routeCategory
      : undefined
  const backendCategory: SmartOrganizationCategoryKey | undefined = category === 'orphans' ? undefined : category
  const [error, setError] = useState('')
  const [inlineRepairOpen, setInlineRepairOpen] = useState(false)
  const [missingCleanupOpen, setMissingCleanupOpen] = useState(false)
  const [selected, setSelected] = useState<number[]>([])
  const [selectedMeta, setSelectedMeta] = useState<number[]>([])
  const [selectedSub, setSelectedSub] = useState<number[]>([])
  const [metadataSubFilter, setMetadataSubFilter] = useState<MetadataSubFilter>('all')
  const [imageSubFilter, setImageSubFilter] = useState<ImageSubFilter>('all')
  const [subtitleSubFilter, setSubtitleSubFilter] = useState<SubtitleSubFilter>('all')
  const [subtitleActionBusy, setSubtitleActionBusy] = useState<'scan' | 'online' | 'hardcoded' | 'ignore'>()
  const [subtitleSingleBusyId, setSubtitleSingleBusyId] = useState<number>()
  const [submitting, setSubmitting] = useState(false)
  const [syncingMovieId, setSyncingMovieId] = useState<number>()
  const [batchSyncing, setBatchSyncing] = useState(false)
  const [enrichingMovieId, setEnrichingMovieId] = useState<number>()
  const [batchEnriching, setBatchEnriching] = useState(false)
  const [health, setHealth] = useState<Awaited<ReturnType<typeof bridge.healthCheckLatest>>>(null)
  const [healthRunning, setHealthRunning] = useState(false)
  const [resolutionScanBusy, setResolutionScanBusy] = useState(false)
  const [numberRepairPreview, setNumberRepairPreview] = useState<BatchNumberRepairPreview>()
  const [selectedNumberRepairIds, setSelectedNumberRepairIds] = useState<number[]>([])
  const [numberRepairIncludeScraped, setNumberRepairIncludeScraped] = useState(false)
  const [numberRepairBusy, setNumberRepairBusy] = useState(false)
  const [suffixTagBusy, setSuffixTagBusy] = useState(false)
  const [autoTagPromptOpen, setAutoTagPromptOpen] = useState(false)
  const [ignoringMovieId, setIgnoringMovieId] = useState<number>()
  const [batchIgnoring, setBatchIgnoring] = useState(false)
  const [toolsAnchor, setToolsAnchor] = useState<HTMLElement | null>(null)
  const [duplicateCountsOverride, setDuplicateCountsOverride] = useState<Partial<SmartDuplicateBreakdown>>()
  const enrichSnapshotsRef = useRef<Map<string, { movieId: number; category: 'metadata' | 'images'; code: string; fields: string[] }>>(new Map())
  const [recentEnrichFills, setRecentEnrichFills] = useState<Record<string, string[]>>({})

  const switchMetadataSubFilter = useCallback((next: MetadataSubFilter) => {
    setMetadataSubFilter(next)
    setSelectedMeta([])
  }, [])

  const switchImageSubFilter = useCallback((next: ImageSubFilter) => {
    setImageSubFilter(next)
    setSelected([])
  }, [])

  const switchSubtitleSubFilter = useCallback((next: SubtitleSubFilter) => {
    setSubtitleSubFilter(next)
    setSelectedSub([])
  }, [])

  useEffect(() => {
    setInlineRepairOpen(false)
    setSelected([])
    setSelectedMeta([])
    setSelectedSub([])
    setMetadataSubFilter('all')
    setImageSubFilter('all')
    setSubtitleSubFilter('all')
    setToolsAnchor(null)
  }, [category])

  const repair = async (ids: number[]) => {
    const uniqueIds = Array.from(new Set(ids.filter(id => id > 0)))
    if (uniqueIds.length === 0) return
    setSubmitting(true)
    try {
      const states = await bridge.repairSmartImages(uniqueIds, false)
      setSelected(current => current.filter(id => !uniqueIds.includes(id)))
      const shotCount = states.filter(item => item.taskId > 0 && item.taskType === 'Screenshot').length
      const syncCount = states.filter(item => item.taskId > 0 && item.taskType !== 'Screenshot').length
      const linked = shotCount + syncCount
      const skipped = states.length - linked
      const parts: string[] = []
      if (shotCount > 0) parts.push(`本地截图 ${shotCount} 项`)
      if (syncCount > 0) parts.push(`深度补图 ${syncCount} 项`)
      const msg = linked > 0
        ? `已加入任务队列：${parts.join('，')}${skipped > 0 ? `（另有 ${skipped} 项跳过或已在队列中）` : ''}。`
        : (states[0]?.message || `检查 ${states.length} 项：未创建新任务（已跳过或已有任务进行中）。`)
      showToast({
        message: msg,
        severity: linked > 0 ? 'success' : 'info',
        ...(linked > 0 ? { actionLabel: '任务中心', onAction: () => navigate('/tasks') } : {}),
      })
    } catch (reason) {
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setSubmitting(false)
    }
  }

  const issueLimit = category === 'orphans' || category === 'duplicates' ? 1 : 0
  const abortController = useRef<AbortController | undefined>(undefined)
  const load = useCallback((refresh = false) => {
    abortController.current?.abort()
    const controller = new AbortController()
    abortController.current = controller
    setError('')
    const request = bridge.smartOrganization(backendCategory, issueLimit, controller.signal, refresh)
    return request.then(result => {
      if (!controller.signal.aborted) {
        setData(result)
        if (enrichSnapshotsRef.current.size > 0 && (!backendCategory || backendCategory === 'metadata' || backendCategory === 'images')) {
          const activeByKey = new Map<string, string[]>()
          for (const item of result.issues) {
            if ((item.category === 'metadata' || item.category === 'images') && item.movieId) {
              activeByKey.set(`${item.category}:${item.movieId}`, item.missingFields ?? [])
            }
          }
          const ignoredKeys = new Set<string>()
          for (const item of result.ignoredMetadataIssues ?? []) {
            if (typeof item.movieId === 'number') ignoredKeys.add(`metadata:${item.movieId}`)
          }
          for (const item of result.ignoredImageIssues ?? []) {
            if (typeof item.movieId === 'number') ignoredKeys.add(`images:${item.movieId}`)
          }
          const nextFills: Record<string, string[]> = {}
          const clearedCodes: string[] = []
          for (const [key, snapshot] of enrichSnapshotsRef.current.entries()) {
            if (backendCategory && backendCategory !== snapshot.category) continue
            if (activeByKey.has(key)) {
              const nowMissing = new Set((activeByKey.get(key) ?? []).map(f => f.trim()))
              const filled = snapshot.fields.filter(f => !nowMissing.has(f.trim()))
              if (filled.length > 0) nextFills[key] = filled
            } else if (!ignoredKeys.has(key) && backendCategory === snapshot.category) {
              clearedCodes.push(snapshot.code || `#${snapshot.movieId}`)
              enrichSnapshotsRef.current.delete(key)
            }
          }
          if (Object.keys(nextFills).length > 0) {
            setRecentEnrichFills(current => ({ ...current, ...nextFills }))
          }
          if (clearedCodes.length > 0) {
            showToast({
              message: clearedCodes.length === 1
                ? `${clearedCodes[0]} 已完成 AI 补全并从缺项列表移除。`
                : `已有 ${clearedCodes.length} 部影片完成 AI 补全。`,
              severity: 'success',
            })
          }
        }
      }
    }).catch((reason: Error) => {
      if (!controller.signal.aborted) setError(reason.message)
    })
  }, [backendCategory, issueLimit])

  useEffect(() => {
    void load()
    return () => abortController.current?.abort()
  }, [load])

  useEffect(() => {
    const reloadOnChange = (event: Event) => {
      const path = (event as CustomEvent<{ path?: string }>).detail?.path ?? ''
      if (isUserStateOrPlaybackPath(path)) return
      void load(true)
    }
    window.addEventListener(LMM_DATA_CHANGED_EVENT, reloadOnChange)
    window.addEventListener(LMM_DELETION_CHANGED_EVENT, reloadOnChange)
    return () => {
      window.removeEventListener(LMM_DATA_CHANGED_EVENT, reloadOnChange)
      window.removeEventListener(LMM_DELETION_CHANGED_EVENT, reloadOnChange)
    }
  }, [load])

  const loadOrphanSummary = useCallback(() => {
    void bridge.orphanSummary().then(setOrphanSummary).catch(() => undefined)
  }, [])
  useEffect(() => { void bridge.healthCheckLatest().then(setHealth).catch(() => undefined) }, [])
  useEffect(() => {
    loadOrphanSummary()
    window.addEventListener(LMM_DELETION_CHANGED_EVENT, loadOrphanSummary)
    return () => window.removeEventListener(LMM_DELETION_CHANGED_EVENT, loadOrphanSummary)
  }, [loadOrphanSummary])

  const select = useCallback((next?: OrganizationViewCategoryKey, replace = false) => {
    const value = new URLSearchParams(params)
    if (!next) value.delete('category')
    else value.set('category', next)
    setParams(value, { replace })
  }, [params, setParams])

  const effectiveDuplicateBreakdown: SmartDuplicateBreakdown | undefined = useMemo(() => {
    if (!data?.duplicateBreakdown && !duplicateCountsOverride) return undefined
    return {
      ruleGroups: duplicateCountsOverride?.ruleGroups ?? data?.duplicateBreakdown?.ruleGroups ?? 0,
      multiFileGroups: duplicateCountsOverride?.multiFileGroups ?? data?.duplicateBreakdown?.multiFileGroups ?? 0,
      visualGroups: duplicateCountsOverride?.visualGroups ?? data?.duplicateBreakdown?.visualGroups ?? 0,
    }
  }, [data?.duplicateBreakdown, duplicateCountsOverride])

  const visibleCategories: OrganizationViewCategory[] = useMemo(() => {
    if (!data) return []
    const dupTotal = effectiveDuplicateBreakdown
      ? effectiveDuplicateBreakdown.ruleGroups + effectiveDuplicateBreakdown.multiFileGroups + effectiveDuplicateBreakdown.visualGroups
      : undefined
    const orphanCount = orphanSummary && orphanSummary.status !== 'Never'
      ? (orphanSummary.confirmed + orphanSummary.possible + orphanSummary.unknown)
      : 0
    return [
      ...data.categories.filter(item => item.key !== 'tasks').map(item =>
        item.key === 'duplicates' && dupTotal !== undefined ? { ...item, count: dupTotal } : item,
      ),
      {
        key: 'orphans',
        label: '孤立资源',
        count: orphanCount,
        stale: Boolean(orphanSummary?.stale && orphanSummary.status !== 'Never'),
      },
    ]
  }, [data, effectiveDuplicateBreakdown, orphanSummary])

  useEffect(() => {
    if (category || !data || visibleCategories.length === 0) return
    const firstWithIssues = visibleCategories.find(item => item.count > 0)?.key ?? 'duplicates'
    select(firstWithIssues, true)
  }, [category, data, select, visibleCategories])

  const runHealthCheck = async () => {
    setHealthRunning(true)
    try {
      const [result, orphanLaunch] = await Promise.all([
        bridge.runHealthCheck(true),
        bridge.scanOrphans().catch(() => undefined),
      ])
      setHealth(result)
      await load(true)
      loadOrphanSummary()
      const alreadyRunning = Boolean(orphanLaunch?.message && (orphanLaunch.message.includes('已在运行') || orphanLaunch.message.includes('进行中') || orphanLaunch.message.includes('已存在')))
      showToast({
        message: alreadyRunning
          ? '已完成问题检查（孤立资源扫描已在运行中，可前往任务中心查看）。'
          : '已完成问题检查，并同步发起孤立资源扫描。',
        severity: 'success',
      })
    } catch (reason) {
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setHealthRunning(false)
    }
  }

  const runResolutionScan = async () => {
    setResolutionScanBusy(true)
    try {
      const result = await bridge.startResolutionScan()
      showToast({
        message: result.message || (result.started ? `已启动本地视频清晰度补扫（共 ${result.candidateCount} 个文件），可在任务中心查看进度。` : '当前没有待识别清晰度的本地视频。'),
        severity: result.started ? 'success' : 'info',
      })
    } catch (reason) {
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setResolutionScanBusy(false)
    }
  }

  const openNumberRepairPreview = async (includeScraped = false) => {
    setNumberRepairBusy(true)
    try {
      const preview = await bridge.previewBatchNumberRepair(undefined, includeScraped)
      setNumberRepairIncludeScraped(includeScraped)
      setNumberRepairPreview(preview)
      setSelectedNumberRepairIds(preview.candidates.filter(c => c.status === 'SafeUpdate').map(c => c.movieId))
    } catch (reason) {
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setNumberRepairBusy(false)
    }
  }

  const executeNumberRepair = async () => {
    if (!numberRepairPreview?.confirmationToken || selectedNumberRepairIds.length === 0) return
    setNumberRepairBusy(true)
    try {
      const result = await bridge.executeBatchNumberRepair(numberRepairPreview.confirmationToken, selectedNumberRepairIds, true)
      setNumberRepairPreview(undefined)
      setSelectedNumberRepairIds([])
      showToast({ message: result.message, severity: 'success' })
      await load(true)
    } catch (reason) {
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setNumberRepairBusy(false)
    }
  }

  const selectableRepairCandidates = useMemo(
    () => (numberRepairPreview?.candidates ?? []).filter(c => c.status === 'SafeUpdate' || c.status === 'AlreadyScraped'),
    [numberRepairPreview],
  )
  const selectedNumberRepairSet = useMemo(() => new Set(selectedNumberRepairIds), [selectedNumberRepairIds])
  const allSafeRepairSelected = selectableRepairCandidates.length > 0 && selectableRepairCandidates.every(c => selectedNumberRepairSet.has(c.movieId))
  const someSafeRepairSelected = selectedNumberRepairIds.length > 0 && !allSafeRepairSelected

  const runSuffixTagBackfill = async () => {
    setSuffixTagBusy(true)
    try {
      const result = await bridge.backfillFilenameSuffixTags()
      setAutoTagPromptOpen(false)
      showToast({ message: result.message, severity: 'success' })
    } catch (reason) {
      setAutoTagPromptOpen(false)
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setSuffixTagBusy(false)
    }
  }

  const syncSingleMovie = async (movieId: number) => {
    setSyncingMovieId(movieId)
    try {
      const launched = await bridge.syncMovie(movieId, undefined, true)
      showToast({ message: launched.message || `已将影片 #${movieId} 提交全站深度同步。`, severity: 'success' })
    } catch (reason) {
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setSyncingMovieId(undefined)
    }
  }

  const syncSelectedMovies = async () => {
    if (selectedMeta.length === 0) return
    setBatchSyncing(true)
    try {
      const result = await bridge.createBatchSync(selectedMeta, true)
      setSelectedMeta([])
      showToast({ message: result.message || `已将 ${result.count} 部影片加入全站深度同步队列。`, severity: 'success' })
    } catch (reason) {
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setBatchSyncing(false)
    }
  }

  const showWebEnrichError = (reason: unknown) => {
    const message = (reason as Error).message || '提交 AI 补全任务失败'
    const needsConfig = /AI|密钥|开启|启用/.test(message)
    showToast({
      message,
      severity: 'error',
      ...(needsConfig ? { actionLabel: '前往配置', onAction: () => navigate('/ai-providers?configure=1') } : {}),
    })
  }

  const webEnrichSingleMovie = async (movieId: number, issueCategory: 'metadata' | 'images' = 'metadata') => {
    setEnrichingMovieId(movieId)
    const targetIssue = data?.issues.find(item => item.category === issueCategory && item.movieId === movieId)
    try {
      const result = await bridge.enqueueWebEnrich([movieId], false)
      if (result.count > 0 && targetIssue?.missingFields?.length) {
        enrichSnapshotsRef.current.set(`${issueCategory}:${movieId}`, {
          movieId,
          category: issueCategory,
          code: targetIssue.movieCode || `#${movieId}`,
          fields: [...targetIssue.missingFields],
        })
      }
      showToast({
        message: result.message || `已将影片 #${movieId} 提交 AI 补全。`,
        severity: result.count > 0 ? 'success' : 'info',
        ...(result.count > 0 ? { actionLabel: '任务中心', onAction: () => navigate('/tasks') } : {}),
      })
    } catch (reason) {
      showWebEnrichError(reason)
    } finally {
      setEnrichingMovieId(undefined)
    }
  }

  const webEnrichMovieIds = async (movieIds: number[], issueCategory: 'metadata' | 'images') => {
    if (movieIds.length === 0) return
    const targetIssues = (data?.issues ?? []).filter(item => item.category === issueCategory && item.movieId && movieIds.includes(item.movieId))
    const eligibleIds = issueCategory === 'images'
      ? targetIssues.filter(canAiEnrichImageIssue).map(item => item.movieId!)
      : movieIds
    if (eligibleIds.length === 0) {
      showToast({ message: '所选影片均为本地库或无番号，仅支持深度补全截图。', severity: 'info' })
      return
    }
    setBatchEnriching(true)
    const eligibleSet = new Set(eligibleIds)
    const snapshots: Array<[string, { movieId: number; category: 'metadata' | 'images'; code: string; fields: string[] }]> = targetIssues
      .filter(item => item.movieId && eligibleSet.has(item.movieId) && item.missingFields?.length)
      .map(item => [`${issueCategory}:${item.movieId!}`, { movieId: item.movieId!, category: issueCategory, code: item.movieCode || `#${item.movieId}`, fields: [...item.missingFields!] }])
    try {
      const result = await bridge.enqueueWebEnrich(eligibleIds, true)
      if (result.count > 0) {
        for (const [id, snap] of snapshots) enrichSnapshotsRef.current.set(id, snap)
      }
      if (issueCategory === 'metadata') setSelectedMeta([])
      else setSelected([])
      showToast({
        message: result.message || `已将 ${result.count} 部影片加入 AI 补全队列。`,
        severity: result.count > 0 ? 'success' : 'info',
        ...(result.count > 0 ? { actionLabel: '任务中心', onAction: () => navigate('/tasks') } : {}),
      })
    } catch (reason) {
      showWebEnrichError(reason)
    } finally {
      setBatchEnriching(false)
    }
  }

  const undoIgnoreAction = async (movieIds: number[], ignored: boolean) => {
    setBatchIgnoring(true)
    try {
      const result = ignored
        ? await bridge.unignoreMetadataIssues(movieIds)
        : await bridge.ignoreMetadataIssues(movieIds)
      setSelectedMeta([])
      setSelected([])
      showToast({ message: `已撤销上次操作（${result.message}）`, severity: 'info' })
      await load(true)
    } catch (reason) {
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setBatchIgnoring(false)
    }
  }

  const ignoreMovies = async (movieIds: number[], singleId?: number) => {
    const uniqueIds = Array.from(new Set(movieIds.filter(id => id > 0)))
    if (uniqueIds.length === 0) return
    if (singleId) setIgnoringMovieId(singleId)
    else setBatchIgnoring(true)
    try {
      const result = await bridge.ignoreMetadataIssues(uniqueIds)
      setSelectedMeta(current => current.filter(id => !uniqueIds.includes(id)))
      setSelected(current => current.filter(id => !uniqueIds.includes(id)))
      showToast({
        message: result.message,
        severity: 'success',
        actionLabel: result.updatedCount > 0 ? '撤销' : undefined,
        onAction: result.updatedCount > 0 ? () => { void undoIgnoreAction(uniqueIds, true) } : undefined,
      })
      await load(true)
    } catch (reason) {
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setIgnoringMovieId(undefined)
      setBatchIgnoring(false)
    }
  }

  const unignoreMovies = async (movieIds: number[], singleId?: number) => {
    const uniqueIds = Array.from(new Set(movieIds.filter(id => id > 0)))
    if (uniqueIds.length === 0) return
    if (singleId) setIgnoringMovieId(singleId)
    else setBatchIgnoring(true)
    try {
      const result = await bridge.unignoreMetadataIssues(uniqueIds)
      setSelectedMeta(current => current.filter(id => !uniqueIds.includes(id)))
      setSelected(current => current.filter(id => !uniqueIds.includes(id)))
      showToast({
        message: result.message,
        severity: 'success',
        actionLabel: result.updatedCount > 0 ? '撤销' : undefined,
        onAction: result.updatedCount > 0 ? () => { void undoIgnoreAction(uniqueIds, false) } : undefined,
      })
      await load(true)
    } catch (reason) {
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setIgnoringMovieId(undefined)
      setBatchIgnoring(false)
    }
  }

  const scanLocalSubtitles = async () => {
    if (subtitleActionBusy) return
    setSubtitleActionBusy('scan')
    try {
      const res = await bridge.scanLocalSubtitles()
      showToast({ message: res.message, severity: res.failed > 0 ? 'warning' : 'success' })
      await load(true)
    } catch (reason) {
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setSubtitleActionBusy(undefined)
    }
  }

  const batchOnlineSubtitles = async (movieIds?: number[], singleId?: number) => {
    const ids = movieIds && movieIds.length > 0 ? Array.from(new Set(movieIds.filter(id => id > 0))) : undefined
    if (singleId) setSubtitleSingleBusyId(singleId)
    else setSubtitleActionBusy('online')
    try {
      const res = await bridge.startBatchSubtitles(ids ? { movieIds: ids } : undefined)
      if (ids) setSelectedSub(current => current.filter(id => !ids.includes(id)))
      showToast({
        message: res.message,
        severity: res.totalCount > 0 ? 'success' : 'info',
        ...(res.totalCount > 0 ? { actionLabel: '任务中心', onAction: () => navigate('/tasks') } : {}),
      })
    } catch (reason) {
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setSubtitleSingleBusyId(undefined)
      setSubtitleActionBusy(undefined)
    }
  }

  const markSubtitlesHardcoded = async (movieIds: number[], singleId?: number) => {
    const uniqueIds = Array.from(new Set(movieIds.filter(id => id > 0)))
    if (uniqueIds.length === 0) return
    if (singleId) setSubtitleSingleBusyId(singleId)
    else setSubtitleActionBusy('hardcoded')
    try {
      const res = await bridge.markHardcodedSubtitles(uniqueIds, true, true)
      setSelectedSub(current => current.filter(id => !uniqueIds.includes(id)))
      showToast({ message: res.message, severity: 'success' })
      await load(true)
    } catch (reason) {
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setSubtitleSingleBusyId(undefined)
      setSubtitleActionBusy(undefined)
    }
  }

  const ignoreSubtitleMovies = async (movieIds: number[], singleId?: number) => {
    const uniqueIds = Array.from(new Set(movieIds.filter(id => id > 0)))
    if (uniqueIds.length === 0) return
    if (singleId) setSubtitleSingleBusyId(singleId)
    else setSubtitleActionBusy('ignore')
    try {
      const res = await bridge.ignoreSubtitleIssues(uniqueIds)
      setSelectedSub(current => current.filter(id => !uniqueIds.includes(id)))
      showToast({ message: res.message, severity: 'success' })
      await load(true)
    } catch (reason) {
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setSubtitleSingleBusyId(undefined)
      setSubtitleActionBusy(undefined)
    }
  }

  const unignoreSubtitleMovies = async (movieIds: number[], singleId?: number) => {
    const uniqueIds = Array.from(new Set(movieIds.filter(id => id > 0)))
    if (uniqueIds.length === 0) return
    if (singleId) setSubtitleSingleBusyId(singleId)
    else setSubtitleActionBusy('ignore')
    try {
      const res = await bridge.unignoreSubtitleIssues(uniqueIds)
      setSelectedSub(current => current.filter(id => !uniqueIds.includes(id)))
      showToast({ message: res.message, severity: 'success' })
      await load(true)
    } catch (reason) {
      showToast({ message: (reason as Error).message, severity: 'error' })
    } finally {
      setSubtitleSingleBusyId(undefined)
      setSubtitleActionBusy(undefined)
    }
  }

  const rawIssues = data?.issues.filter(item => item.category !== 'tasks') ?? []
  const ignoredMetaIssues = data?.ignoredMetadataIssues ?? []
  const ignoredImageIssues = data?.ignoredImageIssues ?? []
  const ignoredSubtitleIssues = data?.ignoredSubtitleIssues ?? []
  const subtitleIssues = useMemo(() => rawIssues.filter(item => item.category === 'subtitles'), [rawIssues])
  const metadataUnscrapedCount = useMemo(() => rawIssues.filter(item => item.category === 'metadata' && item.title === '未同步').length, [rawIssues])
  const metadataPartialCount = useMemo(() => rawIssues.filter(item => item.category === 'metadata' && item.title !== '未同步').length, [rawIssues])
  const metadataUnWebEnrichedCount = useMemo(() => rawIssues.filter(item => item.category === 'metadata' && !item.webEnrichStatus).length, [rawIssues])
  const imageIssues = useMemo(() => rawIssues.filter(item => item.category === 'images'), [rawIssues])
  const imageCoverFanartCount = useMemo(() => imageIssues.filter(item => hasMissingImageField(item, '封面') || hasMissingImageField(item, '背景图') || hasMissingImageField(item, '图片文件丢失')).length, [imageIssues])
  const imagePreviewCount = useMemo(() => imageIssues.filter(item => hasMissingImageField(item, '剧照 / 预览图')).length, [imageIssues])
  const imageScreenshotCount = useMemo(() => imageIssues.filter(item => hasMissingImageField(item, '视频截图')).length, [imageIssues])
  const imageLocalShotCount = useMemo(() => imageIssues.filter(isLocalScreenshotIssue).length, [imageIssues])
  const imageUnWebEnrichedCount = useMemo(() => imageIssues.filter(item => canAiEnrichImageIssue(item) && !item.webEnrichStatus).length, [imageIssues])
  const imageNoNumberCount = useMemo(() => imageIssues.filter(isNoNumberImageIssue).length, [imageIssues])

  const filteredIssues = useMemo(() => {
    if (category === 'metadata' && metadataSubFilter === 'ignored') {
      return ignoredMetaIssues
    }
    if (category === 'images' && imageSubFilter === 'ignored') {
      return ignoredImageIssues
    }
    if (category === 'subtitles' && subtitleSubFilter === 'ignored') {
      return ignoredSubtitleIssues
    }
    return rawIssues.filter(item => {
      if (category === 'metadata') {
        if (metadataSubFilter === 'unscraped' && item.title !== '未同步') return false
        if (metadataSubFilter === 'partial' && item.title === '未同步') return false
        if (metadataSubFilter === 'un-web-enriched' && Boolean(item.webEnrichStatus)) return false
      } else if (category === 'images') {
        if (imageSubFilter === 'cover-fanart' && !(hasMissingImageField(item, '封面') || hasMissingImageField(item, '背景图') || hasMissingImageField(item, '图片文件丢失'))) return false
        if (imageSubFilter === 'preview' && !hasMissingImageField(item, '剧照 / 预览图')) return false
        if (imageSubFilter === 'screenshot' && !hasMissingImageField(item, '视频截图')) return false
        if (imageSubFilter === 'local-shot' && !isLocalScreenshotIssue(item)) return false
        if (imageSubFilter === 'un-web-enriched' && (!canAiEnrichImageIssue(item) || Boolean(item.webEnrichStatus))) return false
        if (imageSubFilter === 'no-number' && !isNoNumberImageIssue(item)) return false
      }
      return true
    })
  }, [category, ignoredImageIssues, ignoredMetaIssues, ignoredSubtitleIssues, imageSubFilter, metadataSubFilter, rawIssues, subtitleSubFilter])

  const selectableImageIds = useMemo(
    () => filteredIssues.filter(item => item.category === 'images' && item.movieId).map(item => item.movieId!),
    [filteredIssues],
  )
  const selectableMetaIds = useMemo(
    () => filteredIssues.filter(item => item.category === 'metadata' && item.movieId).map(item => item.movieId!),
    [filteredIssues],
  )
  const selectableSubIds = useMemo(
    () => filteredIssues.filter(item => item.category === 'subtitles' && item.movieId).map(item => item.movieId!),
    [filteredIssues],
  )

  return (
    <WorkspacePage
      title="数据问题处理"
      description="按分类一站式排查并修复重复影片、缺失文件、资料缺项、图片异常与孤立资源。"
      primaryActions={[
        { key: 'scan', label: healthRunning ? '扫描中…' : '一键扫描所有问题', variant: 'outlined', disabled: healthRunning, onClick: () => void runHealthCheck() },
        { key: 'resolution-scan', label: resolutionScanBusy ? '发起中…' : '补扫本地清晰度', variant: 'outlined', disabled: resolutionScanBusy, onClick: () => void runResolutionScan() },
        refreshAction(() => { void load(true); loadOrphanSummary() }, '刷新'),
      ]}
      error={error}
      loading={!data}
    >
      {data && (
        <Stack spacing={1.5}>
          <Box
            role="tablist"
            aria-label="数据问题分类"
            sx={{
              display: 'grid',
              gridTemplateColumns: { xs: 'repeat(2,minmax(0,1fr))', sm: 'repeat(3,minmax(0,1fr))', md: `repeat(${Math.max(5, visibleCategories.length)},minmax(0,1fr))` },
              gap: 1,
            }}
          >
            {visibleCategories.map(item => (
              <CategoryCard
                key={item.key}
                item={item}
                active={category === item.key}
                onClick={() => select(item.key)}
                imageBreakdown={item.key === 'images' ? data.imageRepairBreakdown : undefined}
                duplicateBreakdown={item.key === 'duplicates' ? effectiveDuplicateBreakdown : undefined}
              />
            ))}
          </Box>
          {health?.status === 'Failed' && <Alert severity="error">最近健康检查失败：{health.errorMessage || '请重试健康检查。'}</Alert>}

          {category && category !== 'orphans' && category !== 'duplicates' && (
            <Paper variant="outlined" sx={{ p: 1.25, borderRadius: 2 }}>
              <Stack spacing={1}>
                <Stack direction={{ xs: 'column', md: 'row' }} spacing={1} sx={{ alignItems: { md: 'center' }, justifyContent: 'space-between' }}>
                  <Stack direction="row" spacing={0.75} useFlexGap sx={{ alignItems: 'center', flexWrap: 'wrap', minWidth: 0 }}>
                    <Typography variant="subtitle2" sx={{ fontWeight: 800 }}>
                      {data.categories.find(item => item.key === category)?.label ?? (category === 'subtitles' ? '缺少字幕' : '')}
                    </Typography>
                    <HelpTip title={
                      category === 'missing-media'
                        ? '可安全批量移除失效数据库记录（清理前自动备份，保留已评分/已收藏提示与关联审计）。'
                        : category === 'subtitles'
                          ? '统计标准库中无外挂字幕且未标记自带字幕的有番号影片。本地外挂字幕永远优先，建议先扫描本地已有字幕再按需在线补全；画面自带字幕但文件名无 -C 的影片可直接点「自带字幕」防止重复补全叠字。'
                          : '「资料不完整」仅统计标准库中缺少非图片核心资料且未忽略的影片；「图片异常」按启用规则检查封面、背景图、剧照与视频截图，缺少截图时点深度补全会自动发起本地 FFmpeg 截图。'
                    }/>
                    {category === 'metadata' && (
                      <>
                        <Chip clickable size="small" color={metadataSubFilter === 'all' ? 'primary' : 'default'} variant={metadataSubFilter === 'all' ? 'filled' : 'outlined'} label={`全部 (${metadataUnscrapedCount + metadataPartialCount})`} onClick={() => switchMetadataSubFilter('all')}/>
                        <Chip clickable size="small" color={metadataSubFilter === 'unscraped' ? 'primary' : 'default'} variant={metadataSubFilter === 'unscraped' ? 'filled' : 'outlined'} label={`未同步 (${metadataUnscrapedCount})`} onClick={() => switchMetadataSubFilter('unscraped')}/>
                        <Chip clickable size="small" color={metadataSubFilter === 'partial' ? 'primary' : 'default'} variant={metadataSubFilter === 'partial' ? 'filled' : 'outlined'} label={`缺核心资料 (${metadataPartialCount})`} onClick={() => switchMetadataSubFilter('partial')}/>
                        <Chip clickable size="small" color={metadataSubFilter === 'un-web-enriched' ? 'primary' : 'default'} variant={metadataSubFilter === 'un-web-enriched' ? 'filled' : 'outlined'} label={`未 AI 补全 (${metadataUnWebEnrichedCount})`} onClick={() => switchMetadataSubFilter('un-web-enriched')}/>
                        <Chip
                          clickable
                          size="small"
                          color={metadataSubFilter === 'ignored' ? 'primary' : 'default'}
                          variant={metadataSubFilter === 'ignored' ? 'filled' : 'outlined'}
                          label={`已忽略 (${ignoredMetaIssues.length})`}
                          onClick={() => switchMetadataSubFilter('ignored')}
                          sx={metadataSubFilter === 'ignored' ? undefined : { borderStyle: 'dashed', color: 'text.secondary' }}
                        />
                      </>
                    )}
                    {category === 'images' && (
                      <>
                        <Chip clickable size="small" color={imageSubFilter === 'all' ? 'primary' : 'default'} variant={imageSubFilter === 'all' ? 'filled' : 'outlined'} label={`全部 (${imageIssues.length})`} onClick={() => switchImageSubFilter('all')}/>
                        <Chip clickable size="small" color={imageSubFilter === 'cover-fanart' ? 'primary' : 'default'} variant={imageSubFilter === 'cover-fanart' ? 'filled' : 'outlined'} label={`缺封面/背景 (${imageCoverFanartCount})`} onClick={() => switchImageSubFilter('cover-fanart')}/>
                        {imagePreviewCount > 0 && (
                          <Chip clickable size="small" color={imageSubFilter === 'preview' ? 'primary' : 'default'} variant={imageSubFilter === 'preview' ? 'filled' : 'outlined'} label={`缺剧照 (${imagePreviewCount})`} onClick={() => switchImageSubFilter('preview')}/>
                        )}
                        {imageScreenshotCount > 0 && (
                          <Chip clickable size="small" color={imageSubFilter === 'screenshot' ? 'primary' : 'default'} variant={imageSubFilter === 'screenshot' ? 'filled' : 'outlined'} label={`缺截图 (${imageScreenshotCount})`} onClick={() => switchImageSubFilter('screenshot')}/>
                        )}
                        {imageLocalShotCount > 0 && (
                          <Chip clickable size="small" color={imageSubFilter === 'local-shot' ? 'primary' : 'default'} variant={imageSubFilter === 'local-shot' ? 'filled' : 'outlined'} label={`本地缺图 (${imageLocalShotCount})`} onClick={() => switchImageSubFilter('local-shot')}/>
                        )}
                        <Chip clickable size="small" color={imageSubFilter === 'un-web-enriched' ? 'primary' : 'default'} variant={imageSubFilter === 'un-web-enriched' ? 'filled' : 'outlined'} label={`未 AI 补全 (${imageUnWebEnrichedCount})`} onClick={() => switchImageSubFilter('un-web-enriched')}/>
                        {imageNoNumberCount > 0 && (
                          <Chip clickable size="small" color={imageSubFilter === 'no-number' ? 'primary' : 'default'} variant={imageSubFilter === 'no-number' ? 'filled' : 'outlined'} label={`无番号 (${imageNoNumberCount})`} onClick={() => switchImageSubFilter('no-number')}/>
                        )}
                        <Chip
                          clickable
                          size="small"
                          color={imageSubFilter === 'ignored' ? 'primary' : 'default'}
                          variant={imageSubFilter === 'ignored' ? 'filled' : 'outlined'}
                          label={`已忽略 (${ignoredImageIssues.length})`}
                          onClick={() => switchImageSubFilter('ignored')}
                          sx={imageSubFilter === 'ignored' ? undefined : { borderStyle: 'dashed', color: 'text.secondary' }}
                        />
                      </>
                    )}
                    {category === 'subtitles' && (
                      <>
                        <Chip clickable size="small" color={subtitleSubFilter === 'all' ? 'primary' : 'default'} variant={subtitleSubFilter === 'all' ? 'filled' : 'outlined'} label={`全部 (${subtitleIssues.length})`} onClick={() => switchSubtitleSubFilter('all')}/>
                        <Chip
                          clickable
                          size="small"
                          color={subtitleSubFilter === 'ignored' ? 'primary' : 'default'}
                          variant={subtitleSubFilter === 'ignored' ? 'filled' : 'outlined'}
                          label={`已忽略 (${ignoredSubtitleIssues.length})`}
                          onClick={() => switchSubtitleSubFilter('ignored')}
                          sx={subtitleSubFilter === 'ignored' ? undefined : { borderStyle: 'dashed', color: 'text.secondary' }}
                        />
                      </>
                    )}
                  </Stack>

                  <Stack direction="row" spacing={0.75} useFlexGap sx={{ flexWrap: 'wrap', alignItems: 'center', justifyContent: { xs: 'flex-start', md: 'flex-end' } }}>
                    {category === 'missing-media' && (
                      <Button variant="contained" color="error" size="small" disabled={(data.categories.find(c => c.key === 'missing-media')?.count ?? 0) === 0} onClick={() => setMissingCleanupOpen(true)}>
                        一键清理缺失记录
                      </Button>
                    )}
                    {category === 'metadata' && (
                      metadataSubFilter !== 'ignored' ? (
                        <>
                          <Button variant="outlined" size="small" startIcon={<SyncRoundedIcon/>} disabled={selectedMeta.length === 0 || batchSyncing || batchEnriching || batchIgnoring} onClick={() => void syncSelectedMovies()}>
                            {batchSyncing ? '同步中…' : `深度同步 (${selectedMeta.length})`}
                          </Button>
                          <Button variant="outlined" size="small" startIcon={<TravelExploreRoundedIcon/>} disabled={selectedMeta.length === 0 || batchEnriching || batchSyncing || batchIgnoring} onClick={() => void webEnrichMovieIds(selectedMeta, 'metadata')}>
                            {batchEnriching ? '补全中…' : `AI 补全 (${selectedMeta.length})`}
                          </Button>
                          <Button variant="outlined" color="inherit" size="small" disabled={selectedMeta.length === 0 || batchIgnoring || batchSyncing || batchEnriching} onClick={() => void ignoreMovies(selectedMeta)} sx={{ color: 'text.secondary', borderColor: 'divider' }}>
                            {batchIgnoring ? '忽略中…' : `忽略 (${selectedMeta.length})`}
                          </Button>
                        </>
                      ) : (
                        <Button variant="outlined" size="small" disabled={selectedMeta.length === 0 || batchIgnoring} onClick={() => void unignoreMovies(selectedMeta)}>
                          {batchIgnoring ? '恢复中…' : `恢复检查 (${selectedMeta.length})`}
                        </Button>
                      )
                    )}
                    {category === 'images' && (
                      imageSubFilter !== 'ignored' ? (
                        <>
                          <Button variant="outlined" size="small" startIcon={<SyncRoundedIcon/>} disabled={selected.length === 0 || submitting || batchEnriching || batchIgnoring} onClick={() => void repair(selected)}>
                            {submitting ? '排队中…' : `深度补全 (${selected.length})`}
                          </Button>
                          <Button variant="outlined" size="small" startIcon={<TravelExploreRoundedIcon/>} disabled={selected.length === 0 || batchEnriching || submitting || batchIgnoring} onClick={() => void webEnrichMovieIds(selected, 'images')}>
                            {batchEnriching ? '补全中…' : `AI 补全 (${selected.length})`}
                          </Button>
                          <Button variant="outlined" color="inherit" size="small" disabled={selected.length === 0 || batchIgnoring || submitting || batchEnriching} onClick={() => void ignoreMovies(selected)} sx={{ color: 'text.secondary', borderColor: 'divider' }}>
                            {batchIgnoring ? '忽略中…' : `忽略 (${selected.length})`}
                          </Button>
                        </>
                      ) : (
                        <Button variant="outlined" size="small" disabled={selected.length === 0 || batchIgnoring} onClick={() => void unignoreMovies(selected)}>
                          {batchIgnoring ? '恢复中…' : `恢复检查 (${selected.length})`}
                        </Button>
                      )
                    )}
                    {category === 'subtitles' && (
                      subtitleSubFilter !== 'ignored' ? (
                        <>
                          <Button variant="outlined" size="small" startIcon={<FolderRoundedIcon/>} disabled={Boolean(subtitleActionBusy)} onClick={() => void scanLocalSubtitles()}>
                            {subtitleActionBusy === 'scan' ? '扫描中…' : '扫描本地已有字幕'}
                          </Button>
                          <Button variant="contained" size="small" startIcon={<SubtitlesRoundedIcon/>} disabled={Boolean(subtitleActionBusy) || (selectedSub.length === 0 && subtitleIssues.length === 0)} onClick={() => void batchOnlineSubtitles(selectedSub.length > 0 ? selectedSub : undefined)}>
                            {subtitleActionBusy === 'online' ? '提交中…' : selectedSub.length > 0 ? `补全所选字幕 (${selectedSub.length})` : `全部在线补全 (${subtitleIssues.length})`}
                          </Button>
                          <Button variant="outlined" size="small" disabled={selectedSub.length === 0 || Boolean(subtitleActionBusy)} onClick={() => void markSubtitlesHardcoded(selectedSub)}>
                            {subtitleActionBusy === 'hardcoded' ? '标记中…' : `自带字幕 (${selectedSub.length})`}
                          </Button>
                          <Button variant="outlined" color="inherit" size="small" disabled={selectedSub.length === 0 || Boolean(subtitleActionBusy)} onClick={() => void ignoreSubtitleMovies(selectedSub)} sx={{ color: 'text.secondary', borderColor: 'divider' }}>
                            {subtitleActionBusy === 'ignore' ? '忽略中…' : `忽略 (${selectedSub.length})`}
                          </Button>
                        </>
                      ) : (
                        <Button variant="outlined" size="small" disabled={selectedSub.length === 0 || Boolean(subtitleActionBusy)} onClick={() => void unignoreSubtitleMovies(selectedSub)}>
                          {subtitleActionBusy === 'ignore' ? '恢复中…' : `恢复检查 (${selectedSub.length})`}
                        </Button>
                      )
                    )}
                    {category !== 'subtitles' && (
                      <Button
                        variant="outlined"
                        size="small"
                        startIcon={<BuildRoundedIcon fontSize="small"/>}
                        endIcon={<ExpandMoreRoundedIcon fontSize="small"/>}
                        onClick={(e) => setToolsAnchor(e.currentTarget)}
                      >
                        工具
                      </Button>
                    )}
                  </Stack>
                </Stack>
              </Stack>
            </Paper>
          )}

          <Menu anchorEl={toolsAnchor} open={Boolean(toolsAnchor)} onClose={() => setToolsAnchor(null)}>
            {category === 'metadata' && [
              <MenuItem key="batch-num" disabled={numberRepairBusy} onClick={() => { setToolsAnchor(null); void openNumberRepairPreview() }}>
                {numberRepairBusy ? '扫描番号中…' : '批量修复标准番号'}
              </MenuItem>,
              <MenuItem key="suffix-tag" disabled={suffixTagBusy} onClick={() => { setToolsAnchor(null); setAutoTagPromptOpen(true) }}>
                {suffixTagBusy ? '补全标签中…' : '补全后缀自定义标签'}
              </MenuItem>,
              <MenuItem key="wall-meta" onClick={() => { setToolsAnchor(null); navigate('/media?health=incomplete-all') }}>
                在影片墙中查看
              </MenuItem>,
            ]}
            {category === 'images' && [
              <MenuItem key="inline-disk" onClick={() => { setToolsAnchor(null); setInlineRepairOpen(current => !current) }}>
                {inlineRepairOpen ? '收起磁盘图片/NFO 关联' : '关联磁盘已有图片/NFO'}
              </MenuItem>,
              <MenuItem key="wall-images" onClick={() => { setToolsAnchor(null); navigate('/media?health=missing-image') }}>
                在影片墙中查看
              </MenuItem>,
            ]}
            {category === 'missing-media' && (
              <MenuItem onClick={() => { setToolsAnchor(null); navigate('/media?health=missing-media') }}>
                在影片墙中查看缺失影片
              </MenuItem>
            )}
          </Menu>

          {inlineRepairOpen && category === 'images' && <InlineMetadataRepairPanel onClose={() => setInlineRepairOpen(false)}/>}

          {category === 'subtitles' && data.subtitleCheckEnabled === false ? (
            <Alert
              severity="info"
              action={<Button size="small" color="inherit" onClick={() => navigate('/?openHealthRules=1')}>前往检查项开启</Button>}
            >
              当前已在「缺少信息检查项」中关闭「中文字幕」检查，因此首页与问题处理页均不显示缺少字幕提示。
            </Alert>
          ) : category === 'orphans' ? (
            <Suspense fallback={embeddedFallback}><OrphanResourcePanel /></Suspense>
          ) : category === 'duplicates' ? (
            <Suspense fallback={embeddedFallback}><DuplicateOrganizerView embedded initialMultiFileCount={data?.duplicateBreakdown?.multiFileGroups} onCountsChange={setDuplicateCountsOverride} /></Suspense>
          ) : (
            <IssueTable
              category={category ?? 'metadata'}
              issues={filteredIssues}
              onMovie={(id) => navigate(`/movies/${id}`)}
              onTask={() => navigate('/tasks')}
              selectedImages={selected}
              selectableImageIds={selectableImageIds}
              onSelectImage={id => setSelected(current => current.includes(id) ? current.filter(value => value !== id) : [...current, id])}
              onToggleAllImages={() => setSelected(current => current.length === selectableImageIds.length ? [] : selectableImageIds)}
              selectedMetadata={selectedMeta}
              selectableMetaIds={selectableMetaIds}
              onSelectMetadata={id => setSelectedMeta(current => current.includes(id) ? current.filter(value => value !== id) : [...current, id])}
              onToggleAllMeta={() => setSelectedMeta(current => current.length === selectableMetaIds.length ? [] : selectableMetaIds)}
              selectedSubtitles={selectedSub}
              selectableSubIds={selectableSubIds}
              onSelectSubtitle={id => setSelectedSub(current => current.includes(id) ? current.filter(value => value !== id) : [...current, id])}
              onToggleAllSub={() => setSelectedSub(current => current.length === selectableSubIds.length ? [] : selectableSubIds)}
              onFetchSubtitleMovie={(id) => void batchOnlineSubtitles([id], id)}
              onMarkHardcodedMovie={(id) => void markSubtitlesHardcoded([id], id)}
              subtitleSingleBusyId={subtitleSingleBusyId}
              onSyncMovie={(id) => void syncSingleMovie(id)}
              syncingMovieId={syncingMovieId}
              onWebEnrichMovie={(id) => void webEnrichSingleMovie(id, category === 'images' ? 'images' : 'metadata')}
              enrichingMovieId={enrichingMovieId}
              recentEnrichFills={recentEnrichFills}
              isIgnoredView={(category === 'metadata' && metadataSubFilter === 'ignored') || (category === 'images' && imageSubFilter === 'ignored') || (category === 'subtitles' && subtitleSubFilter === 'ignored')}
              ignoringMovieId={ignoringMovieId}
              onIgnoreMovie={(id) => category === 'subtitles' ? void ignoreSubtitleMovies([id], id) : void ignoreMovies([id], id)}
              onUnignoreMovie={(id) => category === 'subtitles' ? void unignoreSubtitleMovies([id], id) : void unignoreMovies([id], id)}
              onRepair={id => void repair([id])}
              busy={submitting || batchIgnoring || batchEnriching || batchSyncing || Boolean(subtitleActionBusy)}
            />
          )}
        </Stack>
      )}

      <Dialog open={Boolean(numberRepairPreview)} onClose={() => !numberRepairBusy && setNumberRepairPreview(undefined)} maxWidth="md" fullWidth>
        <DialogTitle>批量修复标准番号预览</DialogTitle>
        <DialogContent dividers>
          {numberRepairPreview && (
            <Stack spacing={1.5}>
              <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1} sx={{ alignItems: { sm: 'center' }, justifyContent: 'space-between' }}>
                <Typography variant="body2" color="text.secondary">
                  已检查 {numberRepairPreview.checkedMovies} 部标准库影片：可安全修复 {numberRepairPreview.safeUpdateCount} 部，存在番号冲突 {numberRepairPreview.conflictCount} 部（自动跳过），已同步{numberRepairIncludeScraped ? '项 ' : '跳过 '} {numberRepairPreview.alreadyScrapedCount} 部。执行修复仅更新软件内标准番号，不修改原视频文件名。
                </Typography>
                {numberRepairPreview.alreadyScrapedCount > 0 && (
                  <Button
                    size="small"
                    variant="outlined"
                    disabled={numberRepairBusy}
                    sx={{ flexShrink: 0, whiteSpace: 'nowrap' }}
                    onClick={() => void openNumberRepairPreview(!numberRepairIncludeScraped)}
                  >
                    {numberRepairIncludeScraped ? '隐藏已同步项' : `查看已同步跳过项（${numberRepairPreview.alreadyScrapedCount}）`}
                  </Button>
                )}
              </Stack>
              {numberRepairPreview.candidates.length === 0 ? (
                <Typography variant="body2" color="text.secondary">当前没有需要更新的标准番号。</Typography>
              ) : (
                <TableContainer component={Paper} variant="outlined" sx={{ maxHeight: 380 }}>
                  <Table size="small" stickyHeader>
                    <TableHead>
                      <TableRow>
                        <TableCell padding="checkbox">
                          <Checkbox
                            size="small"
                            disabled={selectableRepairCandidates.length === 0 || numberRepairBusy}
                            checked={allSafeRepairSelected}
                            indeterminate={someSafeRepairSelected}
                            onChange={(_, checked) => setSelectedNumberRepairIds(checked ? selectableRepairCandidates.map(c => c.movieId) : [])}
                            slotProps={{ input: { 'aria-label': '全选可修复项' } }}
                          />
                        </TableCell>
                        <TableCell>文件名</TableCell>
                        <TableCell>原番号</TableCell>
                        <TableCell>新番号</TableCell>
                        <TableCell>置信度</TableCell>
                        <TableCell>状态</TableCell>
                      </TableRow>
                    </TableHead>
                    <TableBody>
                      {numberRepairPreview.candidates.slice(0, 200).map(item => {
                        const canSelect = item.status === 'SafeUpdate' || item.status === 'AlreadyScraped'
                        const checked = canSelect && selectedNumberRepairSet.has(item.movieId)
                        return (
                          <TableRow key={item.movieId} hover={canSelect}>
                            <TableCell padding="checkbox">
                              <Checkbox
                                size="small"
                                disabled={!canSelect || numberRepairBusy}
                                checked={checked}
                                onChange={() => setSelectedNumberRepairIds(current => current.includes(item.movieId) ? current.filter(id => id !== item.movieId) : [...current, item.movieId])}
                                slotProps={{ input: { 'aria-label': `选择修复 ${item.fileName}` } }}
                              />
                            </TableCell>
                            <TableCell sx={{ maxWidth: 260, overflowWrap: 'anywhere' }}>{item.fileName}</TableCell>
                            <TableCell>{item.currentCode || '—'}</TableCell>
                            <TableCell sx={{ fontWeight: 700 }}>{item.proposedCode}</TableCell>
                            <TableCell>{Math.round(item.confidence * 100)}%</TableCell>
                            <TableCell>
                              <Chip
                                size="small"
                                color={item.status === 'SafeUpdate' ? 'success' : item.status === 'ConflictDuplicate' ? 'warning' : 'default'}
                                label={item.status === 'SafeUpdate' ? '可安全修复' : item.status === 'ConflictDuplicate' ? '番号冲突（跳过）' : '已同步（默认不勾）'}
                              />
                            </TableCell>
                          </TableRow>
                        )
                      })}
                    </TableBody>
                  </Table>
                </TableContainer>
              )}
            </Stack>
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setNumberRepairPreview(undefined)} disabled={numberRepairBusy}>关闭</Button>
          <Button variant="contained" disabled={numberRepairBusy || selectedNumberRepairIds.length === 0} onClick={() => void executeNumberRepair()}>
            {numberRepairBusy ? '修复中…' : `确认修复 ${selectedNumberRepairIds.length} 部`}
          </Button>
        </DialogActions>
      </Dialog>

      <MissingMoviesCleanupDialog
        open={missingCleanupOpen}
        onClose={() => setMissingCleanupOpen(false)}
        onCompleted={(result) => {
          setMissingCleanupOpen(false)
          showToast({ message: result.message, severity: 'success' })
          void load(true)
          loadOrphanSummary()
        }}
      />
      <AutoTagBackfillDialog open={autoTagPromptOpen} running={suffixTagBusy} onClose={() => setAutoTagPromptOpen(false)} onConfirm={() => void runSuffixTagBackfill()}/>
    </WorkspacePage>
  )
}

const inlineRepairOptions: MetadataRepairScanCommand = {
  poster: true, fanart: true, preview: true, screenshot: true, nfo: true,
  repairInvalidPaths: true, registerUnregistered: true,
}

function InlineMetadataRepairPanel({ onClose }: { onClose: () => void }) {
  const [taskId, setTaskId] = useState(0)
  const [preview, setPreview] = useState<MetadataRepairPreview>()
  const [busy, setBusy] = useState(false)
  const load = useCallback(async (signal?: AbortSignal) => {
    if (!taskId) return
    try { const next = await bridge.metadataRepair(taskId, signal); if (!signal?.aborted) setPreview(next) }
    catch (reason) { if (!signal?.aborted) showToast({ message: (reason as Error).message, severity: 'error' }) }
  }, [taskId])
  useEffect(() => {
    const controller = new AbortController()
    void load(controller.signal)
    return () => controller.abort()
  }, [load])
  useEffect(() => {
    if (!taskId || !preview || !['Pending', 'Running'].includes(preview.status)) return
    const controller = new AbortController()
    const stop = serialPoll(() => load(controller.signal), 1500)
    return () => { controller.abort(); stop() }
  }, [load, preview?.status, taskId])
  const start = async () => {
    setBusy(true)
    try {
      const result = await bridge.startMetadataRepairDryRun(inlineRepairOptions)
      setTaskId(result.taskId)
      showToast({ message: `已创建预检任务 #${result.taskId}，只读取磁盘已有资源，不联网。`, severity: 'info' })
    } catch (reason) { showToast({ message: (reason as Error).message, severity: 'error' }) }
    finally { setBusy(false) }
  }
  const execute = async () => {
    if (!preview?.confirmationToken) return
    setBusy(true)
    try {
      const result = await bridge.executeMetadataRepair(preview.taskId, preview.confirmationToken)
      showToast({ message: result.message || '安全修复任务已创建。', severity: 'success' })
      await load()
    } catch (reason) { showToast({ message: (reason as Error).message, severity: 'error' }) }
    finally { setBusy(false) }
  }
  const running = Boolean(preview && ['Pending', 'Running'].includes(preview.status))
  return (
    <Card variant="outlined" sx={{ borderColor: 'primary.main' }}>
      <CardContent sx={{ display: 'flex', flexDirection: 'column', gap: 1.25 }}>
        <Stack direction="row" spacing={1} sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
          <Box><Typography sx={{ fontWeight: 850 }}>关联已有图片/NFO</Typography><Typography variant="caption" color="text.secondary">当前页处理，不跳转；只关联磁盘已有资源。</Typography></Box>
          <Button size="small" onClick={onClose}>收起</Button>
        </Stack>
        <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap' }}>
          <Button variant="outlined" disabled={busy || running} onClick={() => void start()}>{running ? '预检中…' : '开始扫描'}</Button>
          <Button variant="outlined" disabled={busy || !taskId} onClick={() => void load()}>刷新结果</Button>
          <Button variant="outlined" color="success" disabled={busy || !preview?.canExecute || running} onClick={() => void execute()}>执行安全修复</Button>
        </Stack>
        {preview && running && (
          <>
            <Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}>
              <Chip size="small" label={`任务 #${preview.taskId} · ${formatTaskStatusLabel(preview.status)}`} color="default"/>
              <Typography variant="body2" color="text.secondary">扫描 {preview.counts.scannedStandardMovies} · 可安全修复 {preview.counts.safeRepairs} · 冲突 {preview.counts.conflicts}</Typography>
            </Stack>
            <LinearProgress variant="determinate" value={Math.max(0, Math.min(100, preview.progress))}/>
          </>
        )}
      </CardContent>
    </Card>
  )
}

function CategoryCard({ item, active, onClick, imageBreakdown, duplicateBreakdown }: {
  item: OrganizationViewCategory
  active: boolean
  onClick: () => void
  imageBreakdown?: SmartImageRepairBreakdown
  duplicateBreakdown?: SmartDuplicateBreakdown
}) {
  const surface = active ? 'action.selected' : 'background.paper'
  const imageSubParts = imageBreakdown
    ? [
        `缺封面 ${imageBreakdown.missingPoster}`,
        `背景 ${imageBreakdown.missingFanart}`,
        (imageBreakdown.missingPreview ?? 0) > 0 ? `剧照 ${imageBreakdown.missingPreview}` : '',
        (imageBreakdown.missingScreenshot ?? 0) > 0 ? `截图 ${imageBreakdown.missingScreenshot}` : '',
        (imageBreakdown.missingLocalCover ?? 0) > 0 ? `本地 ${imageBreakdown.missingLocalCover}` : '',
      ].filter(Boolean).join(' · ')
    : ''
  const subtitle = imageBreakdown
    ? imageSubParts
    : duplicateBreakdown
      ? `规则 ${duplicateBreakdown.ruleGroups} · 多文件 ${duplicateBreakdown.multiFileGroups} · 视觉 ${duplicateBreakdown.visualGroups}`
      : item.stale
        ? '扫描结果待更新 · 点击排查'
        : item.count > 0 ? '点击排查处理' : '当前无异常'
  const card = (
    <Card
      variant="outlined"
      sx={{
        height: '100%',
        borderColor: active ? 'primary.main' : 'divider',
        bgcolor: surface,
        overflow: 'hidden',
        transition: 'transform .22s cubic-bezier(.2,.8,.2,1), border-color .2s ease, box-shadow .22s ease',
        '@media (hover: hover) and (pointer: fine)': {
          '&:hover': {
            transform: 'translateY(-2px)',
            borderColor: 'primary.main',
            boxShadow: (theme) => theme.palette.mode === 'dark' ? '0 10px 24px rgba(0,0,0,.38)' : '0 10px 22px rgba(15,23,42,.08)',
          },
        },
        '@media (prefers-reduced-motion: reduce)': { transition: 'none', '&:hover': { transform: 'none' } },
      }}
    >
      <CardActionArea role="tab" aria-selected={active} onClick={onClick} sx={{ height: '100%', minHeight: 78, bgcolor: surface, '&:hover, &:focus-visible': { bgcolor: active ? surface : 'action.hover' }, '& .MuiCardActionArea-focusHighlight': { display: 'none' } }}>
        <CardContent sx={{ px: 1.5, py: 1.15, '&:last-child': { pb: 1.15 }, height: '100%', display: 'flex', flexDirection: 'column', justifyContent: 'space-between', gap: 0.4 }}>
          <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
            <Stack direction="row" spacing={0.6} sx={{ alignItems: 'center', minWidth: 0, color: item.count ? 'warning.main' : 'success.main' }}>
              {item.key === 'orphans' ? orphanIcon : icons[item.key]}
              <Typography variant="body2" noWrap sx={{ fontWeight: 800, color: 'text.primary' }}>{item.label}</Typography>
            </Stack>
            <Typography variant="h6" sx={{ fontWeight: 850, lineHeight: 1.1, color: item.count ? 'text.primary' : 'success.main' }}>{item.count}</Typography>
          </Stack>
          <Typography variant="caption" color="text.secondary" noWrap>{subtitle}</Typography>
        </CardContent>
      </CardActionArea>
    </Card>
  )

  if (!imageBreakdown) return card
  const tip = `${imageSubParts} · 有番号 ${imageBreakdown.withNumber} · 无番号 ${imageBreakdown.noNumber}`
  return <Tooltip title={tip}>{card}</Tooltip>
}

function IssueTable({
  category,
  issues,
  onMovie,
  onTask,
  selectedImages,
  selectableImageIds,
  onSelectImage,
  onToggleAllImages,
  selectedMetadata,
  selectableMetaIds,
  onSelectMetadata,
  onToggleAllMeta,
  selectedSubtitles = [],
  selectableSubIds = [],
  onSelectSubtitle,
  onToggleAllSub,
  onFetchSubtitleMovie,
  onMarkHardcodedMovie,
  subtitleSingleBusyId,
  onSyncMovie,
  syncingMovieId,
  onWebEnrichMovie,
  enrichingMovieId,
  recentEnrichFills,
  isIgnoredView,
  ignoringMovieId,
  onIgnoreMovie,
  onUnignoreMovie,
  onRepair,
  busy,
}: {
  category: string
  issues: SmartOrganizationIssue[]
  onMovie: (id: number) => void
  onTask: () => void
  selectedImages: number[]
  selectableImageIds: number[]
  onSelectImage: (id: number) => void
  onToggleAllImages: () => void
  selectedMetadata: number[]
  selectableMetaIds: number[]
  onSelectMetadata: (id: number) => void
  onToggleAllMeta: () => void
  selectedSubtitles?: number[]
  selectableSubIds?: number[]
  onSelectSubtitle?: (id: number) => void
  onToggleAllSub?: () => void
  onFetchSubtitleMovie?: (id: number) => void
  onMarkHardcodedMovie?: (id: number) => void
  subtitleSingleBusyId?: number
  onSyncMovie: (id: number) => void
  syncingMovieId?: number
  onWebEnrichMovie?: (id: number) => void
  enrichingMovieId?: number
  recentEnrichFills?: Record<string, string[]>
  isIgnoredView?: boolean
  ignoringMovieId?: number
  onIgnoreMovie?: (id: number) => void
  onUnignoreMovie?: (id: number) => void
  onRepair: (id: number) => void
  busy: boolean
}) {
  const [page, setPage] = useState(1)
  const [expandedRows, setExpandedRows] = useState<Set<number>>(() => new Set())
  const pageSize = 50
  const selectedImageSet = useMemo(() => new Set(selectedImages), [selectedImages])
  const selectedMetadataSet = useMemo(() => new Set(selectedMetadata), [selectedMetadata])
  const selectedSubtitleSet = useMemo(() => new Set(selectedSubtitles), [selectedSubtitles])
  const totalPages = Math.max(1, Math.ceil(issues.length / pageSize))
  useEffect(() => { if (page > totalPages) setPage(1) }, [page, totalPages])

  if (!issues.length) {
    return isIgnoredView
      ? <EmptyState title="暂无已忽略影片" description="手动点击「忽略」或多次无结果自动排除的影片会收在这里，随时可点「恢复检查」。"/>
      : <EmptyState title="未发现需要处理的问题" description="当前检测范围内没有异常项。"/>
  }

  const visible = issues.slice((page - 1) * pageSize, page * pageSize)
  const showCheckboxCol = category === 'metadata' || category === 'images' || category === 'subtitles'
  const showMissingChipsCol = category === 'metadata' || category === 'images' || category === 'subtitles'
  const allHeaderChecked = category === 'metadata'
    ? selectableMetaIds.length > 0 && selectedMetadata.length === selectableMetaIds.length
    : category === 'subtitles'
      ? selectableSubIds.length > 0 && selectedSubtitles.length === selectableSubIds.length
      : selectableImageIds.length > 0 && selectedImages.length === selectableImageIds.length
  const someHeaderChecked = category === 'metadata'
    ? selectedMetadata.length > 0 && selectedMetadata.length < selectableMetaIds.length
    : category === 'subtitles'
      ? selectedSubtitles.length > 0 && selectedSubtitles.length < selectableSubIds.length
      : selectedImages.length > 0 && selectedImages.length < selectableImageIds.length

  return (
    <Stack spacing={1}>
      <TableContainer component={Paper} variant="outlined" sx={{ borderRadius: 2 }}>
        <Table size="small">
          <TableHead>
            <TableRow sx={{ bgcolor: 'action.hover' }}>
              {showCheckboxCol && (
                <TableCell padding="checkbox" sx={{ width: 40 }}>
                  <Checkbox
                    size="small"
                    disabled={busy || (category === 'metadata' ? selectableMetaIds.length === 0 : category === 'subtitles' ? selectableSubIds.length === 0 : selectableImageIds.length === 0)}
                    checked={allHeaderChecked}
                    indeterminate={someHeaderChecked}
                    onChange={category === 'metadata' ? onToggleAllMeta : category === 'subtitles' ? onToggleAllSub : onToggleAllImages}
                    slotProps={{ input: { 'aria-label': '全选当前列表' } }}
                  />
                </TableCell>
              )}
              <TableCell sx={{ minWidth: 150, width: '16%', fontWeight: 700 }}>番号 / 影片</TableCell>
              <TableCell sx={{ minWidth: 132, width: '14%', fontWeight: 700 }}>状态</TableCell>
              {showMissingChipsCol && <TableCell sx={{ minWidth: 165, width: '22%', fontWeight: 700, display: { xs: 'none', md: 'table-cell' } }}>{category === 'subtitles' ? '所属媒体库' : '缺失项'}</TableCell>}
              <TableCell sx={{ minWidth: 180, fontWeight: 700, display: { xs: 'none', sm: 'table-cell' } }}>详情</TableCell>
              <TableCell align="right" sx={{ whiteSpace: 'nowrap', fontWeight: 700, minWidth: showMissingChipsCol ? 256 : 128 }}>操作</TableCell>
            </TableRow>
          </TableHead>
          <TableBody>
            {visible.map((item, index) => {
              const canSelectImage = item.category === 'images' && Boolean(item.movieId)
              const canSelectMetadata = item.category === 'metadata' && Boolean(item.movieId)
              const canSelectSubtitle = item.category === 'subtitles' && Boolean(item.movieId)
              const checked = canSelectMetadata
                ? selectedMetadataSet.has(item.movieId!)
                : canSelectSubtitle
                  ? selectedSubtitleSet.has(item.movieId!)
                  : canSelectImage
                    ? selectedImageSet.has(item.movieId!)
                    : false
              const codeDisplay = item.movieCode || (item.movieId ? `ID ${item.movieId}` : '未识别番号')
              const isAutoExcluded = isIgnoredView && item.ignoreReason === 'auto-no-result'
              return (
                <TableRow key={`${item.category}-${item.movieId ?? ''}-${item.taskId ?? ''}-${(page - 1) * pageSize + index}`} hover>
                  {showCheckboxCol && (
                    <TableCell padding="checkbox">
                      {(canSelectImage || canSelectMetadata || canSelectSubtitle) && (
                        <Checkbox
                          size="small"
                          checked={checked}
                          onChange={() => canSelectMetadata ? onSelectMetadata(item.movieId!) : canSelectSubtitle ? onSelectSubtitle?.(item.movieId!) : onSelectImage(item.movieId!)}
                          slotProps={{ input: { 'aria-label': `选择 ${codeDisplay}` } }}
                        />
                      )}
                    </TableCell>
                  )}
                  <TableCell sx={{ minWidth: 150, maxWidth: 210 }}>
                    <Typography variant="body2" noWrap sx={{ fontWeight: 800 }}>
                      {item.movieCode || '未识别番号'}
                    </Typography>
                    <Typography variant="caption" color="text.secondary" noWrap sx={{ display: 'block' }} title={item.movieTitle ?? ''}>
                      {item.movieTitle || (item.movieId ? `影片 #${item.movieId}` : '—')}
                    </Typography>
                  </TableCell>
                  <TableCell>
                    <Stack direction="row" spacing={0.5} useFlexGap sx={{ flexWrap: 'wrap', alignItems: 'center' }}>
                      {isAutoExcluded ? (
                        <Tooltip title="多次同步无结果或零新增自动排除；点击「恢复检查」会自动清零无结果计数并重新纳入检查。">
                          <Chip size="small" color="info" variant="outlined" label="自动排除（多次无结果）"/>
                        </Tooltip>
                      ) : (
                        <Chip
                          size="small"
                          color={isIgnoredView ? 'default' : item.severity === 'error' ? 'error' : 'warning'}
                          variant={isIgnoredView ? 'outlined' : 'filled'}
                          label={isIgnoredView ? '手动忽略' : item.title}
                        />
                      )}
                      {(item.category === 'metadata' || item.category === 'images') && item.webEnrichStatus && (
                        <Tooltip
                          title={
                            (item.webEnrichStatus === 'NoResult'
                              ? '最近一次 AI 补全未找到可写入的缺失字段，批量提交时会自动跳过；仍可点单行「AI 补全」重试。'
                              : '最近一次 AI 补全已执行，批量提交时会自动跳过。')
                            + (item.webEnrichAttemptedAt ? `（${new Date(item.webEnrichAttemptedAt).toLocaleString()}）` : '')
                          }
                        >
                          <Chip
                            size="small"
                            variant="outlined"
                            color={item.webEnrichStatus === 'NoResult' ? 'default' : 'info'}
                            label={item.webEnrichStatus === 'NoResult' ? '已查无新增' : '已 AI 补全'}
                          />
                        </Tooltip>
                      )}
                    </Stack>
                  </TableCell>
                  {showMissingChipsCol && (() => {
                    const fields = item.missingFields ?? []
                    const movieKey = item.movieId ?? index
                    const expanded = expandedRows.has(movieKey)
                    const visibleFields = expanded ? fields : fields.slice(0, 4)
                    const filledNow = item.movieId ? recentEnrichFills?.[`${item.category}:${item.movieId}`] : undefined
                    return (
                      <TableCell sx={{ display: { xs: 'none', md: 'table-cell' } }}>
                        <Stack direction="row" spacing={0.4} useFlexGap sx={{ flexWrap: 'wrap', alignItems: 'center' }}>
                          {filledNow && filledNow.length > 0 && (
                            <Tooltip title={`本次 AI 补全新补入：${filledNow.join('、')}`}>
                              <Chip size="small" color="success" variant="outlined" label={`新补 +${filledNow.length} 项`} sx={{ height: 22, fontSize: '0.72rem' }}/>
                            </Tooltip>
                          )}
                          {visibleFields.map(field => (
                            <Chip key={field} size="small" variant="outlined" label={field} sx={{ height: 22, fontSize: '0.72rem' }}/>
                          ))}
                          {fields.length > 4 && (
                            <Chip
                              clickable
                              size="small"
                              variant="outlined"
                              color="primary"
                              label={expanded ? '收起' : `+${fields.length - 4}`}
                              onClick={() => setExpandedRows(current => {
                                const next = new Set(current)
                                if (next.has(movieKey)) next.delete(movieKey)
                                else next.add(movieKey)
                                return next
                              })}
                              sx={{ height: 22, fontSize: '0.72rem' }}
                            />
                          )}
                        </Stack>
                      </TableCell>
                    )
                  })()}
                  <TableCell sx={{ display: { xs: 'none', sm: 'table-cell' }, minWidth: 180, maxWidth: 420 }}>
                    <Tooltip title={item.detail}>
                      <Typography variant="caption" color="text.secondary" sx={{ display: '-webkit-box', WebkitLineClamp: 2, WebkitBoxOrient: 'vertical', overflow: 'hidden' }}>
                        {item.detail}
                      </Typography>
                    </Tooltip>
                  </TableCell>
                  <TableCell align="right" sx={{ whiteSpace: 'nowrap' }}>
                    <Stack direction="row" spacing={0.5} sx={{ justifyContent: 'flex-end', alignItems: 'center', flexWrap: 'nowrap', '& .MuiButton-root': { whiteSpace: 'nowrap', flexShrink: 0 } }}>
                      {canSelectMetadata && !isIgnoredView && (
                        <>
                          <Button size="small" variant="outlined" disabled={busy || syncingMovieId === item.movieId || enrichingMovieId === item.movieId} onClick={() => onSyncMovie(item.movieId!)}>
                            {syncingMovieId === item.movieId ? '同步中…' : '同步'}
                          </Button>
                          {onWebEnrichMovie && (
                            <Button size="small" variant="outlined" disabled={busy || enrichingMovieId === item.movieId || syncingMovieId === item.movieId} onClick={() => onWebEnrichMovie(item.movieId!)}>
                              {enrichingMovieId === item.movieId ? '补全中…' : 'AI 补全'}
                            </Button>
                          )}
                          {onIgnoreMovie && (
                            <Button size="small" color="inherit" disabled={busy || ignoringMovieId === item.movieId} onClick={() => onIgnoreMovie(item.movieId!)} sx={{ color: 'text.secondary', minWidth: 0 }}>
                              忽略
                            </Button>
                          )}
                        </>
                      )}
                      {canSelectImage && !isIgnoredView && (
                        <>
                          <Button size="small" variant="outlined" disabled={busy} onClick={() => onRepair(item.movieId!)}>
                            深度补全
                          </Button>
                          {canAiEnrichImageIssue(item) && onWebEnrichMovie && (
                            <Button size="small" variant="outlined" disabled={busy || enrichingMovieId === item.movieId} onClick={() => onWebEnrichMovie(item.movieId!)}>
                              {enrichingMovieId === item.movieId ? '补全中…' : 'AI 补全'}
                            </Button>
                          )}
                          {onIgnoreMovie && (
                            <Button size="small" color="inherit" disabled={busy || ignoringMovieId === item.movieId} onClick={() => onIgnoreMovie(item.movieId!)} sx={{ color: 'text.secondary', minWidth: 0 }}>
                              忽略
                            </Button>
                          )}
                        </>
                      )}
                      {canSelectSubtitle && !isIgnoredView && (
                        <>
                          {onFetchSubtitleMovie && (
                            <Button size="small" variant="outlined" disabled={busy || subtitleSingleBusyId === item.movieId} onClick={() => onFetchSubtitleMovie(item.movieId!)}>
                              {subtitleSingleBusyId === item.movieId ? '处理中…' : '补全字幕'}
                            </Button>
                          )}
                          {onMarkHardcodedMovie && (
                            <Button size="small" variant="outlined" color="success" disabled={busy || subtitleSingleBusyId === item.movieId} onClick={() => onMarkHardcodedMovie(item.movieId!)}>
                              自带字幕
                            </Button>
                          )}
                          {onIgnoreMovie && (
                            <Button size="small" color="inherit" disabled={busy || subtitleSingleBusyId === item.movieId} onClick={() => onIgnoreMovie(item.movieId!)} sx={{ color: 'text.secondary', minWidth: 0 }}>
                              忽略
                            </Button>
                          )}
                        </>
                      )}
                      {(canSelectMetadata || canSelectImage || canSelectSubtitle) && isIgnoredView && onUnignoreMovie && (
                        <Button size="small" variant="outlined" disabled={busy || ignoringMovieId === item.movieId || subtitleSingleBusyId === item.movieId} onClick={() => onUnignoreMovie(item.movieId!)}>
                          恢复检查
                        </Button>
                      )}
                      {item.movieId && <Button size="small" onClick={() => onMovie(item.movieId!)} sx={{ minWidth: 0 }}>详情</Button>}
                      {item.taskId && <Button size="small" onClick={onTask}>任务 #{item.taskId}</Button>}
                    </Stack>
                  </TableCell>
                </TableRow>
              )
            })}
          </TableBody>
        </Table>
      </TableContainer>

      {totalPages > 1 && (
        <Stack direction="row" spacing={1.5} sx={{ pt: 0.5, alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' }}>
          <Typography variant="caption" color="text.secondary">显示第 {(page - 1) * pageSize + 1} - {Math.min(page * pageSize, issues.length)} 项，共 {issues.length} 项</Typography>
          <Pagination count={totalPages} page={page} onChange={(_, next) => { setPage(next); scrollMainTo(0, 'smooth') }} size="small"/>
        </Stack>
      )}
    </Stack>
  )
}

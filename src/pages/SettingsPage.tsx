import BackupRoundedIcon from '@mui/icons-material/BackupRounded'
import ChevronLeftRoundedIcon from '@mui/icons-material/ChevronLeftRounded'
import ChevronRightRoundedIcon from '@mui/icons-material/ChevronRightRounded'
import CloseRoundedIcon from '@mui/icons-material/CloseRounded'
import CloudDownloadRoundedIcon from '@mui/icons-material/CloudDownloadRounded'
import ContentCopyRoundedIcon from '@mui/icons-material/ContentCopyRounded'
import DnsRoundedIcon from '@mui/icons-material/DnsRounded'
import DriveFileRenameOutlineRoundedIcon from '@mui/icons-material/DriveFileRenameOutlineRounded'
import ExtensionRoundedIcon from '@mui/icons-material/ExtensionRounded'
import FeedbackOutlinedIcon from '@mui/icons-material/FeedbackOutlined'
import MenuBookRoundedIcon from '@mui/icons-material/MenuBookRounded'
import FolderOpenRoundedIcon from '@mui/icons-material/FolderOpenRounded'
import InfoOutlinedIcon from '@mui/icons-material/InfoOutlined'
import KeyboardRoundedIcon from '@mui/icons-material/KeyboardRounded'
import MonitorHeartRoundedIcon from '@mui/icons-material/MonitorHeartRounded'
import OpenInNewRoundedIcon from '@mui/icons-material/OpenInNewRounded'
import PermMediaRoundedIcon from '@mui/icons-material/PermMediaRounded'
import PlayCircleOutlineRoundedIcon from '@mui/icons-material/PlayCircleOutlineRounded'
import RefreshRoundedIcon from '@mui/icons-material/RefreshRounded'
import RestoreRoundedIcon from '@mui/icons-material/RestoreRounded'
import ScheduleRoundedIcon from '@mui/icons-material/ScheduleRounded'
import SecurityRoundedIcon from '@mui/icons-material/SecurityRounded'
import TaskAltRoundedIcon from '@mui/icons-material/TaskAltRounded'
import TuneRoundedIcon from '@mui/icons-material/TuneRounded'
import { Alert, Box, Button, Card, CardContent, Chip, CircularProgress, Dialog, DialogActions, DialogContent, DialogContentText, DialogTitle, Divider, IconButton, LinearProgress, List, ListItemButton, ListItemIcon, ListItemText, MenuItem, Paper, Slider, Stack, TextField, Tooltip, Typography } from '@mui/material'
import { useMobileLayout } from '@/hooks/useMobileLayout'
import { showToast } from '@/services/toast'
import { copyTextToClipboard } from '@/utils/clipboard'
import { scrollMainTo } from '@/utils/mainScroll'
import { alpha } from '@mui/material/styles'
import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { useBlocker, useNavigate, useSearchParams } from 'react-router'
import { AuthorizedDirectoryDialog } from '@/components/AuthorizedDirectoryDialog'
import { DeletedHistoryDialog } from '@/components/workspace/DeletedHistoryPanel'
import { BrandMark } from '@/components/BrandMark'
import { DesktopOneClickUpdateButton, DesktopUpdateProgressPanel, useDesktopOneClickUpdate } from '@/components/DesktopUpdateAction'
import { HelpTip } from '@/components/HelpTip'
import { AccessLockSettingsSection } from '@/components/AccessLockSettingsSection'
import { ReleaseNotesView } from '@/components/ReleaseNotesView'
import { HealthMeter, SurfaceSection } from '@/components/ProductComponents'
import { normalizeMetadataHealthFields } from '@/components/workspace/MetadataHealthRulesDialog'
import { DangerConfirmDialog } from '@/components/workspace/DangerConfirmDialog'
import { StatusBadge } from '@/components/workspace/StatusBadges'
import { WorkspacePage } from '@/components/workspace/Workspace'
import { httpStatusFallbackMessage, isNetworkFailure, translateBridgeError } from '@/utils/bridgeErrorTranslator'

import { SegmentedControl, SettingRow, SettingSwitch, stable } from '@/components/settings/SettingsPrimitives'
import { AutomationSection } from '@/components/settings/AutomationSection'
import { PluginsSection } from '@/components/settings/PluginsSection'
import { RenameSettingsSection } from '@/components/settings/RenameSettingsSection'
import { LogsSection, RuntimeLogsSection } from '@/components/settings/RuntimeLogsSection'
import { buildInfo } from '@/buildInfo'
import { normalizeMovieWallDisplay, readCachedMovieWallDisplay, withLatestMovieWallDisplay, writeCachedMovieWallDisplay } from '@/components/workspace/movieWallDisplay'
import { bridge, currentClientRuntime, invalidateBridgeCache, LMM_BACKUP_DIR_MIGRATION_EVENT, LMM_MEDIA_ROOT_MIGRATION_EVENT, type ClientRuntimeSettings } from '@/services/bridge'
import { desktopPlatform } from '@/services/desktopPlatform'
import { buildCustomPlayerHref, loadWebDesktopPlayerConfig, saveWebDesktopPlayerConfig, type WebDesktopPlayerKind } from '@/services/externalPlayerLinks'
import { clientCapabilities, SERVER_MEDIA_STORAGE_ROOT } from '@/services/clientPlatform'
import { describeFolder, FNOS_AUTH_FALLBACK_HINT, openFnosAppSettings, selectFile, selectFolder } from '@/services/pathPicker'
import { classifyNoticeSeverity, type NoticeSeverity } from '@/services/noticeSeverity'
import { formatVisiblePath, useVisiblePathMappings } from '@/services/visiblePath'
import { cancelDesktopExitWatchdog, closeDesktopApp, destroyDesktopWindow, hideDesktopWindow, onDesktopCloseRequested, pauseDesktopExitWatchdog } from '@/services/desktopWindow'
import { confirmExitIfTasksRunning, runAutoBackupIfDue } from '@/services/desktopShutdown'
import { useColorMode } from '@/themes/ThemeContext'
import { UI_ACCENT_OPTIONS, UI_SURFACE_OPTIONS } from '@/themes/theme'
import { formatBytes, pathBaseName } from '@/utils/format'
import { shouldShowRemoteRecovery } from '@/services/remoteRecovery'
import { getCachedUpdateCheckResult, LMM_UPDATE_CHECK_EVENT, openExternalUrl, openFeedbackPage, publishUpdateCheckResult } from '@/services/updateCheck'
import type { BridgeHealth } from '@/types/media'
import { type BackupValidation, type DataBackupSettings, type DataSafetyOverview, type FfmpegPluginSettings, type MediaStorageSettings, type MetaTubeSettings, type PlaybackSettings, type RuntimeStorageInfo, type ScanSettings, type SystemDiagnostic, type SystemSettings, type UnifiedSettings, type UpdateCheckResult } from '@/types/settings'
import type { ImageCachePreview } from '@/types/media'
import type { BackupDirectoryMigrationStatus, BackupDirectoryMigrationSummary, MediaDirectoryListing, MediaStorageRootMigrationStatus } from '@/types/settings'

const categories = [
  ['general', '常规与外观'], ['security', '安全与隐私'], ['dataServer', '数据服务器'], ['playback', '播放器'],
  ['plugins', '插件中心'], ['rename', '重命名'], ['mediaStorage', '媒体资源'], ['shortcuts', '快捷键'], ['data', '数据与备份'], ['automation', '自动化任务'], ['diagnostics', '系统诊断'], ['about', '关于'],
] as const

type Category = (typeof categories)[number][0]

const SETTING_SEARCH_KEYWORDS: Record<Category, string> = {
  general: '常规 外观 主题 背景色 强调色 影院 浅色 暖白 蓝调 深色 语言 托盘 封面方向 瀑布流 分页 卡片大小 图片来源 展示墙',
  security: '安全 隐私 密码锁 访问密码 密保 门禁 自动锁定 30分钟 伪装 模式 公开库 院线电影 错误提醒 独立网页 直连 47832',
  dataServer: '数据服务器 远程连接 NAS 局域网 端口 地址',
  playback: '播放器 核显 VAAPI 硬件加速 软解 清晰度 720p 原画 转码 字幕 字号 音量 倍速 快进 PotPlayer VLC 外置',
  plugins: '插件 浏览器 扩展 Chrome Edge Cookie 配对 代理 proxy socks5 http Amane MetaTube JavBus FFmpeg 刮削 同步',
  rename: '重命名 模板 番号 干扰词 简称 整理',
  mediaStorage: '媒体资源 存储目录 封面 截图 临时封面 自动生成 手动触发 演员层级目录 单演员 归档 扫描 缓存 孤立',
  shortcuts: '快捷键 键盘 翻页 空格',
  data: '数据 备份 还原 导出 导入 已删 番号簿 防重下 避雷 删除记录',
  automation: '自动化 定时 计划 扫描 体检 清理',
  diagnostics: '诊断 日志 完整性 硬件加速 排错',
  about: '关于 版本 更新 检查更新',
}

const getMobileCategoryMeta = (isDesktop: boolean): Record<Category, { subtitle: string; icon: ReactNode; color: string }> => ({
  general: { subtitle: isDesktop ? '浅色深色、影片墙、语言与托盘' : '浅色深色、影片墙与语言', icon: <TuneRoundedIcon fontSize="small"/>, color: '#5856D6' },
  security: { subtitle: '访问密码锁、伪装模式与独立网页直连', icon: <SecurityRoundedIcon fontSize="small"/>, color: '#0284C7' },
  dataServer: { subtitle: '服务器连接方式与局域网模式', icon: <DnsRoundedIcon fontSize="small"/>, color: '#0EA5E9' },
  playback: { subtitle: '播放窗口、快进快退与进度', icon: <PlayCircleOutlineRoundedIcon fontSize="small"/>, color: '#0A84FF' },
  plugins: { subtitle: 'Amane / MetaTube / JavBus / FFmpeg', icon: <ExtensionRoundedIcon fontSize="small"/>, color: '#8B5CF6' },
  mediaStorage: { subtitle: '存储位置、扫描同步与缓存清理', icon: <PermMediaRoundedIcon fontSize="small"/>, color: '#F59E0B' },
  rename: { subtitle: '有番号/无番号命名模板与词表', icon: <DriveFileRenameOutlineRoundedIcon fontSize="small"/>, color: '#10B981' },
  automation: { subtitle: '定时扫描、清理与运行记录', icon: <ScheduleRoundedIcon fontSize="small"/>, color: '#06B6D4' },
  data: { subtitle: '自动备份、定时备份与恢复', icon: <BackupRoundedIcon fontSize="small"/>, color: '#22C55E' },
  shortcuts: { subtitle: isDesktop ? '桌面快捷键与全局热键' : '网页播放与浏览快捷键', icon: <KeyboardRoundedIcon fontSize="small"/>, color: '#EC4899' },
  diagnostics: { subtitle: '源连通性、性能诊断与测试', icon: <MonitorHeartRoundedIcon fontSize="small"/>, color: '#EF4444' },
  about: { subtitle: '版本信息、数据库状态与更新', icon: <InfoOutlinedIcon fontSize="small"/>, color: '#6366F1' },
})

const mobileCategoryGroups: ReadonlyArray<{ title: string; keys: ReadonlyArray<Category> }> = [
  { title: '观影与安全', keys: ['general', 'security', 'playback'] },
  { title: '服务与媒体', keys: ['dataServer', 'plugins', 'mediaStorage', 'rename'] },
  { title: '维护与系统', keys: ['automation', 'data', 'shortcuts', 'diagnostics', 'about'] },
]
type LeaveAction = 'save' | 'discard'
type LeaveIntent = 'none' | 'route' | 'window'
const clone = <T,>(value: T): T => JSON.parse(JSON.stringify(value)) as T
type SaveState = 'idle' | 'saving' | 'saved' | 'error'
const hasTextualChange = (before: unknown, after: unknown): boolean => {
  if (typeof before !== typeof after) return true
  if (typeof before === 'string' || typeof before === 'number') return before !== after
  if (!before || !after || typeof before !== 'object' || typeof after !== 'object') return false
  const beforeRecord = before as Record<string, unknown>
  const afterRecord = after as Record<string, unknown>
  const keys = new Set([...Object.keys(beforeRecord), ...Object.keys(afterRecord)])
  for (const key of keys) {
    const left = beforeRecord[key]
    const right = afterRecord[key]
    if (typeof left === 'string' || typeof left === 'number' || typeof right === 'string' || typeof right === 'number') {
      if (left !== right) return true
    } else if (hasTextualChange(left, right)) {
      return true
    }
  }
  return false
}
const mediaStorageFallbackNoticeKey = 'lmm.mediaStorageFallbackNotice.v1'
const emptyDataSafetyOverview: DataSafetyOverview = { databasePath: '', databaseBytes: 0, configDatabasePath: '', backupDirectory: '', cacheDirectory: '', logDirectory: '', backupCount: 0 }

export default function SettingsPage() {
  const navigate = useNavigate()
  const [searchParams, setSearchParams] = useSearchParams()
  const { setMode } = useColorMode()
  const { isMobile } = useMobileLayout()
  const [category, setCategory] = useState<Category>('general')
  const [mobileSettingsLevel, setMobileSettingsLevel] = useState<'list' | 'detail'>(() => {
    const requested = searchParams.get('section') as Category | null
    return requested && categories.some(([key]) => key === requested) ? 'detail' : 'list'
  })
  const [health, setHealth] = useState<BridgeHealth>()
  const [runtimeStorage, setRuntimeStorage] = useState<RuntimeStorageInfo>()
  const [overview, setOverview] = useState<DataSafetyOverview>()
  const [original, setOriginal] = useState<UnifiedSettings>()
  const [draft, setDraft] = useState<UnifiedSettings>()
  const [defaults, setDefaults] = useState<UnifiedSettings>()
  const [diagnostics, setDiagnostics] = useState<SystemDiagnostic>()
  const [cachePreview, setCachePreview] = useState<ImageCachePreview>()
  const [updateResult, setUpdateResult] = useState<UpdateCheckResult | undefined>(() => getCachedUpdateCheckResult())
  const [backupPath, setBackupPath] = useState('')
  const [backupValidation, setBackupValidation] = useState<BackupValidation>()
  const setNotice = useCallback((msg: string, severity?: NoticeSeverity) => {
    if (!msg) return
    showToast({
      message: msg,
      severity: severity ?? classifyNoticeSeverity(msg, 'success'),
    })
  }, [])
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [saveState, setSaveState] = useState<SaveState>('idle')
  const [confirm, setConfirm] = useState<'backup' | 'cache' | 'restore' | 'thumbs'>()
  const [createMediaRootOpen, setCreateMediaRootOpen] = useState(false)
  const [backupMigrationDone, setBackupMigrationDone] = useState<BackupDirectoryMigrationSummary | null>(null)
  const [restoreDefaultsOpen, setRestoreDefaultsOpen] = useState(false)
  const [leavePromptOpen, setLeavePromptOpen] = useState(false)
  const allowWindowCloseRef = useRef(false)
  const closingAppRef = useRef(false)
  const hasUnsavedChangesRef = useRef(false)
  const systemSettingsRef = useRef<SystemSettings | undefined>(undefined)
  const leaveIntentRef = useRef<LeaveIntent>('none')
  const autoSaveReadyRef = useRef(false)
  const draftRef = useRef<UnifiedSettings | undefined>(undefined)
  const autoSaveTimerRef = useRef<ReturnType<typeof setTimeout> | undefined>(undefined)
  const coldRetryCountRef = useRef(0)
  const coldRetryTimerRef = useRef<ReturnType<typeof setTimeout> | undefined>(undefined)

  const originalJson = useMemo(() => original ? stable(original) : '', [original])
  const draftJson = useMemo(() => draft ? stable(draft) : '', [draft])
  const hasUnsavedChanges = Boolean(original && draft && originalJson !== draftJson)
  const blocker = useBlocker(hasUnsavedChanges)

  useEffect(() => {
    const requested = searchParams.get('section') ?? searchParams.get('category')
    if (!requested) return
    const normalized: Category | undefined = requested === 'appearance'
      ? 'general'
      : (requested === 'access-lock' || requested === 'privacy')
        ? 'security'
        : requested === 'dataServer' && !clientCapabilities().canConfigureRuntime
          ? 'general'
          : categories.some(([key]) => key === requested)
          ? (requested as Category)
          : undefined
    if (normalized) {
      setCategory(normalized)
      setMobileSettingsLevel('detail')
    }
  }, [searchParams])

  const initialPluginParam = searchParams.get('plugin')
  const initialConfigureKey = initialPluginParam?.toLowerCase() === 'ai' ? undefined : initialPluginParam ?? undefined
  useEffect(() => {
    if (initialPluginParam?.toLowerCase() === 'ai') {
      navigate('/ai-providers?configure=1', { replace: true })
    }
  }, [initialPluginParam, navigate])
  const clearInitialPluginParam = useCallback(() => {
    if (!searchParams.get('plugin')) return
    const next = new URLSearchParams(searchParams)
    next.delete('plugin')
    setSearchParams(next, { replace: true })
  }, [searchParams, setSearchParams])

  useEffect(() => {
    hasUnsavedChangesRef.current = hasUnsavedChanges
  }, [hasUnsavedChanges])
  useEffect(() => {
    systemSettingsRef.current = draft?.system
  }, [draft?.system])
  useEffect(() => { draftRef.current = draft }, [draft])
  useEffect(() => {
    const onUpdateResult = (event: Event) => {
      const detail = (event as CustomEvent<UpdateCheckResult>).detail
      if (detail) setUpdateResult(detail)
    }
    window.addEventListener(LMM_UPDATE_CHECK_EVENT, onUpdateResult)
    return () => window.removeEventListener(LMM_UPDATE_CHECK_EVENT, onUpdateResult)
  }, [])

  const load = useCallback(() => {
    if (coldRetryTimerRef.current !== undefined) {
      clearTimeout(coldRetryTimerRef.current)
      coldRetryTimerRef.current = undefined
    }
    setError('')
    const capabilities = clientCapabilities()
    return Promise.all([
      bridge.allSettings(),
      bridge.defaultSettings(),
      capabilities.isDesktop ? bridge.clientPlaybackSettings().catch(() => undefined) : Promise.resolve(undefined),
    ])
      .then(([all, defaultValues, clientPlayback]) => {
        coldRetryCountRef.current = 0
        let synced: UnifiedSettings = {
          ...all,
          metadataHealth: {
            enabledFields: normalizeMetadataHealthFields(all.metadataHealth?.enabledFields),
            hideRepeatedNoResult: Boolean(all.metadataHealth?.hideRepeatedNoResult),
          },
        }
        if (clientPlayback) {
          const trimmedPlayer = clientPlayback.playerPath.trim()
          synced = {
            ...synced,
            playback: {
              ...synced.playback,
              useSystemDefault: clientPlayback.useSystemDefault || trimmedPlayer.length === 0,
              playerPath: trimmedPlayer,
            },
          }
        } else if (capabilities.isWeb) {
          const webPlayer = loadWebDesktopPlayerConfig()
          synced = {
            ...synced,
            playback: {
              ...synced.playback,
              webPlayerKind: webPlayer.kind,
              webCustomPlayerTemplate: webPlayer.customTemplate,
            },
          }
        }
        const normalizedDefaults: UnifiedSettings = capabilities.isWeb
          ? {
              ...defaultValues,
              metadataHealth: {
                enabledFields: normalizeMetadataHealthFields(defaultValues.metadataHealth?.enabledFields),
                hideRepeatedNoResult: Boolean(defaultValues.metadataHealth?.hideRepeatedNoResult),
              },
              playback: {
                ...defaultValues.playback,
                webPlayerKind: 'default' as const,
                webCustomPlayerTemplate: '',
              },
            }
          : {
              ...defaultValues,
              metadataHealth: {
                enabledFields: normalizeMetadataHealthFields(defaultValues.metadataHealth?.enabledFields),
                hideRepeatedNoResult: Boolean(defaultValues.metadataHealth?.hideRepeatedNoResult),
              },
            }
        setOriginal(clone(synced)); setDraft(clone(synced)); setDefaults(normalizedDefaults); autoSaveReadyRef.current = true; setSaveState('idle')
        setMode(synced.appearance.themeMode)
        if (capabilities.canOpenLocalFolder && synced.mediaStorage.usingFallbackDefault && window.localStorage.getItem(mediaStorageFallbackNoticeKey) !== 'shown') {
          setNotice('检测到软件安装在 Windows 受保护目录。媒体资源默认保存到：我的文档\\Local Media Manager\\MediaStorage。你可以随时在：设置 → 媒体存储 修改保存位置。')
          window.localStorage.setItem(mediaStorageFallbackNoticeKey, 'shown')
        }
      })
      .catch((reason: Error) => {
        if (clientCapabilities().canConfigureRuntime && coldRetryCountRef.current < 3 && isNetworkFailure(reason.message)) {
          coldRetryCountRef.current += 1
          coldRetryTimerRef.current = setTimeout(() => { void load() }, 1200)
          return
        }
        setError(reason.message)
      })
  }, [setMode])
  useEffect(() => () => { if (coldRetryTimerRef.current !== undefined) clearTimeout(coldRetryTimerRef.current) }, [])
  useEffect(() => { void load() }, [load])
  useEffect(() => {
    const controller = new AbortController()
    if ((category === 'data' || category === 'about') && !overview) {
      void bridge.dataSafetyOverview(controller.signal).then(setOverview).catch(() => undefined)
    }
    if ((category === 'mediaStorage' || category === 'data' || category === 'about') && !runtimeStorage) {
      void bridge.runtimeStorage(controller.signal).then(setRuntimeStorage).catch(() => undefined)
    }
    if ((category === 'about' || category === 'diagnostics' || category === 'dataServer') && !health) {
      void bridge.health().then(setHealth).catch(() => undefined)
    }
    return () => controller.abort()
  }, [category, health, overview, runtimeStorage])

  useEffect(() => {
    if (blocker.state === 'blocked') {
      if (leaveIntentRef.current === 'window') return
      leaveIntentRef.current = 'route'
      setLeavePromptOpen(true)
    }
  }, [blocker.state])

  useEffect(() => {
    const handler = (event: BeforeUnloadEvent) => {
      if (closingAppRef.current) return
      if (!hasUnsavedChanges) return
      event.preventDefault()
      event.returnValue = ''
    }
    window.addEventListener('beforeunload', handler)
    return () => window.removeEventListener('beforeunload', handler)
  }, [hasUnsavedChanges])

  useEffect(() => {
    if (!clientCapabilities().isDesktop) return
    let unlisten: (() => void) | undefined
    onDesktopCloseRequested(async (event) => {
      if (allowWindowCloseRef.current) {
        allowWindowCloseRef.current = false
        return
      }
      if (!hasUnsavedChangesRef.current) {
        event.preventDefault()
        const system = systemSettingsRef.current
        if (system?.closeBehavior === 'minimizeToTray') {
          await hideDesktopWindow()
          return
        }
        const canExit = await confirmExitIfTasksRunning()
        if (!canExit) {
          void cancelDesktopExitWatchdog()
          return
        }
        closingAppRef.current = true
        await runAutoBackupIfDue()
        await closeDesktopApp()
        return
      }
      event.preventDefault()
      void pauseDesktopExitWatchdog()
      leaveIntentRef.current = 'window'
      setLeavePromptOpen(true)
    }).then((dispose) => { unlisten = dispose }).catch(() => undefined)
    return () => { unlisten?.() }
  }, [])

  const canConfigureRuntime = clientCapabilities().canConfigureRuntime
  const visibleCategories = useMemo(
    () => canConfigureRuntime ? categories : categories.filter(([key]) => key !== 'dataServer'),
    [canConfigureRuntime],
  )
  const [settingsSearch, setSettingsSearch] = useState('')
  const filteredDesktopCategories = useMemo(() => {
    const q = settingsSearch.trim().toLowerCase()
    if (!q) return visibleCategories
    return visibleCategories.filter(([key, label]) =>
      label.toLowerCase().includes(q) || (SETTING_SEARCH_KEYWORDS[key] ?? '').toLowerCase().includes(q),
    )
  }, [settingsSearch, visibleCategories])
  const visibleMobileCategoryGroups = useMemo(
    () => canConfigureRuntime
      ? mobileCategoryGroups
      : mobileCategoryGroups.map(group => ({ ...group, keys: group.keys.filter(key => key !== 'dataServer') })).filter(group => group.keys.length > 0),
    [canConfigureRuntime],
  )

  const currentTitle = visibleCategories.find(([key]) => key === category)?.[1] ?? categories.find(([key]) => key === category)?.[1] ?? '设置'
  const updateDraft = <K extends keyof UnifiedSettings>(key: K, value: UnifiedSettings[K]) => {
    setDraft(current => current ? { ...current, [key]: value } : current)
    setSaveState('idle')
    if (key === 'appearance') setMode((value as UnifiedSettings['appearance']).themeMode)
  }

  const handleMediaRootMigrationFinished = useCallback(() => {
    invalidateBridgeCache('/api/settings/all')
    invalidateBridgeCache('/api/settings/data-safety/overview')
    void load()
    void bridge.dataSafetyOverview().then(setOverview).catch(() => undefined)
  }, [load])

  useEffect(() => {
    const onDisplayUpdated = (event: Event) => {
      const detail = (event as CustomEvent<UnifiedSettings['movieWallDisplay']>).detail
      if (!detail) return
      const display = normalizeMovieWallDisplay(detail)
      setDraft(current => current ? { ...current, movieWallDisplay: display } : current)
    }
    window.addEventListener('lmm:movie-wall-display-updated', onDisplayUpdated)
    return () => window.removeEventListener('lmm:movie-wall-display-updated', onDisplayUpdated)
  }, [])

  const saveAll = async (createMissingMediaStorageRoot = false, patch?: Partial<UnifiedSettings>) => {
    const baseDraft = draftRef.current ?? draft
    if (!baseDraft || !original) return false
    const patchedDraft = patch ? { ...baseDraft, ...patch } : baseDraft
    // The display popover writes localStorage synchronously before its debounced
    // backend save. Prefer that snapshot so saving an unrelated setting cannot
    // resurrect an older movieWallDisplay value from the Settings draft.
    const effectiveDraft = withLatestMovieWallDisplay(patchedDraft, readCachedMovieWallDisplay())
    if (patch) {
      draftRef.current = effectiveDraft
      setDraft(effectiveDraft)
    }
    const draftAtStart = clone(effectiveDraft)
    setBusy(true); setError(''); setSaveState('saving')
    try {
      // fnOS returns a validated container path (for example
      // `/media-roots/<stable-id>/Movies`) after the shared-folder picker.
      // Preserve that path when saving from Web; replacing it with the
      // runtime default made both media and backup directory selection look
      // like no-ops and prevented the lifecycle controller from remounting
      // the selected host directory.
      const capabilities = clientCapabilities()
      const remoteServerMode = capabilities.isWeb || capabilities.isRemoteServer
      const preparedDraft = remoteServerMode
        ? { ...effectiveDraft, mediaStorage: { ...effectiveDraft.mediaStorage, usingFallbackDefault: false } }
        : effectiveDraft
      let nextPlaybackOverride: Partial<PlaybackSettings> | undefined
      if (capabilities.isDesktop) {
        const trimmedPlayerPath = preparedDraft.playback.playerPath.trim()
        const useSystemDefault = trimmedPlayerPath.length === 0
        await bridge.saveClientPlaybackSettings({
          useSystemDefault,
          playerPath: trimmedPlayerPath,
        })
        nextPlaybackOverride = { useSystemDefault, playerPath: trimmedPlayerPath }
      } else if (capabilities.isWeb) {
        const kind = preparedDraft.playback.webPlayerKind ?? 'default'
        const customTemplate = (preparedDraft.playback.webCustomPlayerTemplate ?? '').trim()
        if (kind === 'custom' && customTemplate && !buildCustomPlayerHref(customTemplate, 'https://example.invalid/v.mp4')) {
          throw new Error('自定义播放器协议格式无效，请输入如 potplayer://{url} 或 vlc:// 的协议地址。')
        }
        const savedWeb = saveWebDesktopPlayerConfig({ kind, customTemplate })
        nextPlaybackOverride = {
          webPlayerKind: savedWeb.kind,
          webCustomPlayerTemplate: savedWeb.customTemplate,
        }
      }
      const result = await bridge.saveAllSettings(preparedDraft, createMissingMediaStorageRoot)
      const nextSettings = nextPlaybackOverride
        ? { ...result.settings, playback: { ...result.settings.playback, ...nextPlaybackOverride } }
        : result.settings
      setOriginal(clone(nextSettings))
      writeCachedMovieWallDisplay(normalizeMovieWallDisplay(nextSettings.movieWallDisplay))
      window.dispatchEvent(new CustomEvent('lmm:playback-settings-updated', { detail: nextSettings.playback }))
      window.dispatchEvent(new CustomEvent('lmm:movie-wall-display-updated', { detail: nextSettings.movieWallDisplay }))
      window.dispatchEvent(new CustomEvent('lmm:settings-updated', { detail: nextSettings }))
      if (stable(draftRef.current) === stable(draftAtStart)) {
        setDraft(clone(nextSettings))
        setMode(nextSettings.appearance.themeMode)
      }
      setCreateMediaRootOpen(false)
      if (result.changedFields.includes('dataBackup')) {
        void bridge.dataSafetyOverview().then(setOverview).catch(() => undefined)
      }
      if (result.backupDirectoryMigration && result.backupDirectoryMigration.oldBackupBytes > 0) {
        setBackupMigrationDone(result.backupDirectoryMigration)
      }
      if (result.rootMigrationTaskId) {
        window.dispatchEvent(new CustomEvent(LMM_MEDIA_ROOT_MIGRATION_EVENT, {
          detail: { active: true, taskId: result.rootMigrationTaskId },
        }))
      }
      if (result.backupMigrationTaskId) {
        window.dispatchEvent(new CustomEvent(LMM_BACKUP_DIR_MIGRATION_EVENT, {
          detail: { active: true, taskId: result.backupMigrationTaskId },
        }))
      }
      setNotice(result.message || '设置已保存')
      setSaveState('saved')
      return true
    } catch (reason) {
      const message = (reason as Error).message
      setError(message)
      setSaveState('error')
      if (message.includes('媒体存储根目录不存在')) {
        setCreateMediaRootOpen(true)
      } else {
        setNotice(message, 'error')
      }
      return false
    } finally {
      setBusy(false)
    }
  }

  useEffect(() => {
    const settingsChanged = Boolean(draft && original && originalJson !== draftJson)
    if (!autoSaveReadyRef.current || !settingsChanged || busy || saveState === 'error' || leavePromptOpen || createMediaRootOpen) return
    // Wait for the user to finish entering a manual proxy URL instead of firing
    // an immediate 400 validation error when switching Proxy Mode to Manual.
    if (draft?.providerNetwork?.proxyMode === 'Manual' && !draft.providerNetwork.proxyUrl.trim()) return
    if (autoSaveTimerRef.current) clearTimeout(autoSaveTimerRef.current)
    const needsInputDebounce = hasTextualChange(original, draft)
    const delay = needsInputDebounce ? 500 : 0
    autoSaveTimerRef.current = setTimeout(() => { void saveAll() }, delay)
    return () => { if (autoSaveTimerRef.current) clearTimeout(autoSaveTimerRef.current) }
  }, [draft, draftJson, original, originalJson, busy, saveState, leavePromptOpen, createMediaRootOpen])

  const run = async (work: () => Promise<unknown>, message: string) => {
    setBusy(true); setError('')
    try { await work(); setNotice(message); await load() }
    catch (reason) { setError((reason as Error).message) }
    finally { setBusy(false); setConfirm(undefined) }
  }
  const checkUpdates = () => run(async () => {
    const result = publishUpdateCheckResult(await bridge.checkUpdates())
    setUpdateResult(result)
    setNotice(result.message)
    await load()
  }, '更新检查完成')
  const restoreDefaultsToDraft = () => {
    if (!defaults) return
    const next = clone(defaults)
    if (draft?.mediaStorage?.rootPath) next.mediaStorage.rootPath = draft.mediaStorage.rootPath
    if (draft?.dataBackup?.backupDirectory) next.dataBackup.backupDirectory = draft.dataBackup.backupDirectory
    if (draft?.metadataHealth?.hideRepeatedNoResult !== undefined) {
      next.metadataHealth = {
        ...(next.metadataHealth ?? { enabledFields: [] }),
        hideRepeatedNoResult: draft.metadataHealth.hideRepeatedNoResult,
      }
    }
    setError('')
    setSaveState('idle')
    setDraft(next)
    setMode(next.appearance.themeMode)
    setRestoreDefaultsOpen(false)
    setNotice('已恢复全部默认设置（保留媒体存储、备份目录与无结果隐藏开关），正在自动保存')
  }

  const closeLeavePrompt = () => {
    setLeavePromptOpen(false)
    void cancelDesktopExitWatchdog()
    allowWindowCloseRef.current = false
    leaveIntentRef.current = 'none'
    if (blocker.state === 'blocked') blocker.reset()
  }
  const finishLeave = async (action: LeaveAction) => {
    const intent = leaveIntentRef.current
    if (action === 'save' && !await saveAll()) {
      if (blocker.state === 'blocked') blocker.reset()
      leaveIntentRef.current = 'none'
      setLeavePromptOpen(false)
      void cancelDesktopExitWatchdog()
      return
    }
    if (action === 'discard' && original) {
      setDraft(clone(original))
      setMode(original.appearance.themeMode)
    }
    setLeavePromptOpen(false)
    if (intent === 'window') {
      leaveIntentRef.current = 'none'
      closingAppRef.current = true
      allowWindowCloseRef.current = true
      await runAutoBackupIfDue()
      try {
        await closeDesktopApp()
      } catch {
        await destroyDesktopWindow()
      }
      return
    }
    leaveIntentRef.current = 'none'
    if (blocker.state === 'blocked') blocker.proceed()
  }

  const remoteRecovery = shouldShowRemoteRecovery(clientCapabilities().canConfigureRuntime, currentClientRuntime(), error)
  if (remoteRecovery && (!draft || !original || !defaults)) {
    return <WorkspacePage pageBackground="paper" headerMaxWidth={1146} headerAlign="left" title="设置" description="设置与数据安全中心">
      <Stack spacing={2} sx={{ minWidth: 0, width: '100%', maxWidth: 900, ml: 0 }}>
        <Alert severity="warning" action={<Button color="inherit" size="small" onClick={() => { coldRetryCountRef.current = 0; void load() }}>立即重试</Button>}>
          远程连接当前不可达。请确认 Windows 与 NAS 在同一局域网，并检查服务器地址。
        </Alert>
        <DataServerSection onRuntimeReady={() => { coldRetryCountRef.current = 0; void load() }}/>
      </Stack>
    </WorkspacePage>
  }
  if (!draft || !original || !defaults) {
    return <WorkspacePage pageBackground="paper" headerMaxWidth={1146} headerAlign="left" title="设置" description="设置与数据安全中心" error={error} loading={!error}>
      {error && (
        <Stack spacing={2} sx={{ minWidth: 0, width: '100%', maxWidth: 900, ml: 0 }}>
          <Stack direction="row" spacing={1}>
            <Button variant="contained" size="small" onClick={() => { coldRetryCountRef.current = 0; void load() }}>立即重试</Button>
          </Stack>
          {clientCapabilities().canConfigureRuntime && <DataServerSection onRuntimeReady={() => { coldRetryCountRef.current = 0; void load() }}/>}
        </Stack>
      )}
    </WorkspacePage>
  }

  const saveStatusBadge = saveState === 'saving'
    ? <StatusBadge tone="warning" label="保存中…"/>
    : saveState === 'error'
      ? <StatusBadge tone="error" label="保存失败"/>
      : saveState === 'idle' && hasUnsavedChanges
        ? <StatusBadge tone="warning" label="待自动保存…"/>
        : <StatusBadge tone="success" label="已保存"/>

  const activeCategorySection = <>
    {category === 'general' && <GeneralSection system={draft.system} setSystem={(value) => updateDraft('system', value)} mode={draft.appearance.themeMode} setMode={(value) => updateDraft('appearance', { themeMode: value })} search={draft.search} setSearch={(value) => updateDraft('search', value)}/>}
    {category === 'security' && <Box data-guide-target="settings-access-lock"><AccessLockSettingsSection/></Box>}
    {category === 'dataServer' && canConfigureRuntime && <Box data-guide-target="settings-data-server"><DataServerSection onRuntimeReady={() => void load()}/></Box>}
    {category === 'plugins' && <PluginsSection amane={draft.amane ?? { enabled: false, baseUrl: 'http://127.0.0.1:18086/', apiToken: '', timeoutSeconds: 120, downloadImages: true, fillMissingOnly: true, actorProfilePriority: 3, maxConcurrent: 3, siteCookies: { javDb: '', javBus: '', javLibrary: '', dmm: '', fc2: '' } }} setAmane={(value) => updateDraft('amane', value)} metaTube={draft.metaTube} setMetaTube={(value) => updateDraft('metaTube', value)} providerNetwork={draft.providerNetwork} setProviderNetwork={(value) => updateDraft('providerNetwork', value)} onSyncAutoDetectedProxyUrl={(detectedUrl, autoSaved) => {
      setDraft(current => {
        if (!current) return current
        const prevNet = current.providerNetwork ?? { proxyMode: 'System' as const, proxyUrl: '', username: '', password: '' }
        if (prevNet.proxyUrl === detectedUrl) return current
        return { ...current, providerNetwork: { ...prevNet, proxyUrl: detectedUrl } }
      })
      if (autoSaved) {
        setOriginal(current => {
          if (!current) return current
          const prevNet = current.providerNetwork ?? { proxyMode: 'System' as const, proxyUrl: '', username: '', password: '' }
          if (prevNet.proxyUrl === detectedUrl) return current
          return { ...current, providerNetwork: { ...prevNet, proxyUrl: detectedUrl } }
        })
      }
    }} javBus={draft.javBus} setJavBus={(value) => updateDraft('javBus', value)} setNotice={setNotice} onSave={() => saveAll()} onReloadSettings={load} onSaveAmane={(nextAmane) => saveAll(false, { amane: nextAmane })} onApplyScraperPreset={(nextAmane, nextMetaTube) => saveAll(false, { amane: nextAmane, metaTube: nextMetaTube })} initialConfigureKey={initialConfigureKey} onInitialConfigureHandled={clearInitialPluginParam}/>}
    {category === 'rename' && <Box data-guide-target="settings-rename"><RenameSettingsSection value={draft.rename} setValue={(value) => updateDraft('rename', value)}/></Box>}
    {category === 'mediaStorage' && <Stack spacing={2}>
      <Box data-guide-target="settings-media-storage"><MediaStorageSection metaTube={draft.metaTube} setMetaTube={(value) => updateDraft('metaTube', value)} scan={draft.scan} setScan={(value) => updateDraft('scan', value)} mediaStorage={draft.mediaStorage} defaults={defaults.mediaStorage} runtimeStorage={runtimeStorage} setMediaStorage={(value) => updateDraft('mediaStorage', value)} setNotice={setNotice} onMigrationFinished={handleMediaRootMigrationFinished}/></Box>
      <Box data-guide-target="settings-media-cache"><ImagesSection cachePreview={cachePreview} setCachePreview={setCachePreview} onClean={() => setConfirm('cache')} onThumbs={() => setConfirm('thumbs')}/></Box>
    </Stack>}
    {category === 'shortcuts' && <Box data-guide-target="settings-shortcuts"><ShortcutSection system={draft.system} setSystem={(value) => updateDraft('system', value)}/></Box>}
    {category === 'playback' && <Box data-guide-target="settings-playback-general"><PlaybackSection playback={draft.playback} setPlayback={(value) => updateDraft('playback', value)} isMobile={isMobile}/></Box>}
    {category === 'data' && <DataSection overview={overview ?? emptyDataSafetyOverview} dataBackup={draft.dataBackup} setDataBackup={(value) => updateDraft('dataBackup', value)} system={draft.system} setSystem={(value) => updateDraft('system', value)} backupPath={backupPath} setBackupPath={setBackupPath} validation={backupValidation} setValidation={setBackupValidation} setNotice={setNotice} onBackup={() => setConfirm('backup')} onRestore={() => setConfirm('restore')} onBackupMigrationFinished={handleMediaRootMigrationFinished}/>}
    {category === 'automation' && <Box data-guide-target="settings-automation"><AutomationSection/></Box>}
    {category === 'diagnostics' && <Stack spacing={2}>
      <Box data-guide-target="settings-diagnostics"><LogsSection diagnostics={diagnostics} runDiagnostics={() => { void bridge.settingsDiagnostics().then(setDiagnostics).catch((reason: Error) => setError(reason.message)) }}/></Box>
      <RuntimeLogsSection fnosManaged={runtimeStorage?.fnosManaged}/>
    </Stack>}
    {category === 'about' && <Box data-guide-target="settings-about"><AboutSection overview={overview ?? emptyDataSafetyOverview} health={health} system={draft.system} setSystem={(value) => updateDraft('system', value)} updateResult={updateResult} checkUpdates={checkUpdates} fnosManaged={runtimeStorage?.fnosManaged}/></Box>}
  </>

  const sharedDialogs = <>
    <Dialog open={confirm === 'backup'} onClose={() => !busy && setConfirm(undefined)} maxWidth="xs" fullWidth>
      <DialogTitle>创建数据备份</DialogTitle>
      <DialogContent>
        <DialogContentText>{confirmDescription('backup')}</DialogContentText>
        <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1 }}>
          只读打包当前数据库与配置快照到备份目录，不会修改或删除任何现有数据。
        </Typography>
      </DialogContent>
      <DialogActions>
        <Button onClick={() => setConfirm(undefined)} disabled={busy}>取消</Button>
        <Button variant="contained" disabled={busy} onClick={() => void run(async () => {
          await bridge.createBackup({ includeConfig: true, includeGeneratedCache: false })
          void bridge.dataSafetyOverview().then(setOverview).catch(() => undefined)
        }, '备份已创建')}>
          {busy ? '正在备份…' : '开始备份'}
        </Button>
      </DialogActions>
    </Dialog>
    {backupMigrationDone && (() => {
      const capabilities = clientCapabilities()
      const remoteMode = capabilities.isWeb || capabilities.isRemoteServer
      const rawOldPath = backupMigrationDone.sourceDirectory
      const rawNewPath = backupMigrationDone.targetDirectory
      const displayOldPath = remoteMode ? (formatVisiblePath(rawOldPath) || rawOldPath) : rawOldPath
      const displayNewPath = remoteMode ? (formatVisiblePath(rawNewPath) || rawNewPath) : rawNewPath
      return (
        <Dialog open onClose={() => setBackupMigrationDone(null)} fullWidth maxWidth="sm">
          <DialogTitle sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
            <TaskAltRoundedIcon color="success" />
            <span>备份目录迁移已完成</span>
          </DialogTitle>
          <DialogContent dividers>
            <Stack spacing={1.5}>
              <Alert severity="success">
                {backupMigrationDone.copiedFiles > 0 ? (
                  <>
                    已完成已有备份的流式 SHA-256 校验复制并切换备份目录：共校验复制 <strong>{backupMigrationDone.copiedFiles}</strong> 个备份文件
                    （{formatBytes(backupMigrationDone.copiedBytes, { empty: '0 B', decimals: 1 })}）
                    {backupMigrationDone.skippedExistingFiles > 0 ? `，另有 ${backupMigrationDone.skippedExistingFiles} 个相同备份已存在` : ''}。
                  </>
                ) : (
                  <>
                    新备份目录已包含全部 <strong>{backupMigrationDone.skippedExistingFiles}</strong> 个校验一致的备份文件，后续备份将直接写入新目录。
                  </>
                )}
              </Alert>
              <Box sx={{ p: 1.5, borderRadius: 2, border: 1, borderColor: 'divider', bgcolor: 'action.hover' }}>
                <Stack spacing={0.75}>
                  <Typography variant="body2">
                    <strong>新备份目录：</strong>{displayNewPath}
                  </Typography>
                  <Typography variant="body2">
                    <strong>旧备份目录：</strong>{displayOldPath}
                  </Typography>
                  {backupMigrationDone.oldBackupBytes > 0 && (
                    <Typography variant="body2" color="warning.main" sx={{ fontWeight: 600 }}>
                      旧目录备份文件当前仍占用磁盘空间：{formatBytes(backupMigrationDone.oldBackupBytes, { decimals: 1 })}
                    </Typography>
                  )}
                </Stack>
              </Box>
              <Alert severity="info">
                为防止误删，系统<strong>未自动删除</strong>旧目录中的原 `.zip` 备份。确认新目录备份正常后，可手动删除旧目录中的旧备份释放空间。
              </Alert>
            </Stack>
          </DialogContent>
          <DialogActions sx={{ px: 2.5, py: 1.5, flexWrap: 'wrap', gap: 1 }}>
            {capabilities.canOpenLocalFolder && rawOldPath && (
              <Button
                variant="outlined"
                startIcon={<FolderOpenRoundedIcon fontSize="small" />}
                onClick={() => void desktopPlatform.openDirectory(rawOldPath).catch(reason => setNotice(reason instanceof Error ? reason.message : '无法打开旧目录，请手动前往查看。', 'error'))}
              >
                打开旧目录
              </Button>
            )}
            <Button
              variant="outlined"
              startIcon={<ContentCopyRoundedIcon fontSize="small" />}
              onClick={() => void copyTextToClipboard(displayOldPath).then(ok => setNotice(ok ? '已复制旧目录路径到剪贴板' : '复制失败，请手动选中上方路径复制', ok ? 'success' : 'warning'))}
            >
              复制旧目录路径
            </Button>
            <Button variant="contained" onClick={() => setBackupMigrationDone(null)}>
              知道了
            </Button>
          </DialogActions>
        </Dialog>
      )
    })()}
    <DangerConfirmDialog open={Boolean(confirm && confirm !== 'backup')} title="确认危险操作" description={confirmDescription(confirm)} warnings={confirmWarnings(confirm)} confirmText={confirm === 'restore' ? 'CONFIRM' : undefined} busy={busy} onClose={() => setConfirm(undefined)} onConfirm={() => {
      if (confirm === 'cache' && cachePreview) void run(() => bridge.cleanupImageCache(cachePreview.confirmationToken), '缓存已清理')
      if (confirm === 'thumbs') void run(() => bridge.rebuildImageCache(), '缩略图重建任务已创建')
      if (confirm === 'restore') void run(() => bridge.createRestorePlan(backupPath, 'all'), '恢复计划已创建，请重启后按计划恢复')
    }}/>
    <Dialog open={restoreDefaultsOpen} onClose={() => setRestoreDefaultsOpen(false)}>
      <DialogTitle>恢复默认设置</DialogTitle>
      <DialogContent><DialogContentText>将恢复全部设置分类为默认值（保留已配置的媒体存储目录与备份目录），确认后会立即自动保存。</DialogContentText></DialogContent>
      <DialogActions><Button onClick={() => setRestoreDefaultsOpen(false)}>取消</Button><Button variant="contained" onClick={restoreDefaultsToDraft}>恢复默认值</Button></DialogActions>
    </Dialog>
    <Dialog open={createMediaRootOpen} onClose={() => setCreateMediaRootOpen(false)}>
      <DialogTitle>创建媒体存储根目录</DialogTitle>
      <DialogContent><DialogContentText>该目录不存在，是否创建并保存当前设置？只会创建根目录，不会移动、删除或重命名任何现有资源。</DialogContentText></DialogContent>
      <DialogActions>
        <Button onClick={() => setCreateMediaRootOpen(false)}>返回修改</Button>
        <Button variant="contained" disabled={busy} onClick={() => void saveAll(true)}>{busy ? '正在保存...' : '创建并保存'}</Button>
      </DialogActions>
    </Dialog>
    <Dialog open={leavePromptOpen} onClose={closeLeavePrompt}>
      <DialogTitle>设置尚未保存</DialogTitle>
      <DialogContent><DialogContentText>你有尚未保存的设置更改。</DialogContentText></DialogContent>
      <DialogActions>
        <Button onClick={() => void finishLeave('discard')}>放弃更改</Button>
        <Button onClick={closeLeavePrompt}>继续编辑</Button>
        <Button variant="contained" disabled={busy} onClick={() => void finishLeave('save')}>{busy ? '正在保存...' : '保存并离开'}</Button>
      </DialogActions>
    </Dialog>
  </>

  const mobileCategoryMeta = getMobileCategoryMeta(clientCapabilities().isDesktop)

  if (isMobile) {
    return <Box sx={{ minWidth: 0, bgcolor: 'background.paper' }}>
      {error && <Alert severity="error" sx={{ mb: 1 }}>{error}</Alert>}
      {mobileSettingsLevel === 'list' ? (
        <Stack spacing={1.5} sx={{ pb: 1.5 }}>
          <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between', px: 0.5 }}>
            <Typography variant="h5" sx={{ fontWeight: 800 }}>设置</Typography>
            {saveStatusBadge}
          </Stack>
          {visibleMobileCategoryGroups.map((group) => (
            <Box key={group.title}>
              <Typography variant="caption" color="text.secondary" sx={{ display: 'block', px: 1, mb: 0.5, fontWeight: 700 }}>{group.title}</Typography>
              <Paper variant="outlined" sx={{ borderRadius: 2.5, overflow: 'hidden' }}>
                <List disablePadding>
                  {group.keys.map((key, idx) => {
                    const label = visibleCategories.find(([itemKey]) => itemKey === key)?.[1] ?? key
                    const meta = mobileCategoryMeta[key]
                    return <Box key={key}>
                      {idx > 0 && <Divider sx={{ ml: 6 }}/>}
                      <ListItemButton onClick={() => { setCategory(key); setMobileSettingsLevel('detail'); scrollMainTo(0, 'auto') }} sx={{ py: 0.9, px: 1.25 }}>
                        <ListItemIcon sx={{ minWidth: 38 }}>
                          <Box sx={{ width: 28, height: 28, borderRadius: 1.5, bgcolor: alpha(meta.color, 0.16), color: meta.color, display: 'grid', placeItems: 'center' }}>
                            {meta.icon}
                          </Box>
                        </ListItemIcon>
                        <ListItemText
                          primary={label}
                          secondary={meta.subtitle}
                          slotProps={{
                            primary: { sx: { fontSize: '0.88rem', fontWeight: 600 } },
                            secondary: { noWrap: true, sx: { fontSize: '0.7rem' } },
                          }}
                        />
                        <ChevronRightRoundedIcon fontSize="small" sx={{ color: 'text.disabled', ml: 0.5 }}/>
                      </ListItemButton>
                    </Box>
                  })}
                </List>
              </Paper>
            </Box>
          ))}
        </Stack>
      ) : (
        <Stack spacing={1.25} sx={{ minWidth: 0, pb: 1.5 }}>
          <Paper square elevation={0} sx={{ position: 'sticky', top: 0, zIndex: 3, bgcolor: 'background.paper', borderBottom: 1, borderColor: 'divider', mx: -1, px: 1, py: 0.65, display: 'flex', alignItems: 'center', gap: 0.5 }}>
            <Button size="small" variant="text" startIcon={<ChevronLeftRoundedIcon/>} onClick={() => { setMobileSettingsLevel('list'); scrollMainTo(0, 'auto') }} sx={{ minWidth: 0, px: 0.5, flexShrink: 0 }}>
              设置
            </Button>
            <Typography variant="subtitle1" noWrap sx={{ fontWeight: 750, flex: 1, textAlign: 'center', minWidth: 0 }}>{currentTitle}</Typography>
            <Box sx={{ flexShrink: 0 }}>{saveStatusBadge}</Box>
          </Paper>
          <Box sx={{ pb: 10 }}>{activeCategorySection}</Box>
          <Paper elevation={3} sx={{ position: 'sticky', bottom: 0, zIndex: 4, mt: 1, px: 1.25, py: 0.75, borderTop: 1, borderColor: 'divider', bgcolor: 'background.paper', borderRadius: 2 }}>
            <Stack direction="row" spacing={1} sx={{ justifyContent: 'space-between', alignItems: 'center' }}>
              <Button size="small" variant="text" onClick={() => setRestoreDefaultsOpen(true)}>恢复默认</Button>
              {(hasUnsavedChanges || saveState === 'error' || busy) && (
                <Button size="small" variant="contained" disabled={!hasUnsavedChanges || busy} onClick={() => void saveAll()}>{busy ? '正在保存...' : '保存设置'}</Button>
              )}
            </Stack>
          </Paper>
        </Stack>
      )}
      {sharedDialogs}
    </Box>
  }

    return <WorkspacePage pageBackground="paper" headerMaxWidth={1146} headerAlign="left" title="设置" description="管理应用偏好、同步服务与数据安全。" error={error}>
    <Box sx={{ display: 'grid', gridTemplateColumns: { xs: 'minmax(0, 1fr)', lg: '230px minmax(0,1fr)' }, gap: 2, width: '100%', minWidth: 0, alignItems: 'stretch' }}>
      <Paper variant="outlined" sx={{ borderRadius: 3, p: { xs: .75, lg: 1 }, minWidth: 0, maxWidth: '100%', overflow: 'hidden', alignSelf: 'stretch', height: '100%', boxSizing: 'border-box', position: { lg: 'sticky' }, top: 16 }}>
        <Box data-guide-target="settings-search" sx={{ px: { xs: .5, lg: 1 }, pt: { xs: .25, lg: .75 }, pb: .5, display: { xs: 'none', lg: 'block' } }}>
          <TextField
            size="small"
            fullWidth
            value={settingsSearch}
            onChange={(event) => setSettingsSearch(event.target.value)}
            onKeyDown={(event) => {
              if (event.key === 'Enter' && filteredDesktopCategories.length > 0) {
                setCategory(filteredDesktopCategories[0][0])
              } else if (event.key === 'Escape' && settingsSearch) {
                setSettingsSearch('')
              }
            }}
            placeholder="搜索设置（如：代理 / 核显）"
            slotProps={{
              input: {
                sx: { borderRadius: 99, fontSize: '0.8rem' },
                endAdornment: settingsSearch ? (
                  <IconButton size="small" aria-label="清空设置搜索" onClick={() => setSettingsSearch('')} sx={{ p: 0.25 }}>
                    <CloseRoundedIcon sx={{ fontSize: 15 }}/>
                  </IconButton>
                ) : undefined,
              },
            }}
          />
        </Box>
        <List sx={{ display: 'flex', flexDirection: { xs: 'row', lg: 'column' }, overflowX: { xs: 'auto', lg: 'visible' }, gap: { xs: .5, lg: 0 }, px: { xs: .5, lg: 1 }, py: { xs: .5, lg: 1 }, scrollbarWidth: 'none', '&::-webkit-scrollbar': { display: 'none' } }}>
          {filteredDesktopCategories.length > 0 ? filteredDesktopCategories.map(([key, label]) => <ListItemButton key={key} selected={category === key} onClick={() => setCategory(key)} sx={{ flexShrink: 0, width: { xs: 'auto', lg: '100%' }, borderRadius: 1.75, mb: { xs: 0, lg: .4 }, px: { xs: 1.5, lg: 2 }, justifyContent: 'center', whiteSpace: 'nowrap' }}>
            <ListItemText primary={label} sx={{ textAlign: 'center', '& .MuiListItemText-primary': { fontSize: { xs: '.9rem', lg: '1rem' }, whiteSpace: 'nowrap' } }}/>
          </ListItemButton>) : (
            <Typography variant="caption" color="text.secondary" sx={{ px: 1.5, py: 2, textAlign: 'center' }}>未找到匹配分组</Typography>
          )}
        </List>
      </Paper>
      <Box sx={{ minWidth: 0, width: '100%', bgcolor: 'background.paper', borderRadius: 3, alignSelf: 'stretch' }}>
      <Stack spacing={2} sx={{ minWidth: 0, width: '100%', maxWidth: 900, ml: 0 }}>
        <Box sx={{ px: 0.5, pb: 1.25, borderBottom: 1, borderColor: 'divider', minWidth: 0 }}>
          <Stack direction="row" spacing={1} useFlexGap sx={{ alignItems: 'center', flexWrap: 'wrap', justifyContent: 'space-between' }}>
            <Stack direction="row" spacing={1} useFlexGap sx={{ alignItems: 'baseline', flexWrap: 'wrap', minWidth: 0, flex: '1 1 auto' }}>
              <Typography variant="h5" sx={{ fontWeight: 900 }}>{currentTitle}</Typography>
              <Typography variant="caption" color="text.secondary">{category === 'automation' ? '· 自动执行开关即时保存，周期请在配置窗口中修改' : '· 开关即时保存，输入项停顿后自动保存；也可点底部「保存设置」立即保存'}</Typography>
            </Stack>
            {saveStatusBadge}
          </Stack>
        </Box>
        <Box sx={{ pb: 10 }}>{activeCategorySection}</Box>
    <Paper elevation={3} sx={{ position: 'sticky', bottom: 0, zIndex: 4, mt: 1, px: { xs: 1.5, md: 2 }, py: 1.25, border: 1, borderColor: 'divider', bgcolor: 'background.paper', width: '100%', maxWidth: '100%', boxSizing: 'border-box', borderRadius: 2 }}>
      <Stack direction="row" spacing={1.5} sx={{ justifyContent: 'space-between', alignItems: 'center' }}>
        <Button variant="text" onClick={() => setRestoreDefaultsOpen(true)}>恢复默认</Button>
        {(hasUnsavedChanges || saveState === 'error' || busy) && (
          <Button variant="contained" disabled={!hasUnsavedChanges || busy} onClick={() => void saveAll()}>{busy ? '正在保存...' : '保存设置'}</Button>
        )}
      </Stack>
    </Paper>
      </Stack>
      </Box>
    </Box>
    {sharedDialogs}
  </WorkspacePage>
}

function DataServerSection({ onRuntimeReady }: { onRuntimeReady?: () => void } = {}) {
  const canConfigure = clientCapabilities().canConfigureRuntime
  const [runtime, setRuntime] = useState<ClientRuntimeSettings>(() => currentClientRuntime() ?? { serverMode: 'Local', serverUrl: 'http://127.0.0.1:47831' })
  const [url, setUrl] = useState(runtime.serverUrl)
  const [info, setInfo] = useState<BridgeHealth & Partial<{ version: string; platform: string; databaseSchemaVersion: number }>>()
  const [message, setMessage] = useState('')
  if (!canConfigure) return <Paper variant="outlined" sx={{ p: 2, borderRadius: 3 }}><Stack spacing={1}><Typography variant="h6">数据服务器</Typography><Typography>当前通过 NAS 网页网关连接服务器。</Typography><Typography color="text.secondary">浏览器模式会自动连接当前服务器，无需手动配置连接地址，也不会保存 NAS 访问凭据。</Typography></Stack></Paper>
  const normalizedUrl = url.trim().replace(/\/+$/, '')
  const isHttpsUrl = /^https:\/\/[^\s]+$/i.test(normalizedUrl)
  const openCaCert = async () => {
    if (!isHttpsUrl) {
      setMessage('请先填写有效的 https:// NAS 服务器地址（例如 https://192.168.1.50:47931）。')
      return
    }
    try {
      await desktopPlatform.openUrl(`${normalizedUrl}/ca.crt`)
      setMessage('已在浏览器打开 NAS 证书下载页。请在浏览器放行首次提示并下载 lmm-local-ca.crt，双击安装到「受信任的根证书颁发机构」后再点击「测试连接」。')
    } catch (error) {
      setMessage(`打开证书下载页失败：${error instanceof Error ? error.message : String(error)}`)
    }
  }
  const test = async () => {
    const normalized = normalizedUrl
    if (!/^https?:\/\/[^\s]+$/i.test(normalized)) { setMessage('请输入有效的 http/https Server 地址。'); return }
    if (/^https?:\/\/(?:127\.0\.0\.1|localhost):47831$/i.test(normalized)) {
      setMessage('请输入 NAS 或 Docker Server 的局域网地址（例如 https://192.168.1.50:47931），不要填写本机 Bridge 地址。')
      return
    }
    try {
      const health = await fetch(`${normalized}/health`).then(r => { if (!r.ok) throw new Error(httpStatusFallbackMessage(r.status, '服务健康检查失败')); return r.json() as Promise<BridgeHealth> })
      if (health.product !== 'Local Media Manager') throw new Error('Server 类型不兼容。')
      const saved = await bridge.saveClientRuntime({ serverMode: 'Remote', serverUrl: normalized })
      setRuntime(saved)
      const server = await bridge.serverInfo()
      setInfo({ ...health, ...server }); setMessage('地址可达。局域网 API 已连接，无需设备配对。'); onRuntimeReady?.()
    } catch (error) {
      const rawDetail = error instanceof Error ? error.message : String(error)
      const detail = translateBridgeError(rawDetail)
      const certHint = normalized.toLowerCase().startsWith('https://') && (isNetworkFailure(rawDetail) || /cert|tls|ssl/i.test(rawDetail))
        ? '（如果是首次通过 HTTPS 连接 NAS，请先点击「下载 NAS 证书」，在浏览器放行并下载安装到「受信任的根证书颁发机构」后再重试）'
        : ''
      setMessage(`连接失败：${detail}${certHint}`)
    }
  }
  const local = async () => { try { const saved = await bridge.saveClientRuntime({ serverMode: 'Local', serverUrl: 'http://127.0.0.1:47831' }); setRuntime(saved); setUrl(saved.serverUrl); setInfo(undefined); setMessage('已切换为本机服务，已立即生效。'); onRuntimeReady?.() } catch (error) { setMessage(`切换失败：${error instanceof Error ? error.message : String(error)}`) } }
  return <SurfaceSection
    title="数据服务器"
    titleExtra={<HelpTip heading="远程连接说明" title="远程连接模式仅允许局域网内直连访问，不使用设备配对、访问令牌或令牌刷新机制。" />}
    description="选择运行本机服务或连接局域网 Docker / NAS 服务器。"
  >
    <Stack spacing={1.5}>
      <SettingRow
        label="运行方式"
        description={runtime.serverMode === 'Remote' ? '当前连接：Docker / NAS Server' : '当前连接：本机服务'}
        control={<Stack direction="row" spacing={1} sx={{ justifyContent: 'flex-end' }}><Button size="small" variant={runtime.serverMode === 'Local' ? 'contained' : 'outlined'} onClick={() => void local()}>本机服务</Button><Button size="small" variant={runtime.serverMode === 'Remote' ? 'contained' : 'outlined'} onClick={() => { setRuntime({ ...runtime, serverMode: 'Remote' }); if (/^https?:\/\/(?:127\.0\.0\.1|localhost):47831\/?$/i.test(url.trim())) setUrl('') }}>Docker / NAS Server</Button></Stack>}
      />
      <TextField label="服务器地址" placeholder="https://192.168.1.50:47931" value={url} onChange={e => setUrl(e.target.value)} disabled={runtime.serverMode !== 'Remote'} fullWidth helperText={runtime.serverMode === 'Remote' ? '建议使用稳定主机名（例如 my-nas.local）或当前局域网地址；地址变更后可直接修改并测试连接。' : undefined}/>
      <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', alignItems: 'center', justifyContent: 'flex-end' }}>
        <Button variant="outlined" onClick={() => void test()} disabled={runtime.serverMode !== 'Remote'}>测试连接</Button>
        <Button variant="outlined" startIcon={<CloudDownloadRoundedIcon/>} onClick={() => void openCaCert()} disabled={runtime.serverMode !== 'Remote' || !isHttpsUrl}>下载 NAS 证书</Button>
        <HelpTip
          heading="首次 HTTPS 连接证书说明（装一次管 20 年）"
          title={'1. 填写 https://<NAS地址>:47931 后点击「下载 NAS 证书」，在浏览器放行首次提示并下载 lmm-local-ca.crt（会同时把你的 NAS 局域网 IP 自动签入服务端证书）。\n2. 双击 lmm-local-ca.crt → 安装证书 → 将所有的证书都放入下列存储 → 受信任的根证书颁发机构 → 完成。\n3. 回到这里点击「测试连接」；后续 NAS 升级或更换局域网 IP 均无需重装证书。仅使用本机服务或 NAS 网页版时不需要安装证书。'}
        />
      </Stack>
      {info && <Typography color="success.main">已连接 · {info.version} · {info.platform} · Schema {info.databaseSchemaVersion}</Typography>}
      {message && <Alert severity={message.startsWith('地址可达') || message.startsWith('已切换') ? 'success' : message.startsWith('已在浏览器打开') ? 'info' : 'error'}>{message}</Alert>}
    </Stack>
  </SurfaceSection>
}

function GeneralSection({ system, setSystem, mode, setMode, search, setSearch }: {
  system: SystemSettings
  setSystem: (value: SystemSettings) => void
  mode: 'light' | 'dark'
  setMode: (value: 'light' | 'dark') => void
  search: import('@/types/settings').SearchSettings
  setSearch: (value: import('@/types/settings').SearchSettings) => void
}) {
  const isDesktop = clientCapabilities().isDesktop
  const navigate = useNavigate()
  const { surfacePreset, setSurfacePreset, accentPreset, setAccentPreset } = useColorMode()
  const effectiveSurface = mode === 'light'
    ? (surfacePreset.startsWith('light-') ? surfacePreset : 'light-classic')
    : (surfacePreset.startsWith('dark-') ? surfacePreset : 'dark-navy')
  return <Stack spacing={2}>
    <SurfaceSection
      title="系统"
      titleExtra={<HelpTip heading="语言范围说明" title="语言设置只影响 Local Media Manager 界面，不影响同步、元数据或字幕语言。" />}
      description={isDesktop ? '设置界面语言与窗口关闭方式。' : '设置界面语言。'}
    >
      <Stack spacing={1.5}>
        <SettingRow label="应用语言" description="设置界面使用的语言。" control={<Box sx={{ width: { xs: 'auto', sm: 220 }, minWidth: { xs: 148, sm: 220 }, flexShrink: 0 }}><SegmentedControl label="" value={system.language} options={[{ value: 'system', label: '跟随系统' }, { value: 'zh-CN', label: '简体中文' }]} onChange={language => setSystem({ ...system, language })}/></Box>}/>
        {isDesktop && <>
          <SettingRow label="关闭主窗口时" helpHeading="托盘说明" helpTip="托盘菜单包含显示主窗口、隐藏主窗口和退出；退出会结束主程序及 Bridge 子进程。" control={<Box sx={{ width: { xs: 'auto', sm: 220 }, minWidth: { xs: 148, sm: 220 }, flexShrink: 0 }}><SegmentedControl label="" value={system.closeBehavior} options={[{ value: 'exit', label: '退出应用' }, { value: 'minimizeToTray', label: '最小化到托盘' }]} onChange={closeBehavior => setSystem({ ...system, closeBehavior })}/></Box>}/>
          <SettingRow label="启动后最小化到托盘" description="保存后下次启动生效。" control={<SettingSwitch checked={system.startMinimizedToTray} onChange={event => setSystem({ ...system, startMinimizedToTray: event.target.checked })}/>}/>
        </>}
      </Stack>
    </SurfaceSection>
    <Box data-guide-target="settings-appearance">
    <SurfaceSection
      title="外观"
      description="背景底色与强调色独立自由搭配，点击即时预览生效。"
    >
      <Stack spacing={1.75}>
        <SettingRow
          label="页面背景"
          description="自由选择浅色或深色页面与卡片底色质感。"
          control={
            <Stack direction="row" spacing={0.75} useFlexGap sx={{ flexWrap: 'wrap', justifyContent: { xs: 'flex-start', sm: 'flex-end' } }}>
              {UI_SURFACE_OPTIONS.map((opt) => {
                const active = effectiveSurface === opt.value
                return (
                  <Button
                    key={opt.value}
                    size="small"
                    variant={active ? 'contained' : 'outlined'}
                    onClick={() => {
                      setSurfacePreset(opt.value)
                      setMode(opt.mode)
                    }}
                    startIcon={
                      <Box
                        component="span"
                        sx={{
                          width: 14,
                          height: 14,
                          borderRadius: '50%',
                          bgcolor: opt.bg,
                          border: '1.5px solid',
                          borderColor: opt.mode === 'light' ? 'rgba(15,23,42,.35)' : 'rgba(255,255,255,.45)',
                          display: 'inline-block',
                          boxShadow: `inset 5px 0 0 ${opt.paper}`,
                        }}
                      />
                    }
                    sx={{ borderRadius: 99, px: 1.35, py: 0.45, fontWeight: active ? 800 : 600 }}
                  >
                    {opt.label}
                  </Button>
                )
              })}
            </Stack>
          }
        />
        <SettingRow
          label="主题强调色"
          description="控制主按钮、导航选中态与聚焦高亮颜色，可与任意背景自由组合。"
          control={
            <Box
              sx={{
                display: 'grid',
                gridTemplateColumns: { xs: 'repeat(2, minmax(0, 1fr))', sm: 'repeat(5, minmax(0, 1fr))' },
                gap: 0.75,
                width: { xs: '100%', sm: 460 },
                maxWidth: '100%',
              }}
            >
              {UI_ACCENT_OPTIONS.map((opt) => {
                const active = accentPreset === opt.value
                const swatch = mode === 'dark' ? opt.dark : opt.light
                return (
                  <Button
                    key={opt.value}
                    size="small"
                    variant="outlined"
                    onClick={() => setAccentPreset(opt.value)}
                    startIcon={
                      <Box
                        component="span"
                        sx={{
                          width: 11,
                          height: 11,
                          borderRadius: '50%',
                          bgcolor: swatch,
                          display: 'inline-block',
                          flexShrink: 0,
                          boxShadow: active ? `0 0 0 2px ${alpha(swatch, 0.35)}` : 'none',
                        }}
                      />
                    }
                    sx={{
                      borderRadius: 99,
                      px: 1,
                      py: 0.35,
                      minWidth: 0,
                      width: '100%',
                      justifyContent: 'center',
                      whiteSpace: 'nowrap',
                      fontSize: '0.78rem',
                      fontWeight: active ? 750 : 600,
                      borderColor: active ? swatch : 'divider',
                      bgcolor: active ? alpha(swatch, mode === 'dark' ? 0.18 : 0.1) : 'transparent',
                      color: active ? swatch : 'text.primary',
                      '&:hover': {
                        borderColor: swatch,
                        bgcolor: alpha(swatch, mode === 'dark' ? 0.22 : 0.14),
                      },
                    }}
                  >
                    {opt.label}
                  </Button>
                )
              })}
            </Box>
          }
        />
        {(() => {
          const rawSort = (search.defaultSort || 'newest').trim().toLowerCase()
          const [rawBase, rawDir] = rawSort.split(':')
          const mappedField = rawBase === 'oldest'
            ? 'newest'
            : (rawBase === 'title' || rawBase === 'release' || rawBase === 'rating' || rawBase === 'size' || rawBase === 'files' ? rawBase : 'newest')
          const mappedDir: 'desc' | 'asc' = rawDir === 'asc' || rawDir === 'desc'
            ? rawDir
            : (rawBase === 'oldest' || rawBase === 'title' ? 'asc' : 'desc')
          return (
            <SettingRow
              label="影片墙默认排序"
              description="进入影片墙或点击重置筛选时默认采用的排序方式与方向，保存后生效。"
              control={
                <Stack direction="row" spacing={1} useFlexGap sx={{ alignItems: 'center', flexWrap: 'wrap', justifyContent: { xs: 'flex-start', sm: 'flex-end' } }}>
                  <TextField
                    select
                    size="small"
                    value={mappedField}
                    onChange={(event) => setSearch({ ...search, defaultSort: `${event.target.value}:${mappedDir}` })}
                    sx={{ width: { xs: 148, sm: 152 } }}
                  >
                    <MenuItem value="newest">导入时间</MenuItem>
                    <MenuItem value="title">标题</MenuItem>
                    <MenuItem value="release">发行日期</MenuItem>
                    <MenuItem value="rating">收藏评分</MenuItem>
                    <MenuItem value="size">文件大小</MenuItem>
                    <MenuItem value="files">文件数量</MenuItem>
                  </TextField>
                  <Box sx={{ width: 136, flexShrink: 0 }}>
                    <SegmentedControl
                      label=""
                      value={mappedDir}
                      options={[{ value: 'desc', label: '倒序' }, { value: 'asc', label: '正序' }]}
                      onChange={(nextDir) => setSearch({ ...search, defaultSort: `${mappedField}:${nextDir}` })}
                    />
                  </Box>
                </Stack>
              }
            />
          )
        })()}
        <SettingRow
          label="展示墙布局与预览"
          description="竖版/横屏、分页/瀑布流、卡片大小与图片来源均可在影片墙顶部实时调整。"
          control={
            <Button
              size="small"
              variant="outlined"
              color="warning"
              startIcon={<TuneRoundedIcon fontSize="small"/>}
              onClick={() => navigate('/media?openDisplay=1')}
              sx={{ borderRadius: 99, px: 1.6, minWidth: 168, fontWeight: 700, whiteSpace: 'nowrap' }}
            >
              前往影片墙调整
            </Button>
          }
        />
        <SettingRow
          label="资料完整度与问题展示"
          description="自定义「缺少信息检查项」及「多次同步无结果不展示问题」开关，可在首页规则窗实时调整。"
          control={
            <Button
              size="small"
              variant="outlined"
              color="warning"
              startIcon={<TuneRoundedIcon fontSize="small"/>}
              onClick={() => navigate('/?openHealthRules=1')}
              sx={{ borderRadius: 99, px: 1.6, minWidth: 168, fontWeight: 700, whiteSpace: 'nowrap' }}
            >
              前往首页调整
            </Button>
          }
        />
      </Stack>
    </SurfaceSection>
    </Box>
  </Stack>
}

function ImagesSection({ cachePreview, setCachePreview, onClean, onThumbs }: { cachePreview?: ImageCachePreview; setCachePreview: (v: ImageCachePreview) => void; onClean: () => void; onThumbs: () => void }) {
  return <SurfaceSection
    title="图片与缓存"
    titleExtra={<HelpTip heading="缓存安全说明" title="清理只影响 .lmm-cache 中可重建的缩略图缓存，绝不删除海报、背景图、预览图等源图。" />}
    description="清理或重建可恢复的缩略图缓存。"
  >
    <Stack spacing={1.5}>
      {cachePreview && <Alert severity="warning">预计可清理 {cachePreview.entries} 条，{formatBytes(cachePreview.bytes, { empty: '0 MB', decimals: 1 })}，缺失记录 {cachePreview.missingEntries} 条。</Alert>}
      <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', justifyContent: 'flex-end' }}>
        <Button variant="outlined" onClick={() => bridge.imageCachePreview().then(setCachePreview)}>检查缓存</Button>
        <Button color="error" variant="outlined" disabled={!cachePreview} onClick={onClean}>清理缓存</Button>
        <Button variant="outlined" onClick={onThumbs}>重建缩略图</Button>
      </Stack>
    </Stack>
  </SurfaceSection>
}
function MediaStorageSection({ metaTube, setMetaTube, scan, setScan, mediaStorage, defaults, runtimeStorage, setMediaStorage, setNotice, onMigrationFinished }: { metaTube: MetaTubeSettings; setMetaTube: (value: MetaTubeSettings) => void; scan: ScanSettings; setScan: (value: ScanSettings) => void; mediaStorage: MediaStorageSettings; defaults: MediaStorageSettings; runtimeStorage?: RuntimeStorageInfo; setMediaStorage: (v: MediaStorageSettings) => void; setNotice: (v: string, severity?: NoticeSeverity) => void; onMigrationFinished?: () => void }) {
  const navigate = useNavigate()
  const [visibleRootPath, setVisibleRootPath] = useState('')
  const [authorizedRoots, setAuthorizedRoots] = useState<MediaDirectoryListing>()
  const [authorizedRootsLoading, setAuthorizedRootsLoading] = useState(false)
  const [authorizedRootsError, setAuthorizedRootsError] = useState('')
  const [layoutDialogOpen, setLayoutDialogOpen] = useState(false)
  const [rootMigration, setRootMigration] = useState<MediaStorageRootMigrationStatus>()
  const prevRootMigActiveRef = useRef(false)
  const mappingsVersion = useVisiblePathMappings()
  const capabilities = clientCapabilities()
  const remoteServerMode = capabilities.isWeb || capabilities.isRemoteServer

  useEffect(() => {
    let disposed = false
    let timer: number | undefined
    const poll = async () => {
      try {
        const next = await bridge.mediaStorageMigrationStatus()
        if (disposed) return
        const wasActive = prevRootMigActiveRef.current
        prevRootMigActiveRef.current = next.active
        setRootMigration(next)
        if (wasActive && !next.active) {
          onMigrationFinished?.()
        }
        if (next.active) {
          timer = window.setTimeout(() => { void poll() }, 1500)
        }
      } catch {
        // Ignore transient status failures
      }
    }
    const onMigrationEvent = (event: Event) => {
      const detail = (event as CustomEvent<Partial<MediaStorageRootMigrationStatus> | undefined>).detail
      if (detail?.active) {
        prevRootMigActiveRef.current = true
        setRootMigration(current => ({
          active: true,
          taskId: detail.taskId ?? current?.taskId ?? null,
          state: detail.state ?? 'queued',
          sourceRootPath: detail.sourceRootPath ?? current?.sourceRootPath ?? null,
          targetRootPath: detail.targetRootPath ?? current?.targetRootPath ?? null,
          totalFiles: detail.totalFiles ?? current?.totalFiles ?? 0,
          copiedFiles: detail.copiedFiles ?? current?.copiedFiles ?? 0,
          skippedMissingFiles: detail.skippedMissingFiles ?? current?.skippedMissingFiles ?? 0,
          totalBytes: detail.totalBytes ?? current?.totalBytes ?? 0,
          copiedBytes: detail.copiedBytes ?? current?.copiedBytes ?? 0,
          progress: detail.progress ?? current?.progress ?? 0,
          stageMessage: detail.stageMessage ?? current?.stageMessage ?? '已加入后台队列，准备迁移…',
          oldDirectoryBytes: detail.oldDirectoryBytes ?? current?.oldDirectoryBytes ?? null,
          completedAt: detail.completedAt ?? null,
          error: null,
          completionAcknowledged: false,
        }))
        if (timer !== undefined) window.clearTimeout(timer)
        timer = window.setTimeout(() => { void poll() }, 600)
      } else if (detail && detail.active === false) {
        const wasActive = prevRootMigActiveRef.current
        prevRootMigActiveRef.current = false
        setRootMigration(current => current ? { ...current, ...detail, active: false } : undefined)
        if (wasActive) onMigrationFinished?.()
      }
    }
    window.addEventListener(LMM_MEDIA_ROOT_MIGRATION_EVENT, onMigrationEvent)
    void poll()
    return () => {
      disposed = true
      window.removeEventListener(LMM_MEDIA_ROOT_MIGRATION_EVENT, onMigrationEvent)
      if (timer !== undefined) window.clearTimeout(timer)
    }
  }, [onMigrationFinished])

  const rootMigrationActive = Boolean(rootMigration?.active)
  const reloadAuthorizedRoots = useCallback(async (signal?: AbortSignal) => {
    if (!remoteServerMode) return
    setAuthorizedRootsLoading(true)
    setAuthorizedRootsError('')
    try {
      const value = await bridge.mediaDirectories('/media-roots')
      if (!signal?.aborted) setAuthorizedRoots(value)
    } catch (reason) {
      if (!signal?.aborted) {
        setAuthorizedRoots(undefined)
        setAuthorizedRootsError(reason instanceof Error ? reason.message : '')
      }
    } finally {
      if (!signal?.aborted) setAuthorizedRootsLoading(false)
    }
  }, [remoteServerMode])
  useEffect(() => {
    if (!remoteServerMode) return
    const controller = new AbortController()
    void reloadAuthorizedRoots(controller.signal)
    return () => { controller.abort() }
  }, [remoteServerMode, runtimeStorage?.changeMethod, reloadAuthorizedRoots])
  useEffect(() => {
    if (!remoteServerMode || !mediaStorage.rootPath) {
      setVisibleRootPath('')
      return
    }
    const localFormatted = formatVisiblePath(mediaStorage.rootPath)
    if (localFormatted && localFormatted !== mediaStorage.rootPath) {
      setVisibleRootPath(localFormatted)
      return
    }
    let active = true
    void describeFolder(mediaStorage.rootPath).then(value => { if (active) setVisibleRootPath(value) }).catch(() => undefined)
    return () => { active = false }
  }, [remoteServerMode, mediaStorage.rootPath, mappingsVersion])
  const [pickerOpen, setPickerOpen] = useState(false)
  const [authorizingFnos, setAuthorizingFnos] = useState(false)
  const [authProgress, setAuthProgress] = useState('')
  const [authError, setAuthError] = useState('')
  const [authGuidance, setAuthGuidance] = useState('')
  const authPollRef = useRef<number | undefined>(undefined)
  const authPollAliveRef = useRef(true)
  useEffect(() => {
    authPollAliveRef.current = true
    return () => {
      authPollAliveRef.current = false
      if (authPollRef.current !== undefined) {
        window.clearInterval(authPollRef.current)
        authPollRef.current = undefined
      }
    }
  }, [])
  const chooseRoot = async () => {
    try {
      if (remoteServerMode) { setPickerOpen(true); return }
      const selected = await selectFolder({ purpose: 'local-directory', title: '选择媒体资源存储文件夹' })
      if (selected) setMediaStorage({ ...mediaStorage, rootPath: selected.path })
    } catch (reason) {
      setNotice((reason as Error).message)
    }
  }
  const stopFnosAuthPoll = () => {
    if (authPollRef.current !== undefined) {
      window.clearInterval(authPollRef.current)
      authPollRef.current = undefined
    }
  }
  const handleAuthorizeFnosFolder = async () => {
    if (authorizingFnos) return
    setAuthorizingFnos(true)
    setAuthError('')
    setAuthGuidance('')
    setAuthProgress('正在打开飞牛「应用设置」…')
    stopFnosAuthPoll()
    try {
      const baseline = new Set(
        (await bridge.mediaDirectories('/media-roots').catch(() => undefined))?.directories.map(directory => directory.path) ?? [],
      )
      await openFnosAppSettings()
      if (!authPollAliveRef.current) return
      setAuthProgress('')
      setAuthGuidance('已打开飞牛「应用设置」，请切换到「可访问的文件」添加或勾选媒体目录并点击保存；系统约 10～15 秒自动挂载，列表会自动刷新（也可点击「重新检测」）。')
      let ticks = 0
      let inFlight = false
      authPollRef.current = window.setInterval(() => {
        if (inFlight) return
        ticks += 1
        if (ticks > 20) {
          stopFnosAuthPoll()
          return
        }
        inFlight = true
        void bridge.mediaDirectories('/media-roots')
          .then(listing => {
            if (!authPollAliveRef.current) return
            const current = new Set(listing.directories.map(directory => directory.path))
            const changed = current.size !== baseline.size || Array.from(current).some(path => !baseline.has(path))
            if (!changed) return
            stopFnosAuthPoll()
            setAuthorizedRoots(listing)
            setAuthGuidance('')
            setNotice('已检测到新授权的媒体目录，列表已自动刷新。')
          })
          .catch(() => undefined)
          .finally(() => { inFlight = false })
      }, 3_000)
    } catch (reason) {
      setAuthProgress('')
      const msg = reason instanceof Error ? reason.message : String(reason)
      setAuthError(msg)
      setNotice(msg, 'warning')
    } finally {
      setAuthorizingFnos(false)
    }
  }
  const openRoot = () => {
    if (!capabilities.canOpenLocalFolder) {
      setNotice('远程媒体无法直接打开文件位置。')
      return
    }
    desktopPlatform.openDirectory(mediaStorage.rootPath).then(setNotice).catch((reason: Error) => setNotice(reason.message))
  }
  return <Stack spacing={2}>
    <AuthorizedDirectoryDialog open={pickerOpen} title="选择媒体文件夹" fnosManaged={Boolean(runtimeStorage?.fnosManaged)} onClose={() => setPickerOpen(false)} onSelect={path => setMediaStorage({ ...mediaStorage, rootPath: path })}/>
    {remoteServerMode && <SurfaceSection
      title={runtimeStorage?.changeMethod === 'DockerCompose' ? 'Docker 挂载媒体目录' : '媒体目录授权'}
      titleExtra={<HelpTip heading={runtimeStorage?.changeMethod === 'DockerCompose' ? 'Docker 挂载说明' : 'fnOS 媒体授权说明'} title={runtimeStorage?.changeMethod === 'DockerCompose'
        ? '请在 Docker Compose 的 volumes 中挂载宿主目录到 /media-roots/<名称>，例如 /volume1/movies:/media-roots/movies，增减目录后重建容器生效。'
        : '点击「授权新媒体目录」会打开飞牛「应用设置 → 可访问的文件」，添加并保存后约 10～15 秒自动同步挂载（无需手动重启应用），此后其下新增子目录直接可见。建议一次性授权顶层媒体根文件夹。'} />}
      description={runtimeStorage?.changeMethod === 'DockerCompose'
        ? '自动识别挂载到 /media-roots/ 下的目录。'
        : '管理 NAS 已授权访问的媒体根目录。'}
      action={
        <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap' }}>
          {!authorizedRootsLoading && (
            <Button size="small" variant="text" startIcon={<RefreshRoundedIcon/>} onClick={() => { setAuthError(''); setAuthGuidance(''); stopFnosAuthPoll(); void reloadAuthorizedRoots() }}>重新检测</Button>
          )}
          {runtimeStorage?.fnosManaged && capabilities.isWeb && (
            <Button size="small" variant="outlined" disabled={authorizingFnos} onClick={() => void handleAuthorizeFnosFolder()}>
              {authorizingFnos ? '打开应用设置中…' : '授权新媒体目录'}
            </Button>
          )}
        </Stack>
      }
    >
      <Stack spacing={1}>
        {authorizedRootsLoading
          ? <Typography variant="body2" color="text.secondary">正在检测挂载目录…</Typography>
          : authorizedRoots?.available && authorizedRoots.directories.length > 0
            ? <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap' }}>{authorizedRoots.directories.map(item => <Chip key={item.path} label={item.name}/>)}</Stack>
            : <Typography variant="body2" color="text.secondary">{authorizedRoots?.message || authorizedRootsError || (runtimeStorage?.changeMethod === 'DockerCompose'
              ? '尚未检测到挂载到 /media-roots/ 的媒体目录。请在 Docker Compose 中配置挂载并重启容器。'
              : '尚未读取到已授权的媒体根目录。可点击右上角「授权新媒体目录」，在飞牛「应用设置 → 可访问的文件」中添加并保存顶层媒体文件夹。')}</Typography>}
        {authorizingFnos && (
          <Stack spacing={0.5}>
            <LinearProgress/>
            <Typography variant="caption" color="primary.main">{authProgress || '正在打开应用设置…'}</Typography>
          </Stack>
        )}
        {authGuidance && (
          <Alert severity="info" onClose={() => setAuthGuidance('')}>
            <Typography variant="body2">{authGuidance}</Typography>
          </Alert>
        )}
        {authError && (
          <Alert severity="warning" onClose={() => setAuthError('')}>
            <Typography variant="body2">{authError}</Typography>
            {!authError.includes('应用中心') && (
              <Typography variant="caption" sx={{ display: 'block', mt: 0.5 }}>{FNOS_AUTH_FALLBACK_HINT}</Typography>
            )}
          </Alert>
        )}
      </Stack>
    </SurfaceSection>}
    <SurfaceSection
      title="扫描与同步"
      titleExtra={<HelpTip heading="同步与数据保护原则" title={'• 同步元数据：只补缺，不覆盖已有内容。\n• 重新同步：覆盖同步元数据和同步资源。\n• 受保护数据：收藏、评分、自定义标签、播放记录始终受保护。\n• NFO 固定生成独立 .nfo 文件；若元数据错误，请重新同步或重新导入 NFO。'} />}
      description="控制扫描文件过滤、自动同步与失败保护。"
    >
      <Stack spacing={1.25}>
        <SettingRow
          label="最小影片文件大小（MB）"
          description="忽略小于此大小的视频文件；0 表示不跳过"
          helpHeading="文件过滤说明"
          helpTip="可用于自动跳过广告短片或样片文件，按实际视频体积判断（同时作用于本地盘与远程网盘）；修改保存后从下次扫描生效，此前已入库的小文件重扫标为缺失后点「清理缺失记录」即可移除。"
          control={
            <TextField
              type="number"
              size="small"
              value={scan.minFileSizeMb}
              onChange={event => {
                const parsed = Number(event.target.value)
                setScan({ ...scan, minFileSizeMb: Number.isFinite(parsed) ? parsed : 0 })
              }}
              slotProps={{ htmlInput: { min: 0, max: 1048576, step: 1 } }}
              sx={{ width: 140 }}
            />
          }
        />
        <Divider/>
        <SettingRow label="扫描后自动同步" description="扫描完成后自动补全元数据" control={<SettingSwitch checked={metaTube.autoExecute} onChange={event => setMetaTube({ ...metaTube, autoExecute: event.target.checked })}/>}/>
        <SettingRow
          label="失败 3 次后暂停自动同步"
          description="连续无匹配或资源不存在后跳过自动重试"
          helpHeading="失败统计范围"
          helpTip={'仅统计自动同步中的番号不可用、无匹配结果和资源不存在。\n代理未开启、Docker 未启动、网络或网络盘异常、图片与 NFO 写入失败均不计入；手动同步始终可用。'}
          control={<SettingSwitch disabled={!metaTube.autoExecute} checked={metaTube.skipRepeatedResourceFailures} onChange={event => setMetaTube({ ...metaTube, skipRepeatedResourceFailures: event.target.checked })}/>}/>
        <Divider/>
        <Box data-guide-target="settings-media-auto-capture">
        <SettingRow
          label="自动生成截图与临时封面"
          description="关闭后仅按需手动截屏；扫描、同步与定时任务不再自动截屏。"
          helpHeading="手动触发模式说明"
          helpTip={'开启（默认）：按既有插件与自动化设置执行自动截图和无海报临时封面兜底。\n关闭（仅手动触发）：统一停用导入后自动截图、同步后临时封面兜底与凌晨 01:45 缺失截图自动补全；详情页「截取画面」「制作 GIF」及智能整理「一键补全缺失截图」等手动入口始终可用。'}
          control={<SettingSwitch checked={scan.autoScreenshotAndCoverEnabled !== false} onChange={event => setScan({ ...scan, autoScreenshotAndCoverEnabled: event.target.checked })}/>}/>
        </Box>
        <Divider/>
        <Box data-guide-target="settings-media-animated">
        <SettingRow
          label="动图（GIF 截图）生成格式"
          description="默认 GIF 兼容广；动态 WebP 真彩清晰且体积省一半。"
          helpHeading="动图格式对比"
          helpTip={'• 普通 GIF（.gif · 默认）：传统通用格式，老旧软件与聊天工具兼容性最好。\n• 动态 WebP（.webp · 推荐）：真彩色无 256 色颗粒感、体积通常只有 GIF 的 1/3～1/2，Windows / Mac / 手机相册与主流浏览器均原生支持。\n• 同时作用于播放器内制作动图与影片墙右键/后台生成动图。'}
          control={<AnimatedFormatInlineControl/>}/>
        </Box>
        <Divider/>
        <SettingRow
          label="扫描后自动补全字幕"
          description="默认关闭；开启后扫描完自动为标准库无字幕有番号影片联网检索外挂字幕"
          helpHeading="字幕优先级与防重叠规则"
          helpTip={'• 本地外挂字幕永远优先：每次扫描都会先原地识别媒体库中的 .srt/.ass/.ssa/.vtt 字幕（如需移入软件目录可在标准影片库编辑中开启）。\n• 仅对仍无字幕、且未自带字幕（-C / _C / 中字 / 已有「字幕」标签）的标准库有番号影片联网检索所选语言字幕。\n• 绝不覆盖已有本地字幕；全程单并发慢速随机间隔，遇限流自动退避并保留断点续跑。'}
          control={<SettingSwitch checked={Boolean(scan.autoDownloadSubtitlesAfterScan)} onChange={event => setScan({ ...scan, autoDownloadSubtitlesAfterScan: event.target.checked })}/>}/>
        <SettingRow
          label="字幕下载语言"
          description="详情页搜索、批量补全、扫描后补全与定时字幕同步统一使用此语言"
          helpHeading="字幕下载优先级说明"
          helpTip={'本地外挂字幕永远优先于在线下载：扫描先归位媒体库本地字幕，仅对仍无字幕且非 -C / 中字自带字幕的标准番号影片按此处所选语言联网补全，绝不覆盖已有字幕。'}
          control={
            <TextField
              select
              size="small"
              value={scan.subtitleDownloadLanguage ?? 'zh-CN'}
              onChange={event => setScan({ ...scan, subtitleDownloadLanguage: event.target.value as 'zh-CN' | 'zh-TW' | 'ja' | 'en' })}
              sx={{ width: 160 }}
            >
              <MenuItem value="zh-CN">简体中文（默认）</MenuItem>
              <MenuItem value="zh-TW">繁体中文</MenuItem>
              <MenuItem value="ja">日文</MenuItem>
              <MenuItem value="en">英文</MenuItem>
            </TextField>
          }/>
      </Stack>
    </SurfaceSection>
    {capabilities.canOpenLocalFolder && mediaStorage.usingFallbackDefault && <Typography variant="caption" color="text.secondary">检测到默认数据目录不可写，当前默认使用“我的文档\Local Media Manager\MediaStorage”。</Typography>}
    <SurfaceSection
      title={remoteServerMode ? '媒体资源存储目录' : '媒体资源根目录'}
      titleExtra={<HelpTip heading={remoteServerMode ? 'NAS 存储挂载说明' : 'Windows 存储目录说明'} title={remoteServerMode ? '由 Docker 持久卷提供，保存同步生成的海报、缩略图、背景图、预览图、截图、GIF、NFO 与托管外挂字幕；fnOS 更换目录保存时会自动复制迁移已有资源，并把所选 NAS 目录挂载到 /media-storage。' : '仅用于保存软件同步生成的图片、NFO 与托管外挂字幕；更换目录保存时会自动复制迁移已有资源。'} />}
      description="仅用于存储同步图片与 NFO，不会移动或修改你的电影原文件。"
      action={
        <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center' }}>
          <Button size="small" variant="text" color="inherit" onClick={() => setLayoutDialogOpen(true)}>目录结构</Button>
          <HelpTip heading="两种目录结构说明" title={'【集中托管模式】不碰原片，所有资源按 Emby / 飞牛规范保存在 <媒体资源根目录>/<影片编号>/ 下，后续放入影片即可直接识别。\n【自动归档影片模式】在标准库影片目录内按 <番号/片名>/ 存放原片、poster/fanart/thumb、extrafanart/、字幕与 <原片名>.nfo；wallcrop 仍保存在软件资源目录。'} />
        </Stack>
      }
    >
      <Stack spacing={1.5}>
        {remoteServerMode && <SettingRow label="已选择 NAS 目录" helpHeading="显示说明" helpTip="这里显示 fnOS 返回的实际可见目录；后台保存的挂载标识不会展示给用户。" control={<TextField size="small" fullWidth label="已选择 NAS 目录" value={visibleRootPath || (mediaStorage.rootPath ? '正在读取目录名称…' : '未选择')} slotProps={{ input: { readOnly: true } }}/>}/>}
        {!remoteServerMode && (
          <SettingRow
            label="当前位置"
            helpHeading="目录迁移说明"
            helpTip="可点击「更换文件夹」选择，也可直接输入或粘贴本机目录路径；更换目录保存时会在后台低扰动流式校验复制已有图片、NFO 与托管字幕，完成后自动切换并提示旧目录占用空间。"
            control={<TextField
              size="small"
              fullWidth
              label="当前位置"
              disabled={rootMigrationActive}
              value={mediaStorage.rootPath}
              placeholder={defaults.rootPath || '默认位置'}
              onChange={(event) => setMediaStorage({ ...mediaStorage, rootPath: event.target.value })}
            />}
          />
        )}
        <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', justifyContent: 'flex-end' }}>
          <Button
            variant="outlined"
            disabled={rootMigrationActive}
            startIcon={rootMigrationActive ? <CircularProgress size={14} color="inherit" /> : undefined}
            onClick={chooseRoot}
            sx={{ whiteSpace: 'nowrap', flexShrink: 0 }}
          >
            {rootMigrationActive
              ? (rootMigration && rootMigration.progress > 0 ? `正在迁移中 ${Math.round(rootMigration.progress)}%` : '正在迁移中…')
              : (remoteServerMode ? '选择 NAS 目录' : '更换文件夹')}
          </Button>
          {capabilities.canOpenLocalFolder && <Button variant="outlined" onClick={openRoot}>打开文件夹</Button>}
          <Button
            variant="text"
            disabled={rootMigrationActive}
            onClick={() => setMediaStorage({ ...mediaStorage, rootPath: remoteServerMode ? SERVER_MEDIA_STORAGE_ROOT : defaults.rootPath })}
          >
            使用默认路径
          </Button>
        </Stack>
        {rootMigrationActive && rootMigration && (
          <Alert
            severity="info"
            action={
              <Button size="small" color="inherit" onClick={() => navigate('/tasks')}>
                前往任务中心
              </Button>
            }
          >
            <Stack spacing={0.75}>
              <Typography variant="body2" sx={{ fontWeight: 600 }}>
                {rootMigration.stageMessage || '媒体资源根目录正在后台低扰动迁移中…'}
              </Typography>
              <LinearProgress
                variant={rootMigration.progress > 0 ? 'determinate' : 'indeterminate'}
                value={rootMigration.progress}
                sx={{ borderRadius: 99, height: 6 }}
              />
              <Typography variant="caption" color="text.secondary">
                迁移期间暂不可连续更换目录；如需改选其他目录，请先前往「任务中心」取消当前迁移任务后再重新选择。
              </Typography>
            </Stack>
          </Alert>
        )}
        {!rootMigrationActive && rootMigration?.state === 'failed' && (
          <Alert
            severity="error"
            action={
              <Button size="small" color="inherit" onClick={() => navigate('/tasks')}>
                查看任务日志
              </Button>
            }
          >
            {rootMigration.stageMessage || rootMigration.error || '媒体资源根目录迁移失败，原目录与设置未改动。'}
          </Alert>
        )}
        {capabilities.canOpenLocalFolder && mediaStorage.rootPath && <Box component="details"><Typography component="summary" variant="caption" color="text.secondary" sx={{ cursor: 'pointer' }}>高级信息</Typography><Typography variant="caption" color="text.secondary">本机路径：{mediaStorage.rootPath}</Typography></Box>}
      </Stack>
    </SurfaceSection>
    <Dialog open={layoutDialogOpen} onClose={() => setLayoutDialogOpen(false)} fullWidth maxWidth="sm">
      <DialogTitle sx={{ display: 'flex', alignItems: 'center', gap: 0.75 }}>
        <span>媒体目录结构说明</span>
        <HelpTip title="支持「资源集中托管」与「标准自动归档影片」双模式；只读/本地/文件夹库始终保持原片不动。" />
      </DialogTitle>
      <DialogContent dividers>
        <Stack spacing={2}>
          <Stack spacing={1}>
            <Typography variant="subtitle2" sx={{ fontWeight: 700 }}>
              模式 1：资源集中托管（默认 · 不碰原片）
            </Typography>
            <Typography variant="caption" color="text.secondary" sx={{ fontWeight: 600 }}>
              示例路径：{remoteServerMode ? `${visibleRootPath || formatVisiblePath(mediaStorage.rootPath || '/media-storage')} > ABC-123` : `${mediaStorage.rootPath || 'MediaStorage'}/ABC-123/`}
            </Typography>
            <Paper variant="outlined" sx={{ p: 1.25, borderRadius: 2, bgcolor: 'action.hover' }}>
              <Box component="ul" sx={{ m: 0, pl: 2.25, color: 'text.secondary', '& li': { mb: 0.25 }, '& li:last-of-type': { mb: 0 } }}>
                {[
                  'poster.jpg（海报）',
                  'thumb.jpg（缩略图）',
                  'fanart.jpg（背景图）',
                  'ABC-123-wallcrop.jpg（影片墙裁切图）',
                  'extrafanart/（剧照、预览图、截图与 GIF 动图）',
                  'ABC-123.nfo（NFO 元数据，对齐原视频名）',
                  'ABC-123.srt（托管外挂字幕，同目录存放，兼容读取旧 subtitles/）',
                ].map(item => <Typography component="li" variant="caption" key={item} sx={{ fontSize: '0.78rem', lineHeight: 1.55 }}>{item}</Typography>)}
              </Box>
              <Typography variant="caption" sx={{ display: 'block', mt: 1, fontWeight: 700 }} color="success.main">
                不移动影片原文件位置（原片保留在原文件夹不动）
              </Typography>
            </Paper>
          </Stack>
          <Stack spacing={1}>
            <Typography variant="subtitle2" sx={{ fontWeight: 700 }}>
              模式 2：标准自动归档影片（影音一体 · 兼容 Emby / Jellyfin / Kodi / 飞牛影视）
            </Typography>
            <Typography variant="caption" color="text.secondary" sx={{ fontWeight: 600 }}>
              示例路径：当前媒体库 / ABC-123 /
            </Typography>
            <Paper variant="outlined" sx={{ p: 1.25, borderRadius: 2, bgcolor: 'action.hover' }}>
              <Box component="ul" sx={{ m: 0, pl: 2.25, color: 'text.secondary', '& li': { mb: 0.25 }, '& li:last-of-type': { mb: 0 } }}>
                {[
                  'ABC-123.mp4（影片原文件）',
                  'ABC-123.nfo（Emby / Jellyfin 标准配套 NFO）',
                  'poster.jpg（海报）',
                  'fanart.jpg（背景图）',
                  'thumb.jpg（缩略图）',
                  'extrafanart/（剧照、预览图、截图与 GIF 动图）',
                  'ABC-123.srt（同目录外挂字幕）',
                  '影片墙裁切图（wallcrop）仍保存在软件资源目录，不污染媒体库文件夹',
                ].map(item => <Typography component="li" variant="caption" key={item} sx={{ fontSize: '0.78rem', lineHeight: 1.55 }}>{item}</Typography>)}
              </Box>
            </Paper>
          </Stack>
        </Stack>
      </DialogContent>
      <DialogActions><Button variant="contained" onClick={() => setLayoutDialogOpen(false)}>关闭</Button></DialogActions>
    </Dialog>
  </Stack>
}
function PlaybackSection({ playback, setPlayback, isMobile }: { playback: PlaybackSettings; setPlayback: (v: PlaybackSettings) => void; isMobile: boolean }) {
  const capabilities = clientCapabilities()
  const [pickerError, setPickerError] = useState('')
  const [hwStatus, setHwStatus] = useState<{ available: boolean; backend: string; summary: string }>()
  useEffect(() => {
    let active = true
    void bridge.hardwareAccelStatus().then(res => { if (active) setHwStatus(res) }).catch(() => undefined)
    return () => { active = false }
  }, [playback.hardwareTranscodeMode])
  const choosePlayer = async () => {
    try {
      setPickerError('')
      const selected = await selectFile('executable', '.exe')
      if (selected?.path) setPlayback({ ...playback, playerPath: selected.path, useSystemDefault: false })
    } catch (reason) { setPickerError((reason as Error).message) }
  }
  const hasDesktopCustomPlayer = Boolean(playback.playerPath.trim()) && !playback.useSystemDefault
  const playerName = hasDesktopCustomPlayer ? pathBaseName(playback.playerPath, '软件内置播放器（默认）') : '软件内置播放器（默认）'
  const webKind = playback.webPlayerKind ?? 'default'
  const webTemplate = playback.webCustomPlayerTemplate ?? ''
  const webTemplateInvalid = webKind === 'custom' && Boolean(webTemplate.trim()) && !buildCustomPlayerHref(webTemplate, 'https://example.invalid/v.mp4')
  return <SurfaceSection
    title="播放器"
    titleExtra={<HelpTip heading="设置持久化说明" title="这些偏好保存在当前 LMM 数据库中，软件升级时随现有设置保留。" />}
    description="选择默认播放器并配置内置播放器习惯。"
  ><Stack spacing={1.5}>
    {capabilities.canUseExternalPlayer && <>
      <SettingRow
        label="自定义播放器"
        description="未设置时使用软件内置播放器"
        helpHeading="自定义播放器说明"
        helpTip="可指定 Windows 外部播放器（.exe）；未设置时自动使用软件内置播放器，下方所有播放偏好均生效。"
        control={
          <Stack direction="row" spacing={1} sx={{ alignItems: 'center', width: '100%', minWidth: 0 }}>
            <Tooltip title={hasDesktopCustomPlayer ? playback.playerPath : '当前使用软件内置播放器'}>
              <TextField
                size="small"
                fullWidth
                value={playerName}
                slotProps={{ input: { readOnly: true } }}
              />
            </Tooltip>
            <Button variant="outlined" size="small" onClick={() => void choosePlayer()} sx={{ flexShrink: 0, whiteSpace: 'nowrap' }}>
              选择播放器
            </Button>
            {hasDesktopCustomPlayer && (
              <Button
                variant="text"
                size="small"
                color="inherit"
                onClick={() => setPlayback({ ...playback, playerPath: '', useSystemDefault: true })}
                sx={{ flexShrink: 0, whiteSpace: 'nowrap' }}
              >
                恢复默认
              </Button>
            )}
          </Stack>
        }
      />
      {pickerError && <Alert severity="warning">{pickerError}</Alert>}
      <Divider/>
    </>}
    {capabilities.isWeb && !isMobile && <>
      <SettingRow
        label="自定义播放器"
        description="仅对当前电脑浏览器生效，不影响手机端"
        helpHeading="自定义播放器说明"
        helpTip="未设置时使用网页内置默认播放器，上方选择外部桌面播放器或自定义 URL 协议唤起本机播放器；下方悬浮窗/快进/进度选项仅在内置播放器播放时生效。"
        control={
          <Stack direction="row" spacing={1} sx={{ alignItems: 'center', width: '100%', minWidth: 0 }}>
            <TextField
              select
              size="small"
              fullWidth
              value={webKind}
              onChange={(event) => {
                const nextKind = event.target.value as WebDesktopPlayerKind
                setPlayback({
                  ...playback,
                  webPlayerKind: nextKind,
                  ...(nextKind === 'default' ? { webCustomPlayerTemplate: '' } : {}),
                })
              }}
            >
              <MenuItem value="default">默认（网页内置播放器）</MenuItem>
              <MenuItem value="potplayer">PotPlayer</MenuItem>
              <MenuItem value="vlc">VLC</MenuItem>
              <MenuItem value="iina">IINA（macOS）</MenuItem>
              <MenuItem value="native">浏览器新窗口</MenuItem>
              <MenuItem value="custom">自定义协议模板</MenuItem>
            </TextField>
            {webKind !== 'default' && (
              <Button
                variant="text"
                size="small"
                color="inherit"
                onClick={() => setPlayback({ ...playback, webPlayerKind: 'default', webCustomPlayerTemplate: '' })}
                sx={{ flexShrink: 0, whiteSpace: 'nowrap' }}
              >
                恢复默认
              </Button>
            )}
          </Stack>
        }
      />
      {webKind === 'custom' && (
        <TextField
          size="small"
          fullWidth
          label="自定义播放器协议模板"
          placeholder="例如 potplayer://{url}、mpv://{url} 或 vlc://"
          value={webTemplate}
          onChange={(event) => setPlayback({ ...playback, webCustomPlayerTemplate: event.target.value })}
          error={webTemplateInvalid}
          helperText={webTemplateInvalid ? '请输入合法的自定义协议前缀或包含 {url} / {encodedUrl} 的模板。' : '留空时自动使用网页内置默认播放器；支持 {url} / {encodedUrl} 占位符或直接填写协议前缀。'}
        />
      )}
      <Divider/>
    </>}
    <SettingRow label="记住播放器位置" description="下次打开播放器时恢复窗口位置。" control={<SettingSwitch checked={playback.rememberPosition} onChange={event => setPlayback({ ...playback, rememberPosition: event.target.checked })}/>}/>
    <SettingRow label="记住播放器大小" description="下次打开播放器时恢复窗口尺寸。" control={<SettingSwitch checked={playback.rememberSize} onChange={event => setPlayback({ ...playback, rememberSize: event.target.checked })}/>}/>
    <SettingRow label="默认播放模式" description="选择播放器打开时的窗口模式。" control={<Box sx={{ width: { xs: 'auto', sm: 220 }, minWidth: { xs: 148, sm: 220 } }}><SegmentedControl label="" value={playback.defaultMode} options={[{ value: 'floating', label: '悬浮窗口' }, { value: 'fullscreen', label: '全屏播放' }]} onChange={defaultMode => setPlayback({ ...playback, defaultMode })}/></Box>}/>
    <SettingRow label="快进一次" description="右方向键或快进操作跳过的时间。" control={<Box sx={{ width: { xs: '100%', sm: 220 } }}><SegmentedControl label="" value={String(playback.seekForwardSeconds)} options={[5, 10, 20, 30, 60].map(item => ({ value: String(item), label: String(item) }))} onChange={next => setPlayback({ ...playback, seekForwardSeconds: Number(next) })}/></Box>}/>
    <SettingRow label="快退一次" description="左方向键或快退操作返回的时间。" control={<Box sx={{ width: { xs: '100%', sm: 220 } }}><SegmentedControl label="" value={String(playback.seekBackwardSeconds)} options={[3, 5, 10, 20, 30].map(item => ({ value: String(item), label: String(item) }))} onChange={next => setPlayback({ ...playback, seekBackwardSeconds: Number(next) })}/></Box>}/>
    <SettingRow label="记住播放进度" description="下次打开同一影片时从上次位置继续播放。" control={<SettingSwitch checked={playback.rememberProgress} onChange={event => setPlayback({ ...playback, rememberProgress: event.target.checked })}/>}/>
    <SettingRow label="播完自动播放下一部" description="播放结束自动续播合集下一集、下一段或下一部。" control={<SettingSwitch checked={playback.autoPlayNext} onChange={event => setPlayback({ ...playback, autoPlayNext: event.target.checked })}/>}/>
    <SettingRow label="记住播放音量" description="下次打开播放器时恢复上次音量。" control={<SettingSwitch checked={playback.rememberVolume} onChange={event => setPlayback({ ...playback, rememberVolume: event.target.checked })}/>}/>
    <SettingRow label="默认静音播放" description="每次打开影片时默认以静音开始播放。" control={<SettingSwitch checked={playback.defaultMuted} onChange={event => setPlayback({ ...playback, defaultMuted: event.target.checked })}/>}/>
    <Box data-guide-target="settings-playback-subtitle">
    <SettingRow
      label="字幕字号"
      description="内置播放器外挂字幕大小（16–56px，默认 40px）。"
      control={
        <Stack direction="row" spacing={1.25} sx={{ alignItems: 'center', width: { xs: '100%', sm: 240 } }}>
          <Slider
            size="small"
            min={16}
            max={56}
            step={2}
            value={Math.min(56, Math.max(16, playback.subtitleFontSize ?? 40))}
            aria-label="字幕字号"
            onChange={(_, value) => {
              const next = Array.isArray(value) ? value[0] : value
              setPlayback({ ...playback, subtitleFontSize: Math.min(56, Math.max(16, Math.round(next))) })
            }}
            sx={{ flex: 1 }}
          />
          <Typography variant="body2" sx={{ fontWeight: 700, minWidth: 38, textAlign: 'right', fontVariantNumeric: 'tabular-nums' }}>
            {Math.min(56, Math.max(16, playback.subtitleFontSize ?? 40))}px
          </Typography>
          {(playback.subtitleFontSize ?? 40) !== 40 && (
            <Button size="small" onClick={() => setPlayback({ ...playback, subtitleFontSize: 40 })} sx={{ minWidth: 'auto', px: 0.75 }}>
              重置
            </Button>
          )}
        </Stack>
      }
    />
    </Box>
    <Box data-guide-target="settings-playback-transcode">
    <SettingRow
      label="硬件加速转码"
      description="自动探测显卡/核显硬编（Linux VAAPI / Windows NVENC·QSV·AMF）；无硬编或异常自动回退低扰动 CPU 软解。"
      control={
        <Box sx={{ width: { xs: 'auto', sm: 220 }, minWidth: { xs: 156, sm: 220 } }}>
          <SegmentedControl
            label=""
            value={playback.hardwareTranscodeMode === 'off' ? 'off' : 'auto'}
            options={[{ value: 'auto', label: '自动' }, { value: 'off', label: '关闭（仅 CPU）' }]}
            onChange={hardwareTranscodeMode => setPlayback({ ...playback, hardwareTranscodeMode })}
          />
        </Box>
      }
    />
    {hwStatus?.summary && (
      <Typography variant="caption" color={hwStatus.available ? 'success.main' : 'text.secondary'} sx={{ display: 'block', mt: -0.75 }}>
        当前检测：{hwStatus.summary}
      </Typography>
    )}
    <SettingRow
      label="软解转码清晰度"
      description="仅 CPU 软解时生效；选「720p 流畅」可降卡顿，直放与核显始终原画。"
      control={
        <Box sx={{ width: { xs: 'auto', sm: 220 }, minWidth: { xs: 156, sm: 220 } }}>
          <SegmentedControl
            label=""
            value={playback.softwareTranscodeResolution === '720p' ? '720p' : 'original'}
            options={[{ value: 'original', label: '原画' }, { value: '720p', label: '720p 流畅' }]}
            onChange={softwareTranscodeResolution => setPlayback({ ...playback, softwareTranscodeResolution })}
          />
        </Box>
      }
    />
    </Box>
  </Stack></SurfaceSection>
}
function ShortcutSection({ system, setSystem }: { system: SystemSettings; setSystem: (value: SystemSettings) => void }) {
  const keys = [
    ['←', '影片墙上一页', '仅列表聚焦且无弹窗/输入框时生效'],
    ['→', '影片墙下一页', '仅列表聚焦且无弹窗/输入框时生效'],
    ['Space', '播放器播放 / 暂停', '播放器打开时切换播放状态'],
    ['← / →', '播放器快退 / 快进', '按播放器设置中的快退和快进时长调整'],
    ['↑ / ↓', '播放器音量调整', '播放器打开时每次调整 5% 音量（也可用鼠标滚轮）'],
    ['M', '播放器静音切换', '播放器打开时切换静音'],
    ['S', '播放器一键截图', '播放器打开时截取当前画面并置顶锁定'],
    ['F', '播放器全屏切换', '播放器打开时进入或退出全屏'],
    ['Ctrl+G', '聚焦页码输入', '仅影片墙分页出现时可用'],
    ['Enter', '确认搜索或页码输入', '仅当前输入控件内生效'],
    ['Esc', '关闭播放器或弹层', '播放器打开时关闭播放器；其他场景交给当前弹层或输入框'],
    ['Ctrl+F', '聚焦搜索', '作为可管理快捷键列入；当前页面级搜索框不会抢输入焦点'],
    ['Delete', '危险删除', '默认不启用，只能通过 Safe Delete 确认流程'],
  ]
  return <SurfaceSection
    title="快捷键"
    titleExtra={<HelpTip heading="防误触说明" title="输入框、弹窗和菜单打开时不会误触发页面级快捷键；可在下方开关全局快捷键。" />}
    description="管理页面翻页与内置播放器快捷键。"
  >
    <Stack spacing={1.5}>
       <SettingRow label="启用全局快捷键" description="关闭后禁用页面级快捷键，播放器内部操作仍可用" control={<SettingSwitch checked={system.globalShortcutsEnabled} onChange={event => setSystem({ ...system, globalShortcutsEnabled: event.target.checked })}/>}/>
       <Box sx={{ display: 'grid', gridTemplateColumns: { xs: '1fr', md: 'repeat(2,minmax(0,1fr))' }, gap: 1 }}>
         {keys.map(([key, label, detail]) => <Card key={key} variant="outlined"><CardContent sx={{ py: 1, '&:last-child': { pb: 1 } }}><Stack direction={{ xs: 'column', sm: 'row' }} spacing={1} sx={{ justifyContent: 'space-between', alignItems: { sm: 'center' } }}><Box><Typography sx={{ fontWeight: 850 }}>{label}</Typography><Typography variant="caption" color="text.secondary">{detail}</Typography></Box><Box sx={{ width: { xs: 'auto', sm: 96 }, flexShrink: 0, display: 'flex', justifyContent: { xs: 'flex-start', sm: 'center' }, '& .MuiChip-root': { width: 64, justifyContent: 'center' } }}><StatusBadge label={key} tone="info"/></Box></Stack></CardContent></Card>)}
       </Box>
    </Stack>
  </SurfaceSection>
}
function DataSection({ overview, dataBackup, setDataBackup, system, setSystem, backupPath, setBackupPath, validation, setValidation, setNotice, onBackup, onRestore, onBackupMigrationFinished }: {
  overview: DataSafetyOverview
  dataBackup: DataBackupSettings
  setDataBackup: (v: DataBackupSettings) => void
  system: SystemSettings
  setSystem: (v: SystemSettings) => void
  backupPath: string
  setBackupPath: (v: string) => void
  validation?: BackupValidation
  setValidation: (v?: BackupValidation) => void
  setNotice: (v: string, severity?: NoticeSeverity) => void
  onBackup: () => void
  onRestore: () => void
  onBackupMigrationFinished?: () => void
}) {
  const navigate = useNavigate()
  const [pickerOpen, setPickerOpen] = useState(false)
  const [deletedHistoryOpen, setDeletedHistoryOpen] = useState(false)
  const [deletedHistoryCount, setDeletedHistoryCount] = useState<number | null>(null)
  const [backupMigration, setBackupMigration] = useState<BackupDirectoryMigrationStatus>()
  const prevBackupMigActiveRef = useRef(false)
  const lastRefreshedTaskIdRef = useRef<number | null>(null)

  useEffect(() => {
    let disposed = false
    let timer: number | undefined
    const triggerFinishedRefresh = (taskId?: number | null) => {
      if (taskId && lastRefreshedTaskIdRef.current === taskId) return
      if (taskId) lastRefreshedTaskIdRef.current = taskId
      onBackupMigrationFinished?.()
    }
    const poll = async () => {
      try {
        const next = await bridge.backupDirectoryMigrationStatus()
        if (disposed) return
        const wasActive = prevBackupMigActiveRef.current
        prevBackupMigActiveRef.current = next.active
        setBackupMigration(next)
        if ((wasActive && !next.active) || (!next.active && next.state === 'completed' && next.taskId && lastRefreshedTaskIdRef.current !== next.taskId)) {
          triggerFinishedRefresh(next.taskId)
        }
        if (next.active) {
          timer = window.setTimeout(() => { void poll() }, 1200)
        }
      } catch {
        // Ignore transient status errors
      }
    }
    const onMigrationEvent = (event: Event) => {
      const detail = (event as CustomEvent<Partial<BackupDirectoryMigrationStatus> | undefined>).detail
      if (detail?.active) {
        prevBackupMigActiveRef.current = true
        setBackupMigration(current => ({
          active: true,
          taskId: detail.taskId ?? current?.taskId ?? null,
          state: detail.state ?? 'queued',
          sourceDirectory: detail.sourceDirectory ?? current?.sourceDirectory ?? null,
          sourceDirectories: detail.sourceDirectories ?? current?.sourceDirectories ?? [],
          targetDirectory: detail.targetDirectory ?? current?.targetDirectory ?? null,
          totalFiles: detail.totalFiles ?? current?.totalFiles ?? 0,
          copiedFiles: detail.copiedFiles ?? current?.copiedFiles ?? 0,
          skippedExistingFiles: detail.skippedExistingFiles ?? current?.skippedExistingFiles ?? 0,
          totalBytes: detail.totalBytes ?? current?.totalBytes ?? 0,
          copiedBytes: detail.copiedBytes ?? current?.copiedBytes ?? 0,
          oldBackupBytes: detail.oldBackupBytes ?? current?.oldBackupBytes ?? 0,
          progress: detail.progress ?? current?.progress ?? 0,
          stageMessage: detail.stageMessage ?? current?.stageMessage ?? '已加入后台队列，准备迁移备份目录…',
          completedAt: detail.completedAt ?? null,
          error: null,
          completionAcknowledged: false,
        }))
        if (timer !== undefined) window.clearTimeout(timer)
        timer = window.setTimeout(() => { void poll() }, 500)
      } else if (detail && detail.active === false) {
        const wasActive = prevBackupMigActiveRef.current
        prevBackupMigActiveRef.current = false
        setBackupMigration(current => current ? { ...current, ...detail, active: false } : undefined)
        if (wasActive || detail.state === 'completed') {
          triggerFinishedRefresh(detail.taskId)
        }
      }
    }
    window.addEventListener(LMM_BACKUP_DIR_MIGRATION_EVENT, onMigrationEvent)
    void poll()
    return () => {
      disposed = true
      window.removeEventListener(LMM_BACKUP_DIR_MIGRATION_EVENT, onMigrationEvent)
      if (timer !== undefined) window.clearTimeout(timer)
    }
  }, [onBackupMigrationFinished])

  const backupMigrationActive = Boolean(backupMigration?.active)
  const [visibleBackupDirectory, setVisibleBackupDirectory] = useState('')
  const [backupSchedule, setBackupSchedule] = useState<Awaited<ReturnType<typeof bridge.automationPlans>>[number]['schedules'][number]>()
  const [backupPlanEnabled, setBackupPlanEnabled] = useState(false)
  const [backupScheduleOpen, setBackupScheduleOpen] = useState(false)
  const [backupRunAt, setBackupRunAt] = useState('01:55')
  const [backupScheduleBusy, setBackupScheduleBusy] = useState(false)
  useEffect(() => {
    void bridge.automationPlans().then(plans => { const plan = plans.find(item => item.planKey === 'database_backup'); const schedule = plan?.schedules[0]; setBackupPlanEnabled(Boolean(plan?.isEnabled)); if (schedule) { setBackupSchedule(schedule); setBackupRunAt(schedule.runAt || '01:55') } }).catch(() => undefined)
    void bridge.deletedHistoryList('', 1, 0).then(res => setDeletedHistoryCount(res.total)).catch(() => undefined)
  }, [])
  const toggleScheduledBackup = async (enabled: boolean) => {
    if (!backupSchedule) return
    setBackupScheduleBusy(true)
    try { await bridge.automationPlanEnabled(backupSchedule.planId, enabled); if (enabled && !backupSchedule.isEnabled) await bridge.automationSchedule(backupSchedule.id, { isEnabled: true, scheduleKind: 'daily', intervalMinutes: null, runAt: backupRunAt, daysOfWeekMask: 127 }); setBackupPlanEnabled(enabled); setBackupSchedule({ ...backupSchedule, isEnabled: enabled || backupSchedule.isEnabled, runAt: backupRunAt }); setNotice('定时备份设置已保存') }
    catch (reason) { setNotice(`定时备份保存失败：${(reason as Error).message}`) }
    finally { setBackupScheduleBusy(false) }
  }
  const saveScheduledBackup = async () => {
    if (!backupSchedule || !/^([01]\d|2[0-3]):[0-5]\d$/.test(backupRunAt)) return setNotice('请输入有效的备份时间，格式为 HH:mm。')
    setBackupScheduleBusy(true)
    try { await bridge.automationSchedule(backupSchedule.id, { isEnabled: backupSchedule.isEnabled, scheduleKind: 'daily', intervalMinutes: null, runAt: backupRunAt, daysOfWeekMask: 127 }); setBackupSchedule({ ...backupSchedule, scheduleKind: 'daily', runAt: backupRunAt }); setBackupScheduleOpen(false); setNotice('定时备份时间已保存') }
    catch (reason) { setNotice(`定时备份保存失败：${(reason as Error).message}`) }
    finally { setBackupScheduleBusy(false) }
  }
  const uploadBackup = async (file?: File) => {
    if (!file) return
    try {
      const result = await bridge.uploadBackup(file)
      setBackupPath(result.backupPath)
      setValidation(result)
      setNotice(result.valid ? '备份文件已上传并校验通过。' : result.errors.join('；'))
    } catch (reason) {
      setNotice((reason as Error).message)
    }
  }
  const chooseBackup = async () => {
    try {
      const selected = await selectFile('backup', '.zip,application/zip', overview.backupDirectory)
      if (!selected) return
      if (selected.file) {
        await uploadBackup(selected.file)
      } else if (selected.path) {
        setBackupPath(selected.path)
        const result = await bridge.validateBackup(selected.path)
        setValidation(result)
      }
    } catch (reason) {
      setNotice((reason as Error).message)
    }
  }
  const remoteServerMode = clientCapabilities().isWeb || clientCapabilities().isRemoteServer
  const chooseBackupDirectory = async () => {
    try {
      if (remoteServerMode) { setPickerOpen(true); return }
      const selected = await selectFolder({ purpose: 'local-directory', title: '选择备份目录' })
      if (selected) setDataBackup({ ...dataBackup, backupDirectory: selected.path })
    } catch (reason) {
      setNotice((reason as Error).message)
    }
  }
  const backupMappingsVersion = useVisiblePathMappings()
  const backupDirectory = dataBackup.backupDirectory || overview.backupDirectory
  useEffect(() => {
    if (!backupDirectory) { setVisibleBackupDirectory(''); return }
    if (!remoteServerMode) { setVisibleBackupDirectory(backupDirectory); return }
    const mapped = formatVisiblePath(backupDirectory)
    if (mapped && mapped !== backupDirectory) { setVisibleBackupDirectory(mapped); return }
    if (backupDirectory.startsWith('/media-roots/')) {
      let active = true
      void describeFolder(backupDirectory).then(value => { if (active) setVisibleBackupDirectory(value) }).catch(() => { if (active) setVisibleBackupDirectory('') })
      return () => { active = false }
    }
    if (backupDirectory.startsWith('/backup-storage')) {
      setVisibleBackupDirectory('应用备份目录' + backupDirectory.slice('/backup-storage'.length))
      return
    }
    setVisibleBackupDirectory(backupDirectory.replace(/\/media-roots\/[^/]+/i, '当前已授权媒体目录'))
  }, [backupDirectory, remoteServerMode, backupMappingsVersion])
  const isDesktopClientApp = clientCapabilities().isDesktop
  const backupFrequencyLabel = dataBackup.frequencyDays === 1 ? '每天' : dataBackup.frequencyDays === 7 ? '每 7 天' : '每 3 天'
  return <Stack spacing={2}>
    <AuthorizedDirectoryDialog open={pickerOpen} title="选择备份文件夹" onClose={() => setPickerOpen(false)} onSelect={path => setDataBackup({ ...dataBackup, backupDirectory: path })}/>
    <SurfaceSection
      title="自动备份"
      titleExtra={<HelpTip heading="自动备份范围说明" title={isDesktopClientApp ? '退出时备份和定时备份共用同一套安全备份能力与备份频率。仅备份数据库与配置，不包含原始影片与原始图片。' : '定时自动备份按设定频率与时间（默认凌晨 01:55，减少白天唤醒 NAS 硬盘）执行。仅备份数据库与配置，不包含原始影片与原始图片。'} />}
      description="定期创建数据库与配置备份。"
    >
      <Stack spacing={1.5}>
        {isDesktopClientApp && <SettingRow label="退出时自动备份" description="桌面端退出时按备份频率自动创建备份" control={<SettingSwitch checked={dataBackup.enabled} onChange={event => setDataBackup({ ...dataBackup, enabled: event.target.checked })}/>}/>}
        {backupSchedule && <SettingRow label="定时自动备份" description={`${backupFrequencyLabel} ${backupSchedule.runAt || '01:55'} 执行 · 最多保留 ${dataBackup.retentionCount} 份`} control={<Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}><SettingSwitch checked={backupPlanEnabled && backupSchedule.isEnabled} disabled={backupScheduleBusy} onChange={(_, value) => void toggleScheduledBackup(value)}/><Button size="small" onClick={() => { setBackupRunAt(backupSchedule.runAt || '01:55'); setBackupScheduleOpen(true) }}>配置</Button></Stack>}/>}
        <SettingRow label="备份频率" description={isDesktopClientApp ? '定时自动备份与退出时自动备份的最小间隔。' : '定时自动备份数据库和配置的间隔。'} control={<Box sx={{ width: { xs: 'auto', sm: 220 }, minWidth: { xs: 156, sm: 220 } }}><SegmentedControl label="" value={String(dataBackup.frequencyDays)} options={[{ value: '1', label: '每天' }, { value: '3', label: '每 3 天' }, { value: '7', label: '每 7 天' }]} onChange={next => setDataBackup({ ...dataBackup, frequencyDays: Number(next) as DataBackupSettings['frequencyDays'] })}/></Box>}/>
        <SettingRow label="保留数量" description="自动备份最多保留的份数。" control={<Box sx={{ width: { xs: 'auto', sm: 220 }, minWidth: { xs: 156, sm: 220 } }}><SegmentedControl label="" value={String(dataBackup.retentionCount)} options={[5, 10, 20].map(item => ({ value: String(item), label: String(item) }))} onChange={next => setDataBackup({ ...dataBackup, retentionCount: Number(next) as DataBackupSettings['retentionCount'] })}/></Box>}/>
        <SettingRow
          label="备份目录"
          wideControl
          helpHeading="备份目录说明"
          helpTip={remoteServerMode ? '选择后保存会启动后台迁移任务，流式 SHA-256 校验复制旧目录中已有的 .zip 备份（不删旧文件），完成后自动切换目录并弹窗提示，同时通知 fnOS 挂载 /backup-storage。' : '选择后保存会启动后台迁移任务，流式 SHA-256 校验复制旧目录中已有的 .zip 备份（不删旧文件），完成后自动切换目录并弹窗提示。'}
          control={<Stack direction="row" spacing={1} sx={{ width: '100%', alignItems: 'center' }}><TextField size="small" fullWidth label="备份目录" disabled={backupMigrationActive} value={visibleBackupDirectory || (backupDirectory ? '正在读取目录名称…' : '未返回')} slotProps={{ input: { readOnly: true }, htmlInput: { title: visibleBackupDirectory || backupDirectory || '' } }} sx={{ flex: 1, minWidth: 0 }}/><Button variant="outlined" disabled={backupMigrationActive} startIcon={backupMigrationActive ? <CircularProgress size={14} color="inherit" /> : undefined} onClick={chooseBackupDirectory} sx={{ whiteSpace: 'nowrap', flexShrink: 0 }}>{backupMigrationActive ? (backupMigration && backupMigration.progress > 0 ? `正在迁移中 ${Math.round(backupMigration.progress)}%` : '正在迁移中…') : '选择'}</Button><Button variant="text" disabled={backupMigrationActive} onClick={() => setDataBackup({ ...dataBackup, backupDirectory: '' })} sx={{ whiteSpace: 'nowrap', flexShrink: 0 }}>默认</Button></Stack>}
        />
        {backupMigrationActive && backupMigration && (
          <Alert
            severity="info"
            action={
              <Button size="small" color="inherit" onClick={() => navigate('/tasks')}>
                前往任务中心
              </Button>
            }
          >
            <Stack spacing={0.75}>
              <Typography variant="body2" sx={{ fontWeight: 600 }}>
                {backupMigration.stageMessage || '备份目录正在后台校验迁移中…'}
              </Typography>
              <LinearProgress
                variant={backupMigration.progress > 0 ? 'determinate' : 'indeterminate'}
                value={backupMigration.progress}
                sx={{ borderRadius: 99, height: 6 }}
              />
              <Typography variant="caption" color="text.secondary">
                迁移期间暂不可连续更换备份目录；如需改选其他目录，请先前往「任务中心」取消当前迁移任务后再重新选择。
              </Typography>
            </Stack>
          </Alert>
        )}
        {!backupMigrationActive && backupMigration?.state === 'failed' && backupMigration.error && (
          <Alert severity="error">
            备份目录迁移失败（已安全回滚，原备份目录未改动）：{backupMigration.error}
          </Alert>
        )}
        <Typography variant="body2" color="text.secondary">已有备份文件：{overview.backupCount ?? 0} 个 · 最近备份：{overview.lastBackupAt ? new Date(overview.lastBackupAt).toLocaleString() : '暂无'}</Typography>
      </Stack>
    </SurfaceSection>
    <Dialog open={backupScheduleOpen} onClose={() => setBackupScheduleOpen(false)} fullWidth maxWidth="sm"><DialogTitle>配置定时自动备份</DialogTitle><DialogContent dividers><Stack spacing={1.5} sx={{ pt: .5 }}><Typography variant="body2" color="text.secondary">按所选备份频率（当前：{backupFrequencyLabel}）在设定时间创建并校验数据库与配置备份（默认凌晨 01:55，减少白天唤醒 NAS 硬盘），不包含原始影片和原始图片；最多保留最近 {dataBackup.retentionCount} 份有效备份。</Typography><TextField label="执行时间" type="time" value={backupRunAt} onChange={event => setBackupRunAt(event.target.value)} fullWidth/></Stack></DialogContent><DialogActions><Button onClick={() => setBackupScheduleOpen(false)}>取消</Button><Button variant="contained" onClick={() => void saveScheduledBackup()} disabled={backupScheduleBusy}>保存</Button></DialogActions></Dialog>
    <Box data-guide-target="settings-data-backup">
    <SurfaceSection
      title="备份与恢复"
      titleExtra={<HelpTip heading="恢复安全机制" title="恢复备份时会先校验文件完整性并创建恢复计划，替换操作在重启流程中完成，避免运行中覆盖数据库。" />}
      description="手动创建备份或从已有备份文件恢复。"
    >
      <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', justifyContent: 'flex-end' }}>
        <Button variant="outlined" startIcon={<BackupRoundedIcon/>} onClick={onBackup}>立即备份</Button>
        <Button variant="outlined" onClick={chooseBackup}>选择备份文件</Button>
        <Button color="error" variant="outlined" startIcon={<RestoreRoundedIcon/>} disabled={!validation?.valid} onClick={onRestore}>恢复备份</Button>
      </Stack>
      {backupPath && <Typography variant="body2" color="text.secondary" sx={{ mt: 1, overflowWrap: 'anywhere' }}>已选择：{pathBaseName(backupPath)}</Typography>}
      {validation && <Alert severity={validation.valid ? 'success' : 'error'} sx={{ mt: 1 }}>{validation.valid ? '备份校验通过' : validation.errors.join('；')}</Alert>}
    </SurfaceSection>
    </Box>
    <Box data-guide-target="settings-data-deleted-history">
    <SurfaceSection
      title="已删番号簿（防重复下载）"
      description="标准库删片可记番号与删前评分，无磁盘残留；普通/文件夹库不记录。"
    >
      <Stack spacing={1.5}>
        <SettingRow
          label="删除标准库影片时默认记入已删番号簿"
          description="搜已删番号自动避雷提醒，重新入库自动清除。"
          control={
            <SettingSwitch
              checked={system.recordDeletedMovieHistory ?? true}
              onChange={(event) => setSystem({ ...system, recordDeletedMovieHistory: event.target.checked })}
            />
          }
        />
        <SettingRow
          label="查看与管理已删番号"
          description={deletedHistoryCount === null ? '正在读取记录数量…' : `当前共记录 ${deletedHistoryCount.toLocaleString()} 条已删 / 避雷番号`}
          control={
            <Button variant="outlined" size="small" onClick={() => setDeletedHistoryOpen(true)}>
              {deletedHistoryCount !== null ? `查看记录（${deletedHistoryCount}）` : '查看记录'}
            </Button>
          }
        />
      </Stack>
    </SurfaceSection>
    </Box>
    <DeletedHistoryDialog
      open={deletedHistoryOpen}
      onClose={() => setDeletedHistoryOpen(false)}
      onTotalChange={(nextTotal) => setDeletedHistoryCount(nextTotal)}
    />
  </Stack>
}
function AboutSection({ overview, health, system, setSystem, updateResult, checkUpdates, fnosManaged }: {
  overview: DataSafetyOverview
  health?: BridgeHealth
  system: SystemSettings
  setSystem: (value: SystemSettings) => void
  updateResult?: UpdateCheckResult
  checkUpdates: () => void
  fnosManaged?: boolean
}) {
  const navigate = useNavigate()
  const caps = clientCapabilities()
  const showGatewayStatus = !caps.canConfigureRuntime
  const desktopUpdate = useDesktopOneClickUpdate(updateResult)
  return <Stack spacing={2}>
    <SurfaceSection
      title="关于"
      description="本地优先、可维护的现代媒体管理工具。"
      action={
        <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap' }}>
          <Button
            size="small"
            variant="outlined"
            startIcon={<MenuBookRoundedIcon/>}
            onClick={() => navigate('/guide')}
          >
            内置功能指南
          </Button>
          <Button
            size="small"
            variant="outlined"
            startIcon={<FeedbackOutlinedIcon/>}
            endIcon={<OpenInNewRoundedIcon fontSize="small"/>}
            onClick={() => openFeedbackPage({ template: 'choose', version: buildInfo.version, fnosManaged })}
          >
            问题反馈与建议
          </Button>
        </Stack>
      }
    >
      <Stack spacing={1}>
        <BrandMark/>
        <Typography>软件版本：{buildInfo.version}</Typography>
        <Typography>构建时间：{buildInfo.buildTime}</Typography>
        {caps.isPortableDesktop && (
          <Typography>运行模式：Windows 绿色免安装便携版（所有数据与缓存保存于程序目录 portable-data 内）</Typography>
        )}
        {showGatewayStatus && (
          <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
            <Typography>服务器连接：通过 NAS 网页网关自动连接</Typography>
            <HelpTip heading="网关连接说明" title="浏览器模式通过同源网关连接当前服务器，无需手动配置连接地址，也不会保存长期访问凭据。" />
          </Stack>
        )}
        <HealthMeter label="数据库状态" value={overview.databaseBytes > 0 ? 100 : 0} detail={health?.writeEnabled ? '正常' : '只读'} tone={health?.writeEnabled ? 'success' : 'warning'}/>
      </Stack>
    </SurfaceSection>
    <SurfaceSection
      title="检查更新"
      titleExtra={<HelpTip heading="更新机制说明" title={desktopUpdate.supported ? 'Windows 桌面端支持在核对官方 SHA-256 后自动拉起安装程序并退出覆盖升级；NAS / Docker 环境请手动更新镜像或安装包。网络不可达时不会影响应用启动。' : caps.isPortableDesktop ? '绿色便携版不拉起安装程序，避免向开始菜单与注册表留痕；请前往发布页下载新版便携版 .zip，解压覆盖程序文件并保留 portable-data 文件夹即可。' : '当前仅检查 GitHub Release 并打开官方下载页面，不执行后台静默下载或强制安装；网络不可达时不会影响应用启动。'} />}
      description={desktopUpdate.supported ? '检查 GitHub Release 新版本，支持桌面端校验后一键更新或打开官方发布页。' : caps.isPortableDesktop ? '检查 GitHub Release 新版本，并跳转官方发布页下载新版绿色便携版 .zip 覆盖升级。' : '检查 GitHub Release 新版本并跳转官方下载页。'}
      action={
        <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap' }}>
          <Button size="small" variant="outlined" disabled={desktopUpdate.busy} onClick={checkUpdates}>检查更新</Button>
          <Button size="small" variant="outlined" onClick={() => openExternalUrl(updateResult?.releaseUrl || 'https://github.com/xiaoxuan19911030-commits/LocalMediaManager/releases')}>打开发布页面</Button>
          {desktopUpdate.supported && (
            <DesktopOneClickUpdateButton busy={desktopUpdate.busy} launching={desktopUpdate.launching} onClick={() => void desktopUpdate.start()}/>
          )}
        </Stack>
      }
    >
      <Stack spacing={1.5}>
        <SettingRow label="启动后自动检查更新" control={<SettingSwitch checked={system.autoCheckUpdates} onChange={event => setSystem({ ...system, autoCheckUpdates: event.target.checked })}/>}/>
        <Typography variant="body2" color="text.secondary">最近检查：{system.lastUpdateCheckAt ? new Date(system.lastUpdateCheckAt).toLocaleString() : '暂无'}</Typography>
        {updateResult && <Alert severity={updateResult.status === 'update-available' ? 'warning' : updateResult.status === 'network-error' ? 'info' : 'success'}>
          {updateResult.message}{updateResult.latestVersion ? ` 最新版本：${updateResult.latestVersion}` : ''}
        </Alert>}
        <DesktopUpdateProgressPanel
          status={desktopUpdate.status}
          launching={desktopUpdate.launching}
          error={desktopUpdate.error}
          onCancel={() => void desktopUpdate.cancel()}
        />
        {updateResult?.releaseNotes && (
          <Stack spacing={0.75}>
            <Typography variant="caption" color="text.secondary" sx={{ fontWeight: 700 }}>
              更新说明
            </Typography>
            <ReleaseNotesView markdown={updateResult.releaseNotes} maxHeight={460} />
          </Stack>
        )}
      </Stack>
    </SurfaceSection>
  </Stack>
}
function confirmDescription(value?: string) {
  if (value === 'backup') return '将创建数据库和配置备份，默认不包含原始影片与原始图片。'
  if (value === 'cache') return '将清理应用生成的可重建图片缓存，不会删除源图。'
  if (value === 'restore') return '将创建恢复计划。数据库替换会在重启流程中完成。'
  if (value === 'thumbs') return '将创建全量 Thumbnail 重建任务。'
  return '将执行维护操作。'
}
function confirmWarnings(value?: string) {
  if (value === 'restore') return ['恢复前会先创建当前状态安全备份。', '应用可能需要重启。', '输入 CONFIRM 后才会创建计划。']
  if (value === 'cache') return ['只删除 .lmm-cache 中的生成缓存。', '不删除海报、背景图、预览图。']
  return []
}

function AnimatedFormatInlineControl() {
  const [settings, setSettings] = useState<FfmpegPluginSettings | null>(null)
  const [saving, setSaving] = useState(false)

  useEffect(() => {
    let active = true
    void bridge.ffmpegSettings()
      .then(res => { if (active) setSettings(res) })
      .catch(() => undefined)
    return () => { active = false }
  }, [])

  const format: 'gif' | 'webp' = settings?.animatedImageFormat === 'webp' ? 'webp' : 'gif'

  const handleSelect = async (next: 'gif' | 'webp') => {
    if (saving || next === format) return
    setSaving(true)
    try {
      const current = settings ?? await bridge.ffmpegSettings()
      const saved = await bridge.saveFfmpegSettings({ ...current, animatedImageFormat: next })
      setSettings(saved)
      showToast({
        message: next === 'webp' ? '动图格式已切换为动态 WebP（.webp · 高清小体积）' : '动图格式已切换为普通 GIF（.gif）',
        severity: 'success',
      })
    } catch (reason) {
      showToast({ message: reason instanceof Error ? reason.message : '保存动图格式失败', severity: 'error' })
    } finally {
      setSaving(false)
    }
  }

  return (
    <Box
      sx={{
        display: 'inline-flex',
        p: 0.3,
        borderRadius: 99,
        bgcolor: 'action.hover',
        border: 1,
        borderColor: 'divider',
        gap: 0.25,
      }}
    >
      {([
        { value: 'gif' as const, label: '普通 GIF（默认）' },
        { value: 'webp' as const, label: '动态 WebP（高清省空间）' },
      ]).map(opt => {
        const active = format === opt.value
        return (
          <Button
            key={opt.value}
            size="small"
            disabled={saving}
            variant={active ? 'contained' : 'text'}
            color={active ? 'primary' : 'inherit'}
            onClick={() => void handleSelect(opt.value)}
            sx={{
              borderRadius: 99,
              px: 1.35,
              py: 0.35,
              minHeight: 28,
              fontSize: '0.76rem',
              fontWeight: active ? 750 : 500,
              boxShadow: 'none',
            }}
          >
            {opt.label}
          </Button>
        )
      })}
    </Box>
  )
}

import ChevronRightRoundedIcon from '@mui/icons-material/ChevronRightRounded'
import CloseRoundedIcon from '@mui/icons-material/CloseRounded'
import CloudDownloadRoundedIcon from '@mui/icons-material/CloudDownloadRounded'
import ContentCopyRoundedIcon from '@mui/icons-material/ContentCopyRounded'
import FactCheckRoundedIcon from '@mui/icons-material/FactCheckRounded'
import FolderRoundedIcon from '@mui/icons-material/FolderRounded'
import OpenInNewRoundedIcon from '@mui/icons-material/OpenInNewRounded'
import PublishedWithChangesRoundedIcon from '@mui/icons-material/PublishedWithChangesRounded'
import RefreshRoundedIcon from '@mui/icons-material/RefreshRounded'
import VisibilityOffRoundedIcon from '@mui/icons-material/VisibilityOffRounded'
import VisibilityRoundedIcon from '@mui/icons-material/VisibilityRounded'
import { Alert, Box, Button, ButtonBase, Chip, CircularProgress, Collapse, Dialog, DialogActions, DialogContent, DialogTitle, Divider, FormControlLabel, IconButton, InputAdornment, LinearProgress, MenuItem, Paper, Stack, TextField, Tooltip, Typography } from '@mui/material'
import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { appConfirm } from '@/components/AppConfirmDialog'
import { HelpTip } from '@/components/HelpTip'
import { SurfaceSection } from '@/components/ProductComponents'
import { SettingSwitch } from '@/components/settings/SettingsPrimitives'
import { ExtensionPairingCard } from '@/components/workspace/ExtensionPairingCard'
import { StatusBadge } from '@/components/workspace/StatusBadges'
import { bridge } from '@/services/bridge'
import { clientCapabilities } from '@/services/clientPlatform'
import { desktopPlatform } from '@/services/desktopPlatform'
import type { NoticeSeverity } from '@/services/noticeSeverity'
import { selectFile } from '@/services/pathPicker'
import { serialPoll } from '@/services/serialPoll'
import { copyTextToClipboard } from '@/utils/clipboard'
import { pathBaseName } from '@/utils/format'
import { buildScraperComposeYaml } from '@/utils/scraperComposeTemplate'
import type { AmaneCookieTestStatus, AmaneRemoteCookieStatus, AmaneSettings, AmaneSiteCookies, AmaneSiteCookieTestItem, AmaneToolStatus, AutoProxyStatus, FfmpegPluginSettings, FfmpegToolStatus, FnosScraperDeployAction, FnosScraperDeployStatus, JavBusMirrorBatchTestResult, JavBusSettings, LocalDockerScraperLogs, LocalDockerScrapersStatus, MetaTubeSettings, PersonDetectionStatus, ProviderDiagnosticResult, ProviderNetworkSettings, ScraperPortCheckResult, ScraperServiceVersion, ScraperVersionsOverview } from '@/types/settings'

const UNIFIED_CONTAINER_PROXY_RELAY_URL = 'http://host.docker.internal:47839'

function normalizeAmaneCookiesDraft(value?: Partial<AmaneSiteCookies>): AmaneSiteCookies {
  return {
    javDb: value?.javDb ?? '',
    javBus: value?.javBus ?? '',
    javLibrary: value?.javLibrary ?? '',
    dmm: value?.dmm ?? '',
    fc2: value?.fc2 ?? '',
  }
}

export function PluginsSection({ amane, setAmane, metaTube, setMetaTube, providerNetwork, setProviderNetwork, onSyncAutoDetectedProxyUrl, javBus, setJavBus, setNotice, onSave, onReloadSettings, onSaveAmane, onApplyScraperPreset, initialConfigureKey, onInitialConfigureHandled }: {
  amane: AmaneSettings
  setAmane: (value: AmaneSettings) => void
  metaTube: MetaTubeSettings
  setMetaTube: (value: MetaTubeSettings) => void
  providerNetwork?: ProviderNetworkSettings
  setProviderNetwork: (value: ProviderNetworkSettings) => void
  onSyncAutoDetectedProxyUrl?: (detectedUrl: string, autoSaved: boolean) => void
  javBus: JavBusSettings
  setJavBus: (value: JavBusSettings) => void
  setNotice: (value: string, severity?: NoticeSeverity) => void
  onSave: () => Promise<boolean>
  onReloadSettings: () => Promise<void>
  onSaveAmane: (nextAmane: AmaneSettings) => Promise<boolean>
  onApplyScraperPreset: (nextAmane: AmaneSettings, nextMetaTube: MetaTubeSettings) => Promise<boolean>
  initialConfigureKey?: string
  onInitialConfigureHandled?: () => void
}) {
  const capabilities = clientCapabilities()
  const [ffmpeg, setFfmpeg] = useState<FfmpegToolStatus>()
  const [ffmpegLoaded, setFfmpegLoaded] = useState(false)
  const [ffmpegError, setFfmpegError] = useState('')
  const [ffmpegSettingsOpen, setFfmpegSettingsOpen] = useState(false)
  const [ffmpegSettings, setFfmpegSettings] = useState<FfmpegPluginSettings>()
  const [personDetection, setPersonDetection] = useState<PersonDetectionStatus>()
  const [amaneStatus, setAmaneStatus] = useState<AmaneToolStatus>()
  const [diagnostics, setDiagnostics] = useState<ProviderDiagnosticResult[]>([])
  const [probingProviders, setProbingProviders] = useState<Record<string, boolean>>({})
  const [diagnosticsError, setDiagnosticsError] = useState('')
  const diagnosticsBusy = Object.values(probingProviders).some(Boolean)
  const [expandedPlugin, setExpandedPlugin] = useState<string>('')
  const [javBusCandidateUrl, setJavBusCandidateUrl] = useState('')
  const [javBusUrlTestBusy, setJavBusUrlTestBusy] = useState(false)
  const [javBusUrlTestResult, setJavBusUrlTestResult] = useState<{ success: boolean; url: string; message: string; elapsedMilliseconds: number }>()
  const [javBusMirrorBusy, setJavBusMirrorBusy] = useState(false)
  const [javBusMirrorResult, setJavBusMirrorResult] = useState<JavBusMirrorBatchTestResult>()
  const [dockerStatus, setDockerStatus] = useState<LocalDockerScrapersStatus>()
  const [dockerBusy, setDockerBusy] = useState(false)
  const [dockerError, setDockerError] = useState('')
  const [dockerAmanePort, setDockerAmanePort] = useState('18086')
  const [dockerMetaTubePort, setDockerMetaTubePort] = useState('8080')
  const [dockerPortCheck, setDockerPortCheck] = useState<ScraperPortCheckResult>()
  const [dockerPortChecking, setDockerPortChecking] = useState(false)
  const [dockerLogsService, setDockerLogsService] = useState<'amane' | 'metatube' | ''>('')
  const [dockerLogs, setDockerLogs] = useState<LocalDockerScraperLogs>()
  const [dockerLogsBusy, setDockerLogsBusy] = useState(false)
  const [dockerWaitingStart, setDockerWaitingStart] = useState(false)
  const dockerInitializedRef = useRef(false)
  const [ffmpegInstallBusy, setFfmpegInstallBusy] = useState(false)
  const [composeAmanePort, setComposeAmanePort] = useState('18086')
  const [composeMetaTubePort, setComposeMetaTubePort] = useState('8080')
  const [composeDataDir, setComposeDataDir] = useState('./scraper-data')
  const [composePreviewOpen, setComposePreviewOpen] = useState(false)
  const [bypassDomainsOpen, setBypassDomainsOpen] = useState(false)
  const [fnosScraper, setFnosScraper] = useState<FnosScraperDeployStatus>()
  const [fnosScraperBusy, setFnosScraperBusy] = useState(false)
  const [fnosScraperError, setFnosScraperError] = useState('')
  const [fnosAmanePort, setFnosAmanePort] = useState('18086')
  const [fnosMetaTubePort, setFnosMetaTubePort] = useState('8080')
  const fnosInitializedRef = useRef(false)
  const fnosAppliedRequestRef = useRef('')
  const metaTubeRef = useRef(metaTube)
  metaTubeRef.current = metaTube
  const javBusRef = useRef(javBus)
  javBusRef.current = javBus
  const [scraperVersions, setScraperVersions] = useState<ScraperVersionsOverview>()
  const [amaneWebOpening, setAmaneWebOpening] = useState(false)
  const [showAmaneToken, setShowAmaneToken] = useState(false)
  const [showMetaTubeToken, setShowMetaTubeToken] = useState(false)
  const [amaneCookieDraft, setAmaneCookieDraft] = useState<AmaneSiteCookies>(() => normalizeAmaneCookiesDraft(amane.siteCookies))
  const [amaneCookieDirty, setAmaneCookieDirty] = useState(false)
  const [cookieDialogOpen, setCookieDialogOpen] = useState(false)
  const [showAmaneCookies, setShowAmaneCookies] = useState<Record<keyof AmaneSiteCookies, boolean>>({
    javDb: false,
    javBus: false,
    javLibrary: false,
    dmm: false,
    fc2: false,
  })
  const [amaneRemoteCookieStatus, setAmaneRemoteCookieStatus] = useState<AmaneRemoteCookieStatus>()
  const [amaneCookieSyncBusy, setAmaneCookieSyncBusy] = useState(false)
  const [amaneCookieTestBusy, setAmaneCookieTestBusy] = useState<Record<string, boolean>>({})
  const [amaneCookieTestResults, setAmaneCookieTestResults] = useState<Record<string, AmaneSiteCookieTestItem>>({})
  const [amaneCookieProxySummary, setAmaneCookieProxySummary] = useState('')
  const [autoNetworkStatus, setAutoNetworkStatus] = useState<AutoProxyStatus>()
  const [autoNetworkBusy, setAutoNetworkBusy] = useState(false)
  const [autoNetworkError, setAutoNetworkError] = useState('')
  const network = providerNetwork ?? { proxyMode: 'System', proxyUrl: '', username: '', password: '' }
  const runAutoNetworkDetect = useCallback(async (forceRefresh: boolean) => {
    setAutoNetworkBusy(true)
    setAutoNetworkError('')
    try {
      const result = forceRefresh
        ? await bridge.detectAutoNetwork({ network, forceRefresh: true, autoSave: true })
        : await bridge.networkAutoStatus(false)
      setAutoNetworkStatus(result)
      if (result.detectedLocalProxyUrl) {
        onSyncAutoDetectedProxyUrl?.(result.detectedLocalProxyUrl, result.autoSavedToSettings)
      }
      if (forceRefresh) {
        setNotice(result.summary, result.effectiveChannel === 'Direct' && result.steps.every(s => s.status !== 'selected') ? 'warning' : 'success')
      }
    } catch (reason) {
      const msg = reason instanceof Error ? reason.message : '自动网络检测失败'
      setAutoNetworkError(msg)
      if (forceRefresh) setNotice(msg, 'warning')
    } finally {
      setAutoNetworkBusy(false)
    }
  }, [network, onSyncAutoDetectedProxyUrl, setNotice])
  useEffect(() => {
    void bridge.networkAutoStatus(false)
      .then((result) => {
        setAutoNetworkStatus(result)
        if (result.detectedLocalProxyUrl) {
          onSyncAutoDetectedProxyUrl?.(result.detectedLocalProxyUrl, result.autoSavedToSettings)
        }
      })
      .catch(() => undefined)
  }, [])
  const refreshAmaneCookieStatus = useCallback(() => {
    if (!amane.enabled || !amane.baseUrl.trim() || !amane.apiToken.trim()) {
      setAmaneRemoteCookieStatus(undefined)
      return
    }
    bridge.amaneCookieStatus().then(setAmaneRemoteCookieStatus).catch(() => undefined)
  }, [amane.apiToken, amane.baseUrl, amane.enabled])
  useEffect(() => {
    if (expandedPlugin !== 'amane' && !cookieDialogOpen) return
    setAmaneCookieDraft(normalizeAmaneCookiesDraft(amane.siteCookies))
    setAmaneCookieDirty(false)
    setAmaneCookieTestResults({})
    setAmaneCookieProxySummary('')
    refreshAmaneCookieStatus()
  }, [expandedPlugin, cookieDialogOpen])
  const amaneSiteApiKey: Record<keyof AmaneSiteCookies, 'javdb' | 'javbus' | 'javlibrary' | 'dmm' | 'fc2'> = {
    javDb: 'javdb',
    javBus: 'javbus',
    javLibrary: 'javlibrary',
    dmm: 'dmm',
    fc2: 'fc2',
  }
  const updateAmaneCookieField = (key: keyof AmaneSiteCookies, value: string) => {
    setAmaneCookieDraft(current => ({ ...current, [key]: value }))
    setAmaneCookieDirty(true)
    const apiKey = amaneSiteApiKey[key]
    setAmaneCookieTestResults(current => {
      if (!(apiKey in current)) return current
      const next = { ...current }
      delete next[apiKey]
      return next
    })
  }
  const cookieTestStatusMeta = (status: AmaneCookieTestStatus): { label: string; color: 'success' | 'error' | 'warning' | 'default' } => {
    const map: Record<AmaneCookieTestStatus, { label: string; color: 'success' | 'error' | 'warning' | 'default' }> = {
      valid: { label: 'Cookie 有效', color: 'success' },
      expired: { label: '已失效', color: 'error' },
      blocked: { label: '被反爬拦截', color: 'warning' },
      geo_restricted: { label: '地区受限', color: 'warning' },
      invalid_format: { label: '格式无效', color: 'error' },
      network_error: { label: '网络异常', color: 'error' },
      unconfigured: { label: '未配置', color: 'default' },
    }
    return map[status]
  }
  const testAmaneCookiesNow = async (siteKey?: 'javdb' | 'javbus' | 'javlibrary' | 'dmm' | 'fc2') => {
    const busyKey = siteKey ?? 'all'
    setAmaneCookieTestBusy(current => ({ ...current, [busyKey]: true }))
    try {
      const result = await bridge.testAmaneCookies({
        siteCookies: amaneCookieDraft,
        sites: siteKey ? [siteKey] : undefined,
        amane,
      })
      setAmaneCookieProxySummary(result.proxySummary || '')
      setAmaneCookieTestResults(current => {
        const next = { ...current }
        for (const item of result.items) next[item.site] = item
        return next
      })
      if (siteKey && result.items.length === 1) {
        const single = result.items[0]
        setNotice(`${single.label}：${single.message}`)
      } else if (result.message) {
        setNotice(result.message)
      }
    } catch (reason) {
      setNotice(reason instanceof Error ? reason.message : '站点 Cookie 检测失败。')
    } finally {
      setAmaneCookieTestBusy(current => ({ ...current, [busyKey]: false }))
    }
  }
  const saveAmaneDialog = async () => {
    const nextAmane: AmaneSettings = amaneCookieDirty
      ? { ...amane, siteCookies: amaneCookieDraft, siteCookiesUpdateRequested: true }
      : amane
    const saved = await onSaveAmane(nextAmane)
    if (saved) {
      setAmaneCookieDirty(false)
      refreshAmaneCookieStatus()
    }
    return saved
  }
  const syncAmaneCookiesNow = async () => {
    setAmaneCookieSyncBusy(true)
    try {
      if (amaneCookieDirty) {
        await onSaveAmane({ ...amane, siteCookies: amaneCookieDraft, siteCookiesUpdateRequested: true })
        setAmaneCookieDirty(false)
      } else {
        const result = await bridge.syncAmaneCookies()
        setNotice(result.message || (result.succeeded ? '已同步 Cookie 到 Amane。' : '同步 Cookie 到 Amane 失败。'))
      }
      refreshAmaneCookieStatus()
    } catch (reason) {
      setNotice(reason instanceof Error ? reason.message : '同步 Cookie 到 Amane 失败。')
    } finally {
      setAmaneCookieSyncBusy(false)
    }
  }
  const allCookieConfiguredCount = (['javDb', 'javBus', 'javLibrary', 'dmm', 'fc2'] as const)
    .filter(key => Boolean(amaneCookieDraft[key]?.trim()) || Boolean(amaneRemoteCookieStatus?.[key]))
    .length
  const refreshScraperVersions = useCallback((force = false) => {
    bridge.scraperVersions(force).then(setScraperVersions).catch(() => undefined)
  }, [])
  const refreshFfmpeg = () => bridge.ffmpegStatus()
    .then(value => { setFfmpegError(''); setFfmpeg(value); setFfmpegLoaded(true) })
    .catch((reason: Error) => { setFfmpegError(reason.message); setFfmpegLoaded(true) })
  const installLocalFfmpeg = async () => {
    if (!capabilities.canInstallLocalFfmpeg || ffmpegInstallBusy) return
    setFfmpegInstallBusy(true)
    setFfmpegError('')
    try {
      const result = await bridge.installFfmpeg()
      setFfmpeg(result.status)
      setFfmpegSettings(result.settings)
      setNotice(result.message || 'FFmpeg 下载并配置完成。')
    } catch (reason) {
      const message = reason instanceof Error ? reason.message : String(reason)
      setFfmpegError(message)
      setNotice(message)
    } finally {
      setFfmpegInstallBusy(false)
    }
  }
  const openFfmpegSettings = () => Promise.all([bridge.ffmpegSettings(), bridge.personDetectionStatus()])
    .then(([settings, detection]) => { setFfmpegSettings(settings); setPersonDetection(detection); setFfmpegSettingsOpen(true) })
    .catch((reason: Error) => setNotice(reason.message))
  const saveFfmpegSettings = () => ffmpegSettings && bridge.saveFfmpegSettings(ffmpegSettings)
    .then(value => { setFfmpegSettings(value); setFfmpegSettingsOpen(false); setNotice('FFmpeg 插件设置已保存'); void refreshFfmpeg() })
    .catch((reason: Error) => setNotice(reason.message))
  const refreshAmane = () => bridge.amaneStatus().then(setAmaneStatus).catch((reason: Error) => setAmaneStatus({ success: false, provider: 'Amane', message: reason.message, elapsedMilliseconds: 0 }))
  const toDiagnosticItem = useCallback((name: string, result: { success: boolean; provider: string; message: string; elapsedMilliseconds: number; diagnosticCode?: string }) => ({
    provider: result.provider,
    reachable: result.success,
    scope: name === 'JavBus' ? 'title / director / series / tags / cover' : name === 'AI' ? 'AI enrich / search / translation' : 'movie data / actors / tags / images',
    recommendation: result.success ? '当前无需处理' : '请检查配置、代理和服务状态',
    message: result.message,
    testedAt: new Date().toISOString(),
    elapsedMilliseconds: result.elapsedMilliseconds,
    status: (result.success ? 'Available' : 'Unavailable') as 'Available' | 'Unavailable',
    diagnosticCode: result.diagnosticCode,
    lastSuccessfulAt: result.success ? new Date().toISOString() : undefined,
  }), [])
  const refreshDiagnostics = useCallback(() => {
    setDiagnosticsError('')
    const currentMetaTube = metaTubeRef.current
    const currentJavBus = javBusRef.current

    const targets: Array<{ key: string; name: string; run: () => Promise<{ success: boolean; provider: string; message: string; elapsedMilliseconds: number }> }> = []
    if (currentMetaTube.enabled && currentMetaTube.baseUrl.trim()) {
      targets.push({ key: 'MetaTube', name: 'MetaTube', run: () => bridge.testMetaTube(currentMetaTube) })
    }
    if (currentJavBus.enabled && (currentJavBus.baseUrl || 'https://www.javbus.com/').trim()) {
      targets.push({ key: 'JavBus', name: 'JavBus', run: () => bridge.testJavBus(currentJavBus) })
    }

    if (targets.length === 0) {
      setProbingProviders({})
      void bridge.providerDiagnostics()
        .then(results => {
          setDiagnostics(results.filter(item => item.provider !== 'Crawl4AI' && item.provider !== 'AI'))
          setNotice('网络来源检测已刷新；同步任务只会调用当前可达的来源。')
        })
        .catch((reason: Error) => setDiagnosticsError(reason.message))
      return
    }

    setProbingProviders(current => {
      const next = { ...current }
      for (const target of targets) next[target.key] = true
      return next
    })

    // Sync server diagnostics snapshot in the background without blocking individual UI rows.
    void bridge.providerDiagnostics().catch(() => undefined)

    let remaining = targets.length
    for (const target of targets) {
      target.run()
        .then(result => {
          setDiagnostics(current => [...current.filter(item => item.provider !== target.key), toDiagnosticItem(target.name, { ...result, provider: target.key })])
        })
        .catch((reason: Error) => {
          setDiagnostics(current => [
            ...current.filter(item => item.provider !== target.key),
            toDiagnosticItem(target.name, { success: false, provider: target.key, message: reason.message || `检测 ${target.name} 失败。`, elapsedMilliseconds: 0 }),
          ])
        })
        .finally(() => {
          setProbingProviders(current => ({ ...current, [target.key]: false }))
          remaining -= 1
          if (remaining === 0) {
            setNotice('网络来源检测已刷新；同步任务只会调用当前可达的来源。')
          }
        })
    }
  }, [setNotice, toDiagnosticItem])
  const refreshDockerScrapers = useCallback(() => {
    if (!capabilities.canManageLocalDockerScrapers) return
    setDockerBusy(true)
    setDockerError('')
    desktopPlatform.getLocalDockerScrapersStatus()
      .then(status => {
        setDockerStatus(status)
        if (status.dockerRunning) setDockerWaitingStart(false)
        if (!dockerInitializedRef.current) {
          dockerInitializedRef.current = true
          if (status.amanePort >= 1024) setDockerAmanePort(String(status.amanePort))
          if (status.metaTubePort >= 1024) setDockerMetaTubePort(String(status.metaTubePort))
        }
      })
      .catch((reason: Error) => setDockerError(reason.message))
      .finally(() => setDockerBusy(false))
  }, [capabilities.canManageLocalDockerScrapers])
  useEffect(() => {
    if (!capabilities.canManageLocalDockerScrapers) return
    const a = Number.parseInt(dockerAmanePort, 10)
    const m = Number.parseInt(dockerMetaTubePort, 10)
    if (![a, m].every(port => Number.isInteger(port) && port >= 1024 && port <= 65535)) {
      setDockerPortCheck(undefined)
      return
    }
    setDockerPortChecking(true)
    setDockerPortCheck(undefined)
    const timer = window.setTimeout(() => {
      desktopPlatform.checkLocalScraperPorts(a, m)
        .then(setDockerPortCheck)
        .catch(() => setDockerPortCheck(undefined))
        .finally(() => setDockerPortChecking(false))
    }, 450)
    return () => { window.clearTimeout(timer); setDockerPortChecking(false) }
  }, [capabilities.canManageLocalDockerScrapers, dockerAmanePort, dockerMetaTubePort])
  useEffect(() => {
    if (!capabilities.canManageLocalDockerScrapers || !dockerWaitingStart) return
    let active = true
    let inFlight = false
    let ticks = 0
    const timer = window.setInterval(() => {
      if (!active || inFlight) return
      ticks += 1
      if (ticks > 30) {
        setDockerWaitingStart(false)
        return
      }
      inFlight = true
      void desktopPlatform.getLocalDockerScrapersStatus()
        .then(status => {
          if (!active) return
          setDockerStatus(status)
          if (status.dockerRunning) {
            setDockerWaitingStart(false)
            setNotice('Docker Desktop 已就绪，现在可以点击「一键安装并接入」。')
          }
        })
        .catch(() => undefined)
        .finally(() => { inFlight = false })
    }, 3_000)
    return () => {
      active = false
      window.clearInterval(timer)
    }
  }, [capabilities.canManageLocalDockerScrapers, dockerWaitingStart, setNotice])
  const applyFnosScraperPreset = useCallback(async (_status?: FnosScraperDeployStatus) => {
    try {
      const result = await bridge.fnosScraperSyncSettings()
      if (!result.success) {
        setNotice(result.message || 'NAS 同步地址与 Token 保存失败。', 'warning')
        return
      }
      // Reload draft & original from server so subsequent auto-saves never overwrite the newly synced
      // Amane / MetaTube URLs, enabled flags, or tokens with stale in-memory state.
      await onReloadSettings()
      void refreshAmane()
      refreshDiagnostics()
      refreshScraperVersions(true)
      window.setTimeout(() => { refreshDiagnostics(); refreshScraperVersions(true) }, 1800)
      window.setTimeout(() => refreshDiagnostics(), 5000)
      setNotice(result.message || 'NAS 同步服务地址与 Token 已由服务端写入软件设置。')
    } catch (reason) {
      setNotice(reason instanceof Error ? reason.message : String(reason), 'error')
    }
  }, [onReloadSettings, refreshAmane, refreshDiagnostics, refreshScraperVersions, setNotice])
  const handleFnosStatusUpdate = useCallback((status: FnosScraperDeployStatus) => {
    setFnosScraper(status)
    if (!fnosInitializedRef.current && status.supported) {
      fnosInitializedRef.current = true
      if (status.amanePort >= 1024) setFnosAmanePort(String(status.amanePort))
      if (status.metaTubePort >= 1024) setFnosMetaTubePort(String(status.metaTubePort))
    }
    if (status.state === 'failed' && status.error) {
      setFnosScraperError(status.error)
    } else if (status.state === 'succeeded') {
      setFnosScraperError('')
    }
    if (
      status.state === 'succeeded'
      && status.requestId
      && (status.action === 'deploy' || status.action === 'pull' || status.action === 'start')
      && (status.amaneRunning || status.metaTubeRunning)
      && fnosAppliedRequestRef.current !== status.requestId
    ) {
      fnosAppliedRequestRef.current = status.requestId
      void applyFnosScraperPreset(status)
    }
  }, [applyFnosScraperPreset])
  const refreshFnosScrapers = useCallback((forceHostRefresh = false) => {
    if (capabilities.canManageLocalDockerScrapers) return
    setFnosScraperBusy(true)
    setFnosScraperError('')
    bridge.fnosScraperStatus(forceHostRefresh)
      .then(handleFnosStatusUpdate)
      .catch((reason: Error) => setFnosScraperError(reason.message))
      .finally(() => setFnosScraperBusy(false))
  }, [capabilities.canManageLocalDockerScrapers, handleFnosStatusUpdate])
  const triggerFnosScraperAction = async (action: FnosScraperDeployAction) => {
    if (action === 'remove') {
      const confirmed = await appConfirm({
        title: '移除 NAS 同步容器',
        message: '确认移除 NAS 独立项目 lmm-scraper 中的容器（lmm-amane 与 lmm-metatube）吗？独立数据目录与模型配置会保留，不影响 LMM 主程序，随时可重新一键部署。',
        confirmText: '移除容器',
        tone: 'warning',
      })
      if (!confirmed) return
    }
    setFnosScraperBusy(true)
    setFnosScraperError('')
    try {
      const status = await bridge.fnosScraperAction({
        action,
        amanePort: Number.parseInt(fnosAmanePort, 10) || 18086,
        metaTubePort: Number.parseInt(fnosMetaTubePort, 10) || 8080,
        proxyUrl: UNIFIED_CONTAINER_PROXY_RELAY_URL,
      })
      handleFnosStatusUpdate(status)
      setNotice(status.message || '已提交 NAS 同步服务操作。')
    } catch (reason) {
      setFnosScraperError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      setFnosScraperBusy(false)
    }
  }
  useEffect(() => {
    void refreshFfmpeg()
    refreshScraperVersions(false)
    void bridge.ffmpegSettings().then(setFfmpegSettings).catch((reason: Error) => setNotice(reason.message))
    if (capabilities.canManageLocalDockerScrapers) refreshDockerScrapers()
    if (!capabilities.canManageLocalDockerScrapers) {
      void bridge.fnosScraperStatus(true).then(handleFnosStatusUpdate).catch(() => undefined)
    }
  }, [])
  useEffect(() => {
    if (capabilities.canManageLocalDockerScrapers) return
    if (fnosScraper?.state !== 'queued' && fnosScraper?.state !== 'running') return
    const controller = new AbortController()
    const stop = serialPoll(() => bridge.fnosScraperStatus(false, controller.signal).then(handleFnosStatusUpdate), 2_000)
    return () => { controller.abort(); stop() }
  }, [capabilities.canManageLocalDockerScrapers, fnosScraper?.state, handleFnosStatusUpdate])
  const composeYamlText = useMemo(() => buildScraperComposeYaml({
    amanePort: Number.parseInt(composeAmanePort, 10) || 18086,
    metaTubePort: Number.parseInt(composeMetaTubePort, 10) || 8080,
    proxyUrl: UNIFIED_CONTAINER_PROXY_RELAY_URL,
    dataDir: composeDataDir,
  }), [composeAmanePort, composeDataDir, composeMetaTubePort])
  const normalizedComposeDataDir = (composeDataDir.trim().replace(/[\\/]+$/, '') || './scraper-data').replace(/^\.[\\/]/, '')
  const copyScraperCompose = async () => {
    if (await copyTextToClipboard(composeYamlText)) {
      setNotice('已复制 Amane + MetaTube Docker Compose 模板到剪贴板。')
    } else {
      setComposePreviewOpen(true)
      setNotice('无法直接访问剪贴板，已展开下方模板请全选复制。')
    }
  }
  const downloadScraperCompose = () => {
    const blob = new Blob([composeYamlText], { type: 'text/yaml;charset=utf-8' })
    const url = URL.createObjectURL(blob)
    const anchor = document.createElement('a')
    anchor.href = url
    anchor.download = 'docker-compose.yml'
    anchor.click()
    window.setTimeout(() => URL.revokeObjectURL(url), 1000)
    setNotice('已生成 docker-compose.yml 下载文件（推荐项目名称：lmm-scraper）。')
  }
  const syncLocalDockerPreset = async () => {
    if (!dockerStatus) return
    const nextAmane: AmaneSettings = dockerStatus.amaneRunning && dockerStatus.amaneTokenReady
      ? { ...amane, enabled: true, baseUrl: dockerStatus.amaneUrl, apiToken: dockerStatus.amaneToken }
      : dockerStatus.amaneRunning
        ? { ...amane, enabled: true, baseUrl: dockerStatus.amaneUrl }
        : amane
    const nextMetaTube: MetaTubeSettings = dockerStatus.metaTubeRunning
      ? { ...metaTube, enabled: true, baseUrl: dockerStatus.metaTubeUrl }
      : metaTube
    const saved = await onApplyScraperPreset(nextAmane, nextMetaTube)
    if (saved) {
      void refreshAmane()
      refreshDiagnostics()
      setNotice('已同步本机 Amane / MetaTube 地址与 Token 并保存。')
    }
  }
  const launchDesktopDocker = async () => {
    setDockerBusy(true)
    setDockerError('')
    try {
      const msg = await desktopPlatform.launchDockerDesktop()
      setDockerWaitingStart(true)
      setNotice(msg)
    } catch (reason) {
      setDockerError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      setDockerBusy(false)
    }
  }
  const deployDockerScrapers = async (pullLatest = false) => {
    setDockerBusy(true)
    setDockerError('')
    try {
      const status = await desktopPlatform.deployLocalDockerScrapers(
        UNIFIED_CONTAINER_PROXY_RELAY_URL,
        pullLatest,
        {
          amanePort: Number.parseInt(dockerAmanePort, 10) || 18086,
          metaTubePort: Number.parseInt(dockerMetaTubePort, 10) || 8080,
        },
      )
      setDockerStatus(status)
      if (status.amanePort >= 1024) setDockerAmanePort(String(status.amanePort))
      if (status.metaTubePort >= 1024) setDockerMetaTubePort(String(status.metaTubePort))
      if (status.amaneRunning || status.metaTubeRunning) {
        const nextAmane: AmaneSettings = status.amaneRunning && status.amaneTokenReady
          ? { ...amane, enabled: true, baseUrl: status.amaneUrl, apiToken: status.amaneToken }
          : status.amaneRunning
            ? { ...amane, enabled: true, baseUrl: status.amaneUrl }
            : amane
        const nextMetaTube: MetaTubeSettings = status.metaTubeRunning
          ? { ...metaTube, enabled: true, baseUrl: status.metaTubeUrl }
          : metaTube
        const saved = await onApplyScraperPreset(nextAmane, nextMetaTube)
        if (saved) {
          void refreshAmane()
          refreshDiagnostics()
          refreshScraperVersions(pullLatest)
          window.setTimeout(() => { refreshDiagnostics(); refreshScraperVersions(true) }, 1800)
          window.setTimeout(() => refreshDiagnostics(), 5000)
        }
      } else if (pullLatest) {
        refreshScraperVersions(true)
      }
      setNotice(status.message || '已完成本机 Docker 同步服务部署。')
    } catch (reason) {
      setDockerError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      setDockerBusy(false)
    }
  }
  const controlDockerScrapers = async (action: 'start' | 'stop' | 'restart' | 'remove') => {
    if (action === 'remove') {
      const confirmed = await appConfirm({
        title: '移除本机同步容器',
        message: '确认移除本机 Docker 同步容器（lmm-amane 与 lmm-metatube）吗？数据目录与配置将保留，随时可重新一键启动。',
        confirmText: '移除容器',
        tone: 'warning',
      })
      if (!confirmed) return
    }
    setDockerBusy(true)
    setDockerError('')
    try {
      const status = await desktopPlatform.controlLocalDockerScrapers(action)
      setDockerStatus(status)
      if (status.amanePort >= 1024) setDockerAmanePort(String(status.amanePort))
      if (status.metaTubePort >= 1024) setDockerMetaTubePort(String(status.metaTubePort))
      if (action === 'start' || action === 'restart') {
        const portsChanged = (status.switchedPorts?.length ?? 0) > 0
          || (status.amaneRunning && status.amaneUrl && status.amaneUrl !== amane.baseUrl)
          || (status.metaTubeRunning && status.metaTubeUrl && status.metaTubeUrl !== metaTube.baseUrl)
        const tokenUpdated = Boolean(status.amaneToken)
        if (portsChanged || tokenUpdated) {
          const nextAmane: AmaneSettings = status.amaneToken
            ? { ...amane, enabled: true, baseUrl: status.amaneUrl, apiToken: status.amaneToken }
            : status.amaneRunning
              ? { ...amane, enabled: true, baseUrl: status.amaneUrl }
              : amane
          const nextMetaTube: MetaTubeSettings = status.metaTubeRunning
            ? { ...metaTube, enabled: true, baseUrl: status.metaTubeUrl }
            : metaTube
          await onApplyScraperPreset(nextAmane, nextMetaTube)
        }
        void refreshAmane()
        refreshDiagnostics()
      }
      setNotice(status.message || 'Docker 操作完成。')
    } catch (reason) {
      setDockerError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      setDockerBusy(false)
    }
  }
  const importDockerScraperArchive = async () => {
    try {
      const selected = await desktopPlatform.chooseArchiveFile()
      if (!selected) return
      setDockerBusy(true)
      setDockerError('')
      const status = await desktopPlatform.loadLocalDockerScraperArchive(selected)
      setDockerStatus(status)
      setNotice(status.message || '离线镜像导入完成。')
    } catch (reason) {
      setDockerError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      setDockerBusy(false)
    }
  }
  const toggleDockerLogs = async (service: 'amane' | 'metatube') => {
    if (dockerLogsService === service) { setDockerLogsService(''); setDockerLogs(undefined); return }
    setDockerLogsService(service)
    setDockerLogsBusy(true)
    try {
      setDockerLogs(await desktopPlatform.getLocalDockerScraperLogs(service, 50))
    } catch (reason) {
      setDockerLogs({ service, lines: [], message: reason instanceof Error ? reason.message : String(reason) })
    } finally {
      setDockerLogsBusy(false)
    }
  }
  useEffect(() => {
    if (!initialConfigureKey) return
    if (initialConfigureKey === 'Amane') setExpandedPlugin('amane')
    else if (initialConfigureKey === 'MetaTube') setExpandedPlugin('metatube')
    else if (initialConfigureKey === 'JavBus') setExpandedPlugin('javbus')
    else if (initialConfigureKey === 'FFmpeg') {
      void Promise.all([bridge.ffmpegSettings(), bridge.personDetectionStatus()])
        .then(([settings, detection]) => { setFfmpegSettings(settings); setPersonDetection(detection); setFfmpegSettingsOpen(true) })
        .catch((reason: Error) => setNotice(reason.message))
    }
    onInitialConfigureHandled?.()
  }, [initialConfigureKey, onInitialConfigureHandled, setNotice])
  const toggleFfmpeg = (enabled: boolean) => {
    if (!ffmpegSettings) return
    const next = { ...ffmpegSettings, enabled }
    setFfmpegSettings(next)
    void bridge.saveFfmpegSettings(next).then(setFfmpegSettings).catch((reason: Error) => setNotice(reason.message))
  }
  const resultFor = (provider: string) => diagnostics.find(item => item.provider === provider)
  const statusFor = (provider: string, configured = true) => {
    if (!configured) return '未配置'
    if (probingProviders[provider]) return '检测中'
    const result = resultFor(provider)
    if (!result) return '未检测'
    if (result.reachable) return '已连接'
    const codeLabel: Record<string, string> = {
      ContainerNotRunning: '容器未运行',
      Initializing: '首次初始化中',
      ConnectionRefused: '连接被拒',
      Timeout: '探活超时',
      AuthenticationFailed: '认证失败',
      UpstreamError: '服务返回异常',
      Available: '已连接',
    }
    if (result.diagnosticCode && codeLabel[result.diagnosticCode]) return codeLabel[result.diagnosticCode]
    const text = result.message.toLowerCase()
    if (text.includes('timeout') || text.includes('超时')) return '连接超时'
    if (text.includes('未完成首次初始化') || text.includes('not initialized')) return '未初始化'
    if (text.includes('402') || text.includes('余额不足')) return '额度不足'
    if (text.includes('429') || text.includes('限流')) return '请求限流'
    if (provider === 'JavBus' && (text.includes('cloudflare') || text.includes('driver-verify') || text.includes('verification'))) {
      return javBus.cookie ? 'Cookie可能已失效 / 需要重新验证' : '需要验证 / 未配置 Cookie'
    }
    if (text.includes('auth') || text.includes('401') || text.includes('403') || text.includes('密钥无效') || text.includes('认证失败')) return '认证失败'
    if (text.includes('json') || text.includes('format')) return '返回异常'
    return '不可用'
  }
  const statusTone = (status: string) => (status === '已连接' || status === '已连接并认证')
    ? 'success'
    : status === '检测中' || status === '首次初始化中'
      ? 'info'
      : status === '未初始化' || status === '容器未运行' || status === '探活超时' || status === '额度不足' || status === '请求限流' || status === '未配置密钥' || status === '未配置完整'
        ? 'warning'
        : status === '未检测' || status === '未配置'
          ? 'neutral'
          : 'error'
  const updateTestResult = (name: string, work: Promise<{ success: boolean; provider: string; message: string; elapsedMilliseconds: number; diagnosticCode?: string }>) => {
    setProbingProviders(current => ({ ...current, [name]: true }))
    work.then(result => {
      setDiagnostics(current => [...current.filter(item => item.provider !== result.provider), toDiagnosticItem(name, result)])
      setNotice(result.message, result.success ? 'success' : 'warning')
    }).catch((reason: Error) => setDiagnosticsError(reason.message))
      .finally(() => setProbingProviders(current => ({ ...current, [name]: false })))
  }
  const amaneStatusLabel = !amane.enabled
    ? '未启用'
    : !amaneStatus || amaneStatus.message.includes('未启用')
      ? '未检测'
      : amaneStatus.success
        ? '已连接并认证'
        : /401|403|unauthori[sz]ed|forbidden|token/i.test(amaneStatus.message) ? '认证失败'
          : /timeout|timed out|超时/i.test(amaneStatus.message) ? '连接超时'
            : '连接失败'
  const amaneStatusTone: 'success' | 'info' | 'neutral' | 'error' = amaneStatusLabel === '已连接并认证' ? 'success' : amaneStatusLabel === '未启用' || amaneStatusLabel === '未检测' ? 'neutral' : 'error'
  const openExternalLink = (rawUrl: string) => {
    const url = rawUrl.trim()
    if (!url) return
    if (capabilities.isDesktop) {
      desktopPlatform.openUrl(url).catch((reason: Error) => setNotice(reason.message))
    } else {
      window.open(url, '_blank', 'noopener,noreferrer')
    }
  }
  const openAmaneWebConsole = async () => {
    const targetUrl = amane.baseUrl.trim()
    const apiToken = amane.apiToken.trim()
    if (!targetUrl) {
      setNotice('请先填写 Amane 服务地址。')
      return
    }
    setAmaneWebOpening(true)
    if (capabilities.isDesktop) {
      try {
        const message = await desktopPlatform.openAmaneWeb(targetUrl, apiToken)
        setNotice(message)
      } catch (reason) {
        setNotice(reason instanceof Error ? reason.message : '打开 Amane 网页失败。')
      } finally {
        setAmaneWebOpening(false)
      }
      return
    }
    const popup = window.open('about:blank', '_blank')
    try {
      const session = await bridge.prepareAmaneWebSession(targetUrl, apiToken)
      if (session.mode === 'clipboard' && apiToken) {
        await copyTextToClipboard(apiToken)
      }
      if (popup && !popup.closed) {
        popup.opener = null
        popup.location.href = session.targetUrl
      } else {
        window.open(session.targetUrl, '_blank', 'noopener,noreferrer')
      }
      setNotice(session.message)
    } catch (reason) {
      if (popup && !popup.closed) popup.close()
      setNotice(reason instanceof Error ? reason.message : '打开 Amane 网页失败。')
    } finally {
      setAmaneWebOpening(false)
    }
  }
  const scraperUpdateItems = [
    scraperVersions?.amane?.status === 'update-available' && scraperVersions.amane.latestVersion
      ? `Amane v${scraperVersions.amane.latestVersion}`
      : '',
    scraperVersions?.metaTube?.status === 'update-available' && scraperVersions.metaTube.latestVersion
      ? `MetaTube v${scraperVersions.metaTube.latestVersion}`
      : '',
  ].filter(Boolean)
  const scraperUpdateSummary = scraperUpdateItems.join(' · ')
  const renderVersionBadge = (info?: ScraperServiceVersion) => {
    if (!info) return undefined
    const hasUpdate = info.status === 'update-available' && Boolean(info.latestVersion)
    if (!info.currentVersion && !hasUpdate) return undefined
    return (
      <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center' }}>
        {info.currentVersion && (
          <Chip size="small" variant="outlined" label={`v${info.currentVersion}`} sx={{ height: 22, fontSize: '0.7rem' }}/>
        )}
        {hasUpdate && (
          <Tooltip title={info.message || `上游已发布新版本 v${info.latestVersion}，可在上方点击「更新镜像」拉取升级`}>
            <Chip
              size="small"
              color="warning"
              label={`有新版本 v${info.latestVersion}`}
              clickable={Boolean(info.releaseUrl)}
              onClick={() => info.releaseUrl && openExternalLink(info.releaseUrl)}
              sx={{ height: 22, fontSize: '0.7rem', fontWeight: 700 }}
            />
          </Tooltip>
        )}
      </Stack>
    )
  }
  const testCandidateJavBusUrl = () => {
    const raw = javBusCandidateUrl.trim()
    if (!raw) {
      setJavBusUrlTestResult({ success: false, url: '', message: '请先输入要测试的新域名地址。', elapsedMilliseconds: 0 })
      return
    }
    setJavBusUrlTestBusy(true)
    bridge.testJavBusUrl({ url: raw, cookie: javBus.cookie, timeoutSeconds: javBus.timeoutSeconds, network })
      .then((result) => {
        setJavBusUrlTestResult({ success: result.success, url: raw, message: result.message, elapsedMilliseconds: result.elapsedMilliseconds })
        if (result.success) {
          const normalized = raw.replace(/\/+$/, '') + '/'
          setJavBus({ ...javBus, baseUrl: normalized })
          setNotice(`新域名测试通过，已更新为主域名：${normalized}`)
        }
      })
      .catch((reason: Error) => setJavBusUrlTestResult({ success: false, url: raw, message: reason.message, elapsedMilliseconds: 0 }))
      .finally(() => setJavBusUrlTestBusy(false))
  }
  const testAllJavBusMirrors = () => {
    setJavBusMirrorBusy(true)
    bridge.testJavBusMirrors({
      baseUrl: javBus.baseUrl || 'https://www.javbus.com/',
      mirrorUrls: javBus.mirrorUrls,
      cookie: javBus.cookie,
      timeoutSeconds: javBus.timeoutSeconds,
      network,
    })
      .then((result) => {
        setJavBusMirrorResult(result)
        const okCount = result.items.filter(item => item.reachable).length
        setNotice(`镜像池测通完成：${okCount}/${result.items.length} 个域名可用${result.recommendedBaseUrl ? `，推荐主域名：${result.recommendedBaseUrl}` : ''}。`)
      })
      .catch((reason: Error) => setNotice(`镜像池测试失败：${reason.message}`))
      .finally(() => setJavBusMirrorBusy(false))
  }
  const dockerEnvironment = (() => {
    if (!dockerStatus) return { label: dockerBusy ? '检测 Docker 中…' : '等待检测', tone: 'neutral' as const }
    if (!dockerStatus.environmentState) return dockerStatus.dockerRunning
      ? { label: '已就绪', tone: 'success' as const }
      : dockerStatus.dockerInstalled ? { label: 'Docker 未启动', tone: 'warning' as const } : { label: '未安装 Docker Desktop', tone: 'neutral' as const }
    switch (dockerStatus.environmentState) {
      case 'ready': return { label: '已就绪', tone: 'success' as const }
      case 'not_installed': return { label: '未安装 Docker Desktop', tone: 'neutral' as const }
      case 'daemon_stopped': return { label: 'Docker 未启动', tone: 'warning' as const }
      case 'permission_or_wsl_error': return { label: '权限或 WSL2 异常', tone: 'error' as const }
      case 'compose_missing': return { label: '缺少 Compose v2', tone: 'warning' as const }
      default: return { label: '环境状态未知', tone: 'neutral' as const }
    }
  })()

  return <Stack spacing={2}>
    <Box data-guide-target="settings-plugins-deploy">
    {capabilities.canManageLocalDockerScrapers && (
      <SurfaceSection
        title="本机同步服务部署"
        titleExtra={<HelpTip heading="本机 Docker 部署说明" title="仅 Windows 桌面端本机模式可用；Amane 与 MetaTube 容器数据放在独立目录，与 LMM 媒体数据隔离。部署完成后自动回填服务地址与 Amane API Token。" />}
        description="通过 Docker Desktop 在独立目录运行 Amane 与 MetaTube。"
        action={<Button size="small" variant="outlined" startIcon={<RefreshRoundedIcon/>} disabled={dockerBusy} onClick={refreshDockerScrapers}>{dockerBusy ? '检测中…' : '重新检测'}</Button>}
      >
        <Stack spacing={1.5}>
          <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', alignItems: 'center' }}>
            <StatusBadge tone={dockerEnvironment.tone} label={dockerEnvironment.label}/>
            <StatusBadge
              tone={dockerStatus?.amaneRunning ? 'success' : dockerStatus?.amaneExists ? 'warning' : 'neutral'}
              label={`Amane：${dockerStatus?.amaneRunning ? '运行中' : dockerStatus?.amaneStatus || '未部署'}`}
            />
            <StatusBadge
              tone={dockerStatus?.metaTubeRunning ? 'success' : dockerStatus?.metaTubeExists ? 'warning' : 'neutral'}
              label={`MetaTube：${dockerStatus?.metaTubeRunning ? '运行中' : dockerStatus?.metaTubeStatus || '未部署'}`}
            />
            {dockerStatus?.amaneTokenReady && <Chip size="small" color="success" variant="outlined" label="Amane Token 已就绪"/>}
            {dockerStatus?.dockerVersion && <Chip size="small" variant="outlined" label={dockerStatus.dockerVersion}/>}
            {dockerStatus?.dockerDesktopInstalled && <Chip size="small" variant="outlined" label="Docker Desktop 已安装"/>}
            {dockerStatus?.dockerComposeAvailable && <Chip size="small" variant="outlined" label={`Compose ${dockerStatus.dockerComposeVersion || 'v2'}`}/>}
            {scraperUpdateSummary && <Chip size="small" color="warning" label={`有新版可更新：${scraperUpdateSummary}`}/>}
          </Stack>
          {(dockerStatus?.environmentReason || dockerStatus?.environmentHint)
            && !['not_installed', 'daemon_stopped', 'permission_or_wsl_error', 'compose_missing'].includes(dockerStatus?.environmentState ?? '') && (
            <Alert severity={dockerStatus?.environmentState === 'ready' ? 'success' : 'info'}>
              {dockerStatus?.environmentReason && <Typography variant="body2">{dockerStatus.environmentReason}</Typography>}
              {dockerStatus?.environmentHint && <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 0.35 }}>{dockerStatus.environmentHint}</Typography>}
            </Alert>
          )}
          {dockerBusy && (
            <Stack spacing={0.5}>
              <LinearProgress/>
              <Typography variant="caption" color="primary.main">
                正在操作本机 Docker 同步服务（首次拉取镜像视网络约需 1～3 分钟），请耐心等待…
              </Typography>
            </Stack>
          )}
          {dockerWaitingStart && !dockerBusy && (
            <Stack spacing={0.5}>
              <LinearProgress/>
              <Typography variant="caption" color="primary.main">
                正在等待 Docker Desktop 启动就绪，就绪后会自动启用部署按钮…
              </Typography>
            </Stack>
          )}
          {dockerStatus?.environmentState === 'not_installed' && (
            <Alert
              severity="info"
              action={<Button size="small" color="inherit" variant="outlined" onClick={() => openExternalLink('https://www.docker.com/products/docker-desktop/')}>下载 Docker Desktop</Button>}
            >
              未检测到 Docker Desktop（仅用内置 JavBus 时无需安装）；安装并启动后点击「重新检测」即可一键部署。若安装过程提示 WSL 2 下载缓慢，可直接用微软官方 `wsl.x64.msi` 离线安装，无需安装 Ubuntu。
            </Alert>
          )}
          {dockerStatus?.environmentState === 'daemon_stopped' && (
            <Alert
              severity="warning"
              action={<Button size="small" color="inherit" variant="outlined" disabled={dockerBusy} onClick={() => void launchDesktopDocker()}>一键启动 Docker Desktop</Button>}
            >
              <Typography variant="body2">Docker Desktop 已安装但当前未启动。点击右侧「一键启动 Docker Desktop」后即可一键部署；如仅用内置 JavBus 刮削则无需启动 Docker。</Typography>
            </Alert>
          )}
          {dockerStatus?.environmentState === 'permission_or_wsl_error' && (
            <Alert severity="error">
              <Typography variant="body2">无法访问 Docker 后台：请确认当前 Windows 用户有 Docker Desktop 权限，并检查 WSL 2 是否正常运行（若在线安装 WSL 2 缓慢，可用微软官方 `wsl.x64.msi` 离线安装，无需安装 Ubuntu）。修复后点击「重新检测」。</Typography>
              {dockerStatus.environmentReason && (
                <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 0.35, wordBreak: 'break-word' }}>
                  {dockerStatus.environmentReason}
                </Typography>
              )}
            </Alert>
          )}
          {dockerStatus?.environmentState === 'compose_missing' && (
            <Alert severity="warning">
              当前 Docker 缺少 Compose v2（`docker compose` 不可用）。请更新 Docker Desktop 后重新检测。
            </Alert>
          )}
          {dockerStatus && !dockerStatus.composeExists && (dockerStatus.amaneExists || dockerStatus.metaTubeExists) && (
            <Alert severity="info">
              检测到本机已存在同名容器（lmm-amane 或 lmm-metatube）；如需改由此处一键托管，请先在 Docker Desktop 移除旧容器。
            </Alert>
          )}
          {(dockerStatus?.switchedPorts?.length ?? 0) > 0 && (
            <Alert severity="warning">
              <Typography variant="body2" sx={{ fontWeight: 800 }}>已自动切换冲突端口</Typography>
              {dockerStatus!.switchedPorts.map(item => <Typography key={`${item.service}:${item.oldPort}:${item.newPort}`} variant="body2">
                {item.service === 'amane' ? 'Amane' : 'MetaTube'}：{item.oldPort} → {item.newPort}（{item.reason}）
              </Typography>)}
            </Alert>
          )}
          {dockerStatus?.dockerRunning && (
            <Stack direction="row" spacing={0.75} useFlexGap sx={{ flexWrap: 'wrap', alignItems: 'center' }}>
              <Typography variant="caption" color="text.secondary">本机镜像状态：</Typography>
              <StatusBadge tone={dockerStatus.amaneImageExists ? 'success' : 'warning'} label={dockerStatus.amaneImageExists ? 'Amane 镜像已就绪' : '缺少 Amane 镜像'}/>
              <StatusBadge tone={dockerStatus.metaTubeImageExists ? 'success' : 'warning'} label={dockerStatus.metaTubeImageExists ? 'MetaTube 镜像已就绪' : '缺少 MetaTube 镜像'}/>
            </Stack>
          )}
          {dockerStatus?.dockerRunning && (dockerStatus.missingImages?.length ?? 0) > 0 && (
            <Alert severity="warning">
              <Typography variant="body2" sx={{ fontWeight: 750 }}>缺失镜像：{dockerStatus.missingImages!.join('、')}</Typography>
              <Typography variant="caption" component="div" sx={{ mt: 0.35 }}>
                点击「一键部署 / 更新镜像」时若直连 ghcr.io 失败，将自动回退国内镜像（ghcr.nju.edu.cn / ghcr.m.daocloud.io）；如仍受限，可在 Docker Desktop 配置代理或使用下方「导入离线镜像 (.tar)」。
              </Typography>
            </Alert>
          )}
          {dockerError && <Alert severity="error">{dockerError}</Alert>}
          {dockerStatus?.message
            && !dockerError
            && dockerStatus.dockerInstalled
            && dockerStatus.environmentState === 'ready'
            && dockerStatus.message !== dockerStatus.environmentReason && (
            <Typography variant="body2" color="text.secondary">{dockerStatus.message}</Typography>
          )}
          <Box sx={{ display: 'grid', gridTemplateColumns: { xs: '1fr', sm: 'repeat(2, minmax(0, 1fr))' }, gap: 1 }}>
            <TextField
              size="small"
              type="number"
              label="Amane 端口"
              value={dockerAmanePort}
              disabled={dockerBusy}
              onChange={event => setDockerAmanePort(event.target.value)}
            />
            <TextField
              size="small"
              type="number"
              label="MetaTube 端口"
              value={dockerMetaTubePort}
              disabled={dockerBusy}
              onChange={event => setDockerMetaTubePort(event.target.value)}
            />
          </Box>
          <Stack spacing={0.5}>
            {dockerPortChecking && <Typography variant="caption" color="text.secondary">正在预检端口…</Typography>}
            {dockerPortCheck && [dockerPortCheck.amane, dockerPortCheck.metaTube].map((check, index) => (
              <Typography key={`${check.port}:${index}`} variant="caption" sx={{ color: check.status === 'free' ? 'success.main' : 'error.main', fontWeight: check.status === 'free' ? 500 : 700 }}>
                {index === 0 ? 'Amane' : 'MetaTube'} 端口 {check.port}：{check.status === 'free' ? '可用' : check.message}
              </Typography>
            ))}
          </Stack>
          <Stack spacing={0.75}>
            <Stack direction="row" spacing={0.75} useFlexGap sx={{ flexWrap: 'wrap', alignItems: 'center' }}>
              <Typography variant="caption" color="text.secondary">查看容器最近日志：</Typography>
              {(['amane', 'metatube'] as const).map(service => (
                <Button key={service} size="small" variant={dockerLogsService === service ? 'contained' : 'outlined'} disabled={dockerLogsBusy} onClick={() => void toggleDockerLogs(service)}>
                  {service === 'amane' ? 'Amane' : 'MetaTube'}
                </Button>
              ))}
            </Stack>
            {dockerLogsService && <Paper variant="outlined" sx={{ p: 1, borderRadius: 1.5, bgcolor: 'action.hover' }}>
              {dockerLogsBusy ? <Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}><CircularProgress size={14}/><Typography variant="caption">读取中…</Typography></Stack>
                : dockerLogs ? <Box component="pre" sx={{ m: 0, maxHeight: 220, overflow: 'auto', fontSize: '0.7rem', lineHeight: 1.35, whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{dockerLogs.lines.length ? dockerLogs.lines.join('\n') : dockerLogs.message}</Box>
                  : null}
            </Paper>}
          </Stack>
          {dockerStatus?.composeExists && (dockerStatus.configuredProxy || '').trim() !== UNIFIED_CONTAINER_PROXY_RELAY_URL && (
            <Alert severity="warning">
              检测到当前本机同步容器仍使用旧版独立代理配置（{dockerStatus.configuredProxy || '未配置/直连'}）；建议点击下方「应用配置并重新部署」（或「启动」）切换为 LMM 统一代理中继，后续改代理无需再重建容器。
            </Alert>
          )}
          {(() => {
            const dockerDeployed = Boolean(dockerStatus?.composeExists)
            const dockerAnyRunning = Boolean(dockerStatus?.amaneRunning || dockerStatus?.metaTubeRunning)
            const dockerAllRunning = Boolean(dockerStatus?.amaneRunning && dockerStatus?.metaTubeRunning)
            const dockerPortAmane = Number.parseInt(dockerAmanePort, 10) || 18086
            const dockerPortMeta = Number.parseInt(dockerMetaTubePort, 10) || 8080
            const dockerConfigDirty = dockerDeployed && Boolean(dockerStatus) && (
              (dockerStatus!.amanePort >= 1024 && dockerPortAmane !== dockerStatus!.amanePort)
              || (dockerStatus!.metaTubePort >= 1024 && dockerPortMeta !== dockerStatus!.metaTubePort)
              || (dockerStatus!.configuredProxy || '').trim() !== UNIFIED_CONTAINER_PROXY_RELAY_URL
            )
            return (
              <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', justifyContent: 'flex-end' }}>
                {(!dockerDeployed || dockerConfigDirty) && (
                  <Button
                    size="small"
                    variant="contained"
                    disabled={dockerBusy || !dockerStatus?.dockerRunning}
                    onClick={() => void deployDockerScrapers(false)}
                  >
                    {dockerBusy ? '处理中…' : (dockerDeployed ? '应用配置并重新部署' : '一键安装并接入')}
                  </Button>
                )}
                {dockerDeployed && (
                  <>
                    {!dockerAllRunning && (
                      <Button
                        size="small"
                        variant={dockerConfigDirty ? 'outlined' : 'contained'}
                        disabled={dockerBusy || !dockerStatus?.dockerRunning}
                        onClick={() => void controlDockerScrapers('start')}
                      >
                        {dockerBusy ? '处理中…' : '启动'}
                      </Button>
                    )}
                    {dockerAnyRunning && (
                      <Button size="small" variant="outlined" disabled={dockerBusy || !dockerStatus?.dockerRunning} onClick={() => void controlDockerScrapers('stop')}>停止</Button>
                    )}
                    {dockerAnyRunning && (
                      <Button size="small" variant="outlined" disabled={dockerBusy || !dockerStatus?.dockerRunning} onClick={() => void controlDockerScrapers('restart')}>重启</Button>
                    )}
                    <Button size="small" variant={scraperUpdateSummary ? 'contained' : 'outlined'} color={scraperUpdateSummary ? 'warning' : 'primary'} disabled={dockerBusy || !dockerStatus?.dockerRunning} onClick={() => void deployDockerScrapers(true)}>
                      {scraperUpdateSummary ? '更新镜像（有新版）' : '更新镜像'}
                    </Button>
                    {dockerAnyRunning && (
                      <Button size="small" variant="outlined" color="success" disabled={dockerBusy} onClick={() => void syncLocalDockerPreset()}>
                        同步地址与 Token
                      </Button>
                    )}
                    <Button size="small" variant="outlined" color="warning" disabled={dockerBusy || !dockerStatus?.dockerRunning} onClick={() => void controlDockerScrapers('remove')}>移除容器</Button>
                    {dockerStatus?.stackDir && (
                      <Button size="small" variant="text" onClick={() => desktopPlatform.openDirectory(dockerStatus.stackDir).catch((reason: Error) => setNotice(reason.message))}>
                        打开数据目录
                      </Button>
                    )}
                  </>
                )}
                <Button size="small" variant="outlined" disabled={dockerBusy || !dockerStatus?.dockerRunning} onClick={() => void importDockerScraperArchive()}>
                  导入离线镜像 (.tar)
                </Button>
              </Stack>
            )
          })()}
        </Stack>
      </SurfaceSection>
    )}
    {!capabilities.canManageLocalDockerScrapers && fnosScraper?.supported && (
      <SurfaceSection
        title="一键部署 NAS 同步服务（Amane + MetaTube）"
        description="在 NAS 独立部署 Amane 与 MetaTube（与主程序隔离），完成后自动回填配置。"
        action={<Button size="small" variant="outlined" startIcon={<RefreshRoundedIcon/>} disabled={fnosScraperBusy} onClick={() => refreshFnosScrapers(true)}>{fnosScraperBusy ? '刷新中…' : '刷新状态'}</Button>}
      >
        <Stack spacing={1.5}>
          <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', alignItems: 'center' }}>
            <Chip size="small" variant="outlined" color="primary" label={`独立项目：${fnosScraper.projectName || 'lmm-scraper'}`}/>
            <StatusBadge
              tone={fnosScraper.dockerAvailable ? 'success' : fnosScraper.state === 'queued' || fnosScraper.state === 'running' ? 'info' : 'warning'}
              label={fnosScraper.dockerAvailable ? 'NAS Docker 已就绪' : fnosScraper.state === 'queued' || fnosScraper.state === 'running' ? '正在连接 NAS Docker…' : 'Docker 未就绪'}
            />
            <StatusBadge
              tone={fnosScraper.amaneRunning ? 'success' : fnosScraper.amaneExists ? 'warning' : 'neutral'}
              label={`Amane：${fnosScraper.amaneRunning ? '运行中' : fnosScraper.amaneStatus || '未创建'}`}
            />
            <StatusBadge
              tone={fnosScraper.metaTubeRunning ? 'success' : fnosScraper.metaTubeExists ? 'warning' : 'neutral'}
              label={`MetaTube：${fnosScraper.metaTubeRunning ? '运行中' : fnosScraper.metaTubeStatus || '未创建'}`}
            />
            {fnosScraper.amaneTokenReady && <Chip size="small" color="success" variant="outlined" label="Amane Token 已就绪"/>}
            {fnosScraper.hostLanIp && <Chip size="small" variant="outlined" label={`NAS IP：${fnosScraper.hostLanIp}`}/>}
            {scraperUpdateSummary && <Chip size="small" color="warning" label={`有新版可更新：${scraperUpdateSummary}`}/>}
          </Stack>
          {(() => {
            const missingImages = fnosScraper.dockerAvailable
              ? (fnosScraper.missingImages && fnosScraper.missingImages.length > 0
                  ? fnosScraper.missingImages.filter(name => name !== 'Javinizer')
                  : [
                      ...(fnosScraper.amaneImageExists === false ? ['Amane'] : []),
                      ...(fnosScraper.metaTubeImageExists === false ? ['MetaTube'] : []),
                    ])
              : []
            const missingContainers = fnosScraper.dockerAvailable && fnosScraper.composeExists
              ? [
                  ...(!fnosScraper.amaneExists ? ['Amane'] : []),
                  ...(!fnosScraper.metaTubeExists ? ['MetaTube'] : []),
                ]
              : []
            const missingServices = (fnosScraper.missingServices ?? []).filter(name => name !== 'Javinizer')
            const hasGap = fnosScraper.dockerAvailable && (
              missingImages.length > 0
              || (fnosScraper.composeExists && (
                missingContainers.length > 0
                || missingServices.length > 0
                || Boolean(fnosScraper.composeOutdated)
              ))
            )
            if (!hasGap) return null
            const imageRefs: Record<string, string> = {
              Amane: 'ghcr.io/sqzw-x/amane:latest',
              MetaTube: 'ghcr.io/metatube-community/metatube-server:latest',
            }
            const missingImageDetail = missingImages
              .map(name => imageRefs[name] ? `${name}（${imageRefs[name]}）` : name)
              .join('、')
            return (
              <Alert severity="warning">
                {missingImages.length > 0 && (
                  <>
                    NAS Docker 尚未找到以下同步镜像：{missingImageDetail}。若 NAS Docker 可直接联网，请点击下方「{fnosScraper.composeExists ? '补齐并重新部署' : '一键部署并接入 NAS 同步服务'}」或「更新镜像」自动拉取；若连接 ghcr.io 受限，请先在飞牛 Docker「本地镜像」导入上述镜像后再部署。
                  </>
                )}
                {missingImages.length === 0 && (missingServices.length > 0 || missingContainers.length > 0 || fnosScraper.composeOutdated) && (
                  <>
                    检测到现有 NAS 同步配置或容器不完整
                    {missingServices.length > 0 ? `（旧配置缺少服务：${missingServices.join('、')}）` : missingContainers.length > 0 ? `（未创建容器：${missingContainers.join('、')}）` : '（需要更新代理绕过配置）'}
                    ，请点击下方「补齐并重新部署」创建并接入。
                  </>
                )}
              </Alert>
            )
          })()}
          {(() => {
            const lf = fnosScraper.lastFailure
            if (!lf) return null
            const bothHealthyRunning = fnosScraper.amaneRunning && fnosScraper.metaTubeRunning && fnosScraper.state !== 'failed'
            const isStaleRecovery = bothHealthyRunning && (
              lf.action === 'deploy'
              || lf.action === 'start'
              || (lf.updatedAt > 0 && (Date.now() / 1000 - lf.updatedAt) > 600)
            )
            if (isStaleRecovery) return null
            return (
              <Alert severity="warning">
                <Typography variant="body2" sx={{ fontWeight: 800 }}>
                  上次失败：{lf.action || lf.stage} · {new Date(lf.updatedAt * 1000).toLocaleString()}
                </Typography>
                <Typography variant="body2">{lf.error || lf.message}</Typography>
                {lf.serviceDiagnostics && Object.entries(lf.serviceDiagnostics).map(([service, text]) => (
                  <Box component="details" key={service} sx={{ mt: 0.5 }}>
                    <Typography component="summary" variant="caption" sx={{ cursor: 'pointer' }}>{service} 诊断</Typography>
                    <Box component="pre" sx={{ m: 0, mt: 0.25, maxHeight: 160, overflow: 'auto', whiteSpace: 'pre-wrap', fontSize: '0.68rem' }}>{text}</Box>
                  </Box>
                ))}
              </Alert>
            )
          })()}
          {!fnosScraper.composeExists && (fnosScraper.amaneExists || fnosScraper.metaTubeExists) && (
            <Alert severity="info">
              检测到宿主机已存在同名容器（lmm-amane / lmm-metatube）；如需改由此处一键托管，请先在飞牛 Docker 移除旧容器。
            </Alert>
          )}
          <Box sx={{ display: 'grid', gridTemplateColumns: { xs: '1fr', sm: 'repeat(2, minmax(0, 1fr))' }, gap: 1 }}>
            <TextField
              size="small"
              type="number"
              label="Amane 对外端口"
              value={fnosAmanePort}
              disabled={fnosScraperBusy || fnosScraper.state === 'running' || fnosScraper.state === 'queued'}
              onChange={event => setFnosAmanePort(event.target.value)}
            />
            <TextField
              size="small"
              type="number"
              label="MetaTube 对外端口"
              value={fnosMetaTubePort}
              disabled={fnosScraperBusy || fnosScraper.state === 'running' || fnosScraper.state === 'queued'}
              onChange={event => setFnosMetaTubePort(event.target.value)}
            />
          </Box>
          {fnosScraper.composeExists && (fnosScraper.configuredProxy || '').trim() !== UNIFIED_CONTAINER_PROXY_RELAY_URL && (
            <Alert severity="warning">
              检测到当前已部署的同步容器仍使用旧版独立代理配置（{fnosScraper.configuredProxy || '未配置/直连'}）；建议点击下方「应用配置并重新部署」切换为 LMM 统一代理中继，后续改代理无需再重建容器。
            </Alert>
          )}
          {(fnosScraperBusy || fnosScraper.state === 'queued' || fnosScraper.state === 'running') && (
            <Stack spacing={0.5}>
              <LinearProgress/>
              <Typography variant="caption" color="primary.main">
                {fnosScraper.message || '正在后台部署 NAS 同步服务（首次拉取镜像视网络约需 30～120 秒），页面会自动刷新进度…'}
              </Typography>
            </Stack>
          )}
          {fnosScraperError && <Alert severity="error">{fnosScraperError}</Alert>}
          {fnosScraper.message && !fnosScraperError && fnosScraper.state !== 'queued' && fnosScraper.state !== 'running' && (
            <Typography variant="body2" color="text.secondary">{fnosScraper.message}</Typography>
          )}
          {(() => {
            const fnosActionRunning = fnosScraperBusy || fnosScraper.state === 'queued' || fnosScraper.state === 'running'
            const fnosDeployed = fnosScraper.composeExists
            const fnosAnyRunning = fnosScraper.amaneRunning || fnosScraper.metaTubeRunning
            const fnosAllRunning = fnosScraper.amaneRunning && fnosScraper.metaTubeRunning
            const fnosPortAmane = Number.parseInt(fnosAmanePort, 10) || 18086
            const fnosPortMeta = Number.parseInt(fnosMetaTubePort, 10) || 8080
            const fnosConfigDirty = fnosDeployed && (
              (fnosScraper.amanePort >= 1024 && fnosPortAmane !== fnosScraper.amanePort)
              || (fnosScraper.metaTubePort >= 1024 && fnosPortMeta !== fnosScraper.metaTubePort)
              || (fnosScraper.configuredProxy || '').trim() !== UNIFIED_CONTAINER_PROXY_RELAY_URL
            )
            const missingImagesCount = (fnosScraper.missingImages ?? []).filter(name => name !== 'Javinizer').length
            const missingContainers = fnosDeployed && fnosScraper.dockerAvailable && (!fnosScraper.amaneExists || !fnosScraper.metaTubeExists)
            const fnosNeedsRepair = fnosDeployed && (Boolean(fnosScraper.composeOutdated) || missingImagesCount > 0 || missingContainers)
            return (
              <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', justifyContent: 'flex-end' }}>
                {(!fnosDeployed || fnosConfigDirty || fnosNeedsRepair) && (
                  <Button
                    size="small"
                    variant="contained"
                    disabled={fnosActionRunning}
                    onClick={() => void triggerFnosScraperAction('deploy')}
                  >
                    {fnosScraper.state === 'queued' || fnosScraper.state === 'running'
                      ? '部署执行中…'
                      : (fnosDeployed ? (fnosConfigDirty ? '应用配置并重新部署' : '补齐并重新部署') : '一键部署并接入 NAS 同步服务')}
                  </Button>
                )}
                {fnosDeployed && (
                  <>
                    {!fnosAllRunning && (
                      <Button
                        size="small"
                        variant={fnosConfigDirty || fnosNeedsRepair ? 'outlined' : 'contained'}
                        disabled={fnosActionRunning}
                        onClick={() => void triggerFnosScraperAction('start')}
                      >
                        启动
                      </Button>
                    )}
                    {fnosAnyRunning && (
                      <Button size="small" variant="outlined" disabled={fnosActionRunning} onClick={() => void triggerFnosScraperAction('stop')}>停止</Button>
                    )}
                    {fnosAnyRunning && (
                      <Button size="small" variant="outlined" disabled={fnosActionRunning} onClick={() => void triggerFnosScraperAction('restart')}>重启</Button>
                    )}
                    <Button size="small" variant={scraperUpdateSummary ? 'contained' : 'outlined'} color={scraperUpdateSummary ? 'warning' : 'primary'} disabled={fnosActionRunning} onClick={() => void triggerFnosScraperAction('pull')}>
                      {scraperUpdateSummary ? '更新镜像（有新版）' : '更新镜像'}
                    </Button>
                    {fnosAnyRunning && (
                      <Button size="small" variant="outlined" color="success" disabled={fnosScraperBusy} onClick={() => void applyFnosScraperPreset(fnosScraper)}>
                        同步地址与 Token
                      </Button>
                    )}
                    <Button size="small" variant="outlined" color="warning" disabled={fnosActionRunning} onClick={() => void triggerFnosScraperAction('remove')}>移除容器</Button>
                  </>
                )}
              </Stack>
            )
          })()}
        </Stack>
      </SurfaceSection>
    )}
    {!capabilities.canManageLocalDockerScrapers && fnosScraper !== undefined && !fnosScraper.supported && (
      <SurfaceSection
        title="NAS 独立部署同步服务模板（Amane + MetaTube）"
        description="通用 NAS（群晖 / 绿联 / 威联通等）可复制下方模板新建独立项目「lmm-scraper」。"
      >
        <Stack spacing={1.5}>
          <Paper variant="outlined" sx={{ p: 1.25, borderRadius: 2, bgcolor: 'action.hover' }}>
            <Typography variant="caption" color="text.secondary" component="div">
              • <strong>推荐项目名称：</strong>「lmm-scraper」（与 LMM 主程序完全独立，互不影响）。<br/>
              • <strong>Amane（默认端口 18086）</strong>：多源增强同步 · <strong>MetaTube（默认端口 8080）</strong>：备用同步源。
            </Typography>
          </Paper>
          <Box sx={{ display: 'grid', gridTemplateColumns: { xs: '1fr', sm: 'repeat(3, minmax(0, 1fr))' }, gap: 1 }}>
            <TextField
              size="small"
              label="Amane 端口"
              type="number"
              value={composeAmanePort}
              onChange={event => setComposeAmanePort(event.target.value)}
            />
            <TextField
              size="small"
              label="MetaTube 端口"
              type="number"
              value={composeMetaTubePort}
              onChange={event => setComposeMetaTubePort(event.target.value)}
            />
            <TextField
              size="small"
              label="数据目录前缀"
              value={composeDataDir}
              onChange={event => setComposeDataDir(event.target.value)}
            />
          </Box>
          <Typography variant="caption" color="text.secondary">
            模板已自动配置 <code>HTTP_PROXY / HTTPS_PROXY = {UNIFIED_CONTAINER_PROXY_RELAY_URL}</code>，直接跟随下方「外网刮削与更新代理」并实时热生效（请确保 LMM 主容器已映射端口 47839）。
          </Typography>
          <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', justifyContent: 'flex-end' }}>
            <Button size="small" variant="outlined" onClick={() => void copyScraperCompose()}>
              一键复制 Compose 模板
            </Button>
            <Button size="small" variant="outlined" startIcon={<CloudDownloadRoundedIcon/>} onClick={downloadScraperCompose}>
              下载 docker-compose.yml
            </Button>
            <Button size="small" variant="outlined" onClick={() => setComposePreviewOpen(value => !value)}>
              {composePreviewOpen ? '收起 YAML 预览' : '展开 YAML 预览'}
            </Button>
          </Stack>
          {composePreviewOpen && (
            <TextField
              multiline
              minRows={10}
              maxRows={18}
              label="docker-compose.yml 模板"
              value={composeYamlText}
              slotProps={{ input: { readOnly: true } }}
              sx={{ '& textarea': { fontFamily: 'monospace', fontSize: '0.8rem' } }}
            />
          )}
          <Typography variant="caption" color="text.secondary">
            使用方法：在 NAS Docker「Compose」新建项目（项目名称建议填「lmm-scraper」）粘贴模板或导入下载的 docker-compose.yml 启动；Amane Token 保存在项目目录下的 {normalizedComposeDataDir}/amane-data/token 文件中，回到下方填入 http://&lt;NAS_IP&gt;:{composeAmanePort || '18086'}/、Token 与 http://&lt;NAS_IP&gt;:{composeMetaTubePort || '8080'}/ 并测试保存即可。
          </Typography>
        </Stack>
      </SurfaceSection>
    )}
    </Box>
    <Box data-guide-target="settings-plugins-providers">
    <SurfaceSection
      title="外部同步服务"
      titleExtra={<HelpTip heading="同步服务说明" title="Amane / MetaTube 支持上方一键部署自动接入；JavBus 为内置直连来源，连接检测按需触发。点击「站点 Cookie」可集中测试并同步 5 站 Cookie 到 Amane。" />}
      description="管理元数据与图片同步来源开关与连接配置。"
      action={
        <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap' }}>
          <Button size="small" variant="outlined" onClick={() => setCookieDialogOpen(true)}>
            {allCookieConfiguredCount > 0 ? `站点 Cookie (${allCookieConfiguredCount}/5)` : '站点 Cookie'}
          </Button>
          <Button size="small" variant="outlined" startIcon={<RefreshRoundedIcon/>} disabled={diagnosticsBusy} onClick={() => { void refreshAmane(); refreshScraperVersions(true); refreshDiagnostics() }}>{diagnosticsBusy ? '检测中…' : '检测全部来源'}</Button>
        </Stack>
      }
    >
      <Stack spacing={1}>
        <PluginRow title="Amane 增强同步" description="多源影片元数据、演员和图片资料补充。" status={amaneStatusLabel} tone={amaneStatusTone} versionBadge={renderVersionBadge(scraperVersions?.amane)} enabled={amane.enabled} onEnabledChange={enabled => setAmane({ ...amane, enabled })} expanded={expandedPlugin === 'amane'} onToggle={() => setExpandedPlugin(expandedPlugin === 'amane' ? '' : 'amane')} onSave={saveAmaneDialog} actions={<Button size="small" variant="outlined" onClick={() => updateTestResult('Amane', bridge.testAmane(amane))}>测试同步</Button>}>
          <TextField size="small" fullWidth label="Amane 服务地址" placeholder="http://127.0.0.1:18086/" value={amane.baseUrl} onChange={event => setAmane({ ...amane, baseUrl: event.target.value })}/>
          <TextField
            size="small"
            fullWidth
            label="API Token"
            type={showAmaneToken ? 'text' : 'password'}
            autoComplete="new-password"
            helperText="一键部署会自动填入；如需手工部署或排障，请查看安装与配置指南。"
            value={amane.apiToken}
            onChange={event => setAmane({ ...amane, apiToken: event.target.value })}
            slotProps={{
              input: {
                endAdornment: (
                  <InputAdornment position="end">
                    <Tooltip title={showAmaneToken ? '隐藏 API Token' : '查看明文'}>
                      <IconButton
                        size="small"
                        aria-label="显示或隐藏 Amane API Token"
                        onClick={() => setShowAmaneToken(value => !value)}
                      >
                        {showAmaneToken ? <VisibilityOffRoundedIcon fontSize="small"/> : <VisibilityRoundedIcon fontSize="small"/>}
                      </IconButton>
                    </Tooltip>
                    <Tooltip title="复制 API Token">
                      <span>
                        <IconButton
                          size="small"
                          edge="end"
                          aria-label="复制 Amane API Token"
                          disabled={!amane.apiToken.trim()}
                          onClick={() => {
                            void copyTextToClipboard(amane.apiToken.trim()).then((copied) => {
                              setNotice(copied ? '已复制 Amane API Token' : '复制失败，请点击眼睛图标显示后手动复制。')
                            })
                          }}
                        >
                          <ContentCopyRoundedIcon fontSize="small"/>
                        </IconButton>
                      </span>
                    </Tooltip>
                  </InputAdornment>
                ),
              },
            }}
          />
          <Box sx={{ display: 'grid', gridTemplateColumns: { xs: '1fr', sm: 'repeat(2, minmax(0, 1fr))' }, gap: 1.5 }}>
            <TextField size="small" type="number" label="单次等待超时（秒）" value={amane.timeoutSeconds ?? 120} onChange={event => setAmane({ ...amane, timeoutSeconds: Number(event.target.value) })} slotProps={{ htmlInput: { min: 15, max: 180 } }} helperText="Amane 单片刮削等待上限（15–180 秒），外部队列较慢时可调高。"/>
            <TextField size="small" type="number" label="最大同步并发数" value={amane.maxConcurrent ?? 3} onChange={event => setAmane({ ...amane, maxConcurrent: Number(event.target.value) })} slotProps={{ htmlInput: { min: 1, max: 12 } }} helperText="智能自适应并发的硬上限（1–12，推荐 2–4），避免一次塞爆 Amane 队列。"/>
          </Box>
          <Paper variant="outlined" sx={{ p: 1.25, borderRadius: 2, bgcolor: 'action.hover' }}>
            <Stack direction="row" spacing={1} sx={{ alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' }}>
              <Box>
                <Typography variant="body2" sx={{ fontWeight: 700 }}>站点 Cookie（自动同步到 Amane）</Typography>
                <Typography variant="caption" color="text.secondary">
                  {allCookieConfiguredCount > 0
                    ? `已配置 ${allCookieConfiguredCount}/5 个站点 Cookie（JavDB / JavBus / JavLibrary / DMM / FC2）。`
                    : '支持集中配置 JavDB / JavBus / JavLibrary / DMM / FC2 Cookie，一键测试并同步到 Amane。'}
                </Typography>
              </Box>
              <Button size="small" variant="outlined" onClick={() => setCookieDialogOpen(true)}>
                打开站点 Cookie 设置
              </Button>
            </Stack>
          </Paper>
          <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', justifyContent: 'flex-end' }}>
            <Button size="small" variant="outlined" startIcon={<OpenInNewRoundedIcon/>} disabled={amaneWebOpening || !amane.baseUrl.trim()} onClick={() => void openAmaneWebConsole()}>
              {amaneWebOpening ? '打开中…' : '打开 Amane 网页'}
            </Button>
            <Button size="small" variant="text" onClick={() => openExternalLink('https://github.com/sqzw-x/amane')}>打开 Amane 项目页</Button>
          </Stack>
        </PluginRow>
        <Box data-guide-target="settings-plugins-metatube">
        <PluginRow title="MetaTube 同步服务" description="备用同步服务：影片搜索、演员、标签、封面和图片。" status={statusFor('MetaTube', Boolean(metaTube.baseUrl.trim()))} tone={statusTone(statusFor('MetaTube', Boolean(metaTube.baseUrl.trim())))} versionBadge={renderVersionBadge(scraperVersions?.metaTube)} enabled={metaTube.enabled} onEnabledChange={enabled => setMetaTube({ ...metaTube, enabled })} expanded={expandedPlugin === 'metatube'} onToggle={() => setExpandedPlugin(expandedPlugin === 'metatube' ? '' : 'metatube')} onSave={onSave} actions={<Button size="small" variant="outlined" onClick={() => updateTestResult('MetaTube', bridge.testMetaTube(metaTube))}>测试同步</Button>}>
          <TextField size="small" fullWidth label="服务地址" placeholder="http://127.0.0.1:8080/" helperText="一键部署会自动填入；如需手工部署或查看端口说明，请参考安装与配置指南。" value={metaTube.baseUrl} onChange={event => setMetaTube({ ...metaTube, baseUrl: event.target.value })}/>
          <TextField
            size="small"
            fullWidth
            label="访问 Token（选填）"
            type={showMetaTubeToken ? 'text' : 'password'}
            placeholder="未启用鉴权可留空"
            helperText="当 MetaTube 部署在 VPS 或公网并自定义了访问 Token 时填写，请求将自动携带 Authorization: Bearer 凭证。"
            value={metaTube.apiToken ?? ''}
            onChange={event => setMetaTube({ ...metaTube, apiToken: event.target.value, apiTokenUpdateRequested: true })}
            slotProps={{
              input: {
                endAdornment: (
                  <InputAdornment position="end">
                    <Tooltip title={showMetaTubeToken ? '隐藏 Token' : '显示 Token'}>
                      <IconButton size="small" onClick={() => setShowMetaTubeToken(v => !v)} edge="end">
                        {showMetaTubeToken ? <VisibilityOffRoundedIcon fontSize="small"/> : <VisibilityRoundedIcon fontSize="small"/>}
                      </IconButton>
                    </Tooltip>
                    {Boolean(metaTube.apiToken?.trim()) && (
                      <Button
                        size="small"
                        variant="text"
                        color="inherit"
                        sx={{ minWidth: 0, ml: 0.5, px: 0.75, fontSize: '0.75rem' }}
                        onClick={() => setMetaTube({ ...metaTube, apiToken: '', apiTokenUpdateRequested: true })}
                      >
                        清除
                      </Button>
                    )}
                  </InputAdornment>
                ),
              },
            }}
          />
          <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', justifyContent: 'flex-end' }}>
            <Button size="small" variant="text" onClick={() => openExternalLink('https://github.com/metatube-community/metatube-sdk-go')}>打开 MetaTube 项目页</Button>
          </Stack>
        </PluginRow>
        </Box>
        <PluginRow title="JavBus 在线数据源" description="内置直连：影片标题、导演、系列与封面补充。" status={statusFor('JavBus', Boolean((javBus.baseUrl || 'https://www.javbus.com/').trim()))} tone={statusTone(statusFor('JavBus', Boolean((javBus.baseUrl || 'https://www.javbus.com/').trim())))} enabled={javBus.enabled} onEnabledChange={enabled => setJavBus({ ...javBus, enabled })} expanded={expandedPlugin === 'javbus'} onToggle={() => setExpandedPlugin(expandedPlugin === 'javbus' ? '' : 'javbus')} onSave={onSave} actions={<Button size="small" variant="outlined" onClick={() => updateTestResult('JavBus', bridge.testJavBus(javBus))}>测试搜索</Button>}>
          <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center' }}>
            <Typography variant="caption" color="text.secondary">内置直连来源，无需额外下载服务或放入插件目录。</Typography>
            <HelpTip heading="JavBus 直连与排障说明" title={'内置直连来源，无需额外下载服务或放入插件目录。如国内直连超时，请在下方「来源网络」配置 HTTP 代理。\n\n遇到验证页或 Cookie 失效时：\n1) 在电脑浏览器打开当前 JavBus 域名并完成一次人机验证；\n2) 按 F12 → Network → 刷新首页 → 复制任意文档请求头中的 Cookie 整行值；\n3) 粘贴到下方保存，或补充可用镜像域名后点「批量测通镜像池」。'} />
          </Stack>
          <TextField size="small" fullWidth label="当前域名" value={javBus.baseUrl} placeholder="https://www.javbus.com/" onChange={event => setJavBus({ ...javBus, baseUrl: event.target.value })}/>
          <Paper variant="outlined" sx={{ p: 1.25, borderRadius: 2 }}>
            <Stack spacing={1}>
              <Typography variant="body2" sx={{ fontWeight: 700 }}>安全更换域名（测通才替换）</Typography>
              <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1} sx={{ alignItems: { sm: 'center' } }}>
                <TextField size="small" fullWidth label="测试新域名" placeholder="https://www.javbus.com/" value={javBusCandidateUrl} onChange={event => setJavBusCandidateUrl(event.target.value)}/>
                <Button size="small" variant="outlined" disabled={javBusUrlTestBusy} onClick={testCandidateJavBusUrl} sx={{ whiteSpace: 'nowrap', flexShrink: 0 }}>
                  {javBusUrlTestBusy ? '测试中…' : '测通并应用'}
                </Button>
                <Button size="small" variant="text" onClick={() => { setJavBus({ ...javBus, baseUrl: 'https://www.javbus.com/' }); setJavBusUrlTestResult(undefined) }} sx={{ whiteSpace: 'nowrap', flexShrink: 0 }}>
                  恢复默认
                </Button>
              </Stack>
              {javBusUrlTestResult && (
                <Alert severity={javBusUrlTestResult.success ? 'success' : 'warning'}>
                  {javBusUrlTestResult.success
                    ? `检测通过（${javBusUrlTestResult.elapsedMilliseconds}ms），已填入主域名；原镜像配置未丢失。`
                    : `新域名未通过检测，已保留原可用域名：${javBusUrlTestResult.message}`}
                </Alert>
              )}
            </Stack>
          </Paper>
          <TextField size="small" fullWidth type="password" label="Cookie" value={javBus.cookie} autoComplete="new-password" helperText="修改或清空后点击保存，会替换或删除已保存的 Cookie。" onChange={event => setJavBus({ ...javBus, cookie: event.target.value, cookieUpdateRequested: true })}/>
          {javBus.cookie && <Button size="small" variant="text" color="warning" sx={{ alignSelf: 'flex-start' }} onClick={() => setJavBus({ ...javBus, cookie: '', cookieUpdateRequested: true })}>清除已保存 Cookie</Button>}
          <MirrorField label="镜像域名" value={javBus.mirrorUrls} onChange={mirrorUrls => setJavBus({ ...javBus, mirrorUrls })}/>
          {javBusMirrorResult && (
            <Paper variant="outlined" sx={{ p: 1.25, borderRadius: 2 }}>
              <Stack spacing={0.75}>
                <Typography variant="body2" sx={{ fontWeight: 700 }}>镜像池连通性与抗拦截检测结果</Typography>
                {javBusMirrorResult.items.map(item => (
                  <Stack key={item.url} direction={{ xs: 'column', sm: 'row' }} spacing={1} sx={{ alignItems: { sm: 'center' }, justifyContent: 'space-between', py: .5, borderTop: '1px solid', borderColor: 'divider' }}>
                    <Stack spacing={0.25} sx={{ minWidth: 0, flex: 1 }}>
                      <Stack direction="row" spacing={1} sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
                        <Typography variant="caption" sx={{ fontWeight: 700, wordBreak: 'break-all' }}>{item.url}</Typography>
                        <StatusBadge tone={item.reachable ? 'success' : item.status === 'RateLimited' || item.status === 'Timeout' ? 'warning' : 'error'} label={`${item.statusLabel} (${item.elapsedMilliseconds}ms)`}/>
                      </Stack>
                      <Typography variant="caption" color="text.secondary" sx={{ wordBreak: 'break-all' }}>{item.message}</Typography>
                    </Stack>
                    {item.reachable && item.url !== javBus.baseUrl && (
                      <Button size="small" variant="outlined" onClick={() => { setJavBus({ ...javBus, baseUrl: item.url }); setNotice(`已切换主域名为：${item.url}（将自动保存）`) }} sx={{ whiteSpace: 'nowrap', flexShrink: 0 }}>
                        设为主域名
                      </Button>
                    )}
                  </Stack>
                ))}
              </Stack>
            </Paper>
          )}
          <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', justifyContent: 'flex-end' }}>
            <Button size="small" variant="outlined" disabled={javBusMirrorBusy} onClick={testAllJavBusMirrors}>{javBusMirrorBusy ? '测通中…' : '批量测通镜像池'}</Button>
            <Button size="small" variant="outlined" onClick={() => setNotice('JavBus 网络配置在当前设置区域修改后会自动保存。')}>网络配置</Button>
            <Button size="small" variant="outlined" onClick={() => openExternalLink(javBus.baseUrl || 'https://www.javbus.com/')}>打开网站</Button>
          </Stack>
        </PluginRow>
      </Stack>
    </SurfaceSection>
    </Box>
    <Dialog open={cookieDialogOpen} onClose={() => setCookieDialogOpen(false)} fullWidth maxWidth="md">
      <DialogTitle sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', pr: 1.5 }}>
        <Box component="span">站点 Cookie 设置（自动同步到 Amane）</Box>
        <IconButton size="small" aria-label="关闭站点 Cookie 弹窗" onClick={() => setCookieDialogOpen(false)}>
          <CloseRoundedIcon fontSize="small"/>
        </IconButton>
      </DialogTitle>
      <DialogContent dividers>
        <Stack spacing={1.75}>
          <Stack direction="row" spacing={1} sx={{ alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' }}>
            <Box sx={{ flex: 1, minWidth: 260 }}>
              <Typography variant="body2" color="text.secondary">
                直接粘贴浏览器请求头中的 Cookie 整行（如 key1=val1; key2=val2），可先测试有效性，点击「保存并同步」后自动写入 Amane（留空保存不会覆盖 Amane 已有值）。
              </Typography>
              {amaneCookieProxySummary && (
                <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 0.5 }}>
                  最近检测通道：{amaneCookieProxySummary}
                </Typography>
              )}
            </Box>
            <Stack direction="row" spacing={0.75} useFlexGap sx={{ flexWrap: 'wrap' }}>
              <Button
                size="small"
                variant="outlined"
                startIcon={<FactCheckRoundedIcon/>}
                disabled={Boolean(amaneCookieTestBusy.all) || amaneCookieSyncBusy}
                onClick={() => void testAmaneCookiesNow()}
              >
                {amaneCookieTestBusy.all ? '测试中…' : '测试全部 Cookie'}
              </Button>
              <Button
                size="small"
                variant="outlined"
                startIcon={<PublishedWithChangesRoundedIcon/>}
                disabled={amaneCookieSyncBusy || !amane.enabled || !amane.baseUrl.trim() || !amane.apiToken.trim()}
                onClick={() => void syncAmaneCookiesNow()}
              >
                {amaneCookieSyncBusy ? '同步中…' : '立即同步 Cookie 到 Amane'}
              </Button>
            </Stack>
          </Stack>
          <Stack spacing={1.25}>
            {([
              { key: 'javDb', apiKey: 'javdb', label: 'JavDB Cookie（FC2 与绝版老片核心）', remoteKey: 'javDb', placeholder: '例如：_jdb_session=xxx; over18=1' },
              { key: 'javBus', apiKey: 'javbus', label: 'JavBus Cookie', remoteKey: 'javBus', placeholder: 'key1=val1; key2=val2' },
              { key: 'javLibrary', apiKey: 'javlibrary', label: 'JavLibrary Cookie', remoteKey: 'javLibrary', placeholder: 'key1=val1; key2=val2' },
              { key: 'dmm', apiKey: 'dmm', label: 'DMM Cookie', remoteKey: 'dmm', placeholder: 'key1=val1; key2=val2' },
              { key: 'fc2', apiKey: 'fc2', label: 'FC2 Cookie', remoteKey: 'fc2', placeholder: 'key1=val1; key2=val2' },
            ] as const).map(site => {
              const siteResult = amaneCookieTestResults[site.apiKey]
              const canTestSite = Boolean(amaneCookieDraft[site.key].trim()) || Boolean(amaneRemoteCookieStatus?.reachable && amaneRemoteCookieStatus[site.remoteKey])
              return (
                <Paper key={site.key} variant="outlined" sx={{ p: 1.25, borderRadius: 2 }}>
                  <Stack spacing={0.6}>
                    <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' }}>
                      <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
                        <Typography variant="body2" sx={{ fontWeight: 700 }}>{site.label}</Typography>
                        {amaneRemoteCookieStatus?.reachable && amaneRemoteCookieStatus[site.remoteKey] && (
                          <Chip size="small" color="success" variant="outlined" label="Amane 已配置" sx={{ height: 20, fontSize: '0.7rem' }}/>
                        )}
                        {siteResult && (
                          <Chip
                            size="small"
                            color={cookieTestStatusMeta(siteResult.status).color}
                            variant="outlined"
                            label={cookieTestStatusMeta(siteResult.status).label}
                            sx={{ height: 20, fontSize: '0.7rem' }}
                          />
                        )}
                      </Stack>
                      <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center' }}>
                        {site.key === 'javBus' && Boolean(javBus.cookie?.trim()) && (
                          <Button size="small" variant="text" sx={{ py: 0, minHeight: 22 }} onClick={() => updateAmaneCookieField('javBus', javBus.cookie.trim())}>
                            复用 JavBus 插件 Cookie
                          </Button>
                        )}
                        <Button
                          size="small"
                          variant="text"
                          disabled={Boolean(amaneCookieTestBusy[site.apiKey]) || Boolean(amaneCookieTestBusy.all) || !canTestSite}
                          onClick={() => void testAmaneCookiesNow(site.apiKey)}
                          sx={{ py: 0, minHeight: 22, minWidth: 'auto', px: 0.75 }}
                        >
                          {amaneCookieTestBusy[site.apiKey] ? '测试中…' : '测试'}
                        </Button>
                      </Stack>
                    </Stack>
                    <TextField
                      size="small"
                      fullWidth
                      type={showAmaneCookies[site.key] ? 'text' : 'password'}
                      autoComplete="new-password"
                      placeholder={site.placeholder}
                      value={amaneCookieDraft[site.key]}
                      onChange={event => updateAmaneCookieField(site.key, event.target.value)}
                      slotProps={{
                        input: {
                          endAdornment: (
                            <InputAdornment position="end">
                              <Tooltip title={showAmaneCookies[site.key] ? '隐藏 Cookie' : '查看明文'}>
                                <IconButton size="small" aria-label={`显示或隐藏 ${site.label}`} onClick={() => setShowAmaneCookies(s => ({ ...s, [site.key]: !s[site.key] }))}>
                                  {showAmaneCookies[site.key] ? <VisibilityOffRoundedIcon fontSize="small"/> : <VisibilityRoundedIcon fontSize="small"/>}
                                </IconButton>
                              </Tooltip>
                              {amaneCookieDraft[site.key] && (
                                <Button size="small" color="warning" sx={{ minWidth: 'auto', px: 0.75 }} onClick={() => updateAmaneCookieField(site.key, '')}>
                                  清空
                                </Button>
                              )}
                            </InputAdornment>
                          ),
                        },
                      }}
                    />
                    {siteResult && (
                      <Typography variant="caption" color={siteResult.status === 'valid' ? 'success.main' : 'text.secondary'}>
                        {siteResult.message}{siteResult.elapsedMs > 0 ? ` (${siteResult.elapsedMs}ms)` : ''}
                      </Typography>
                    )}
                  </Stack>
                </Paper>
              )
            })}
          </Stack>
        </Stack>
      </DialogContent>
      <DialogActions sx={{ px: 2.5, py: 1.5 }}>
        <Button onClick={() => setCookieDialogOpen(false)}>关闭</Button>
        <Button
          variant="contained"
          onClick={() => {
            void saveAmaneDialog().then((saved) => {
              if (saved) setCookieDialogOpen(false)
            })
          }}
        >
          保存并同步
        </Button>
      </DialogActions>
    </Dialog>
    <Box data-guide-target="settings-plugins-network">
    <SurfaceSection
      title="外网刮削与更新代理"
      titleExtra={<HelpTip heading="自动网络与统一代理说明" title={'• 默认「自动（推荐）」模式无需手填，按顺序自动选择：1) 直连能通就直连（兼容 TUN / 旁路由 / 海外）→ 2) 系统代理 / 环境变量 → 3) 已填备用代理 → 4) 自动扫描本机常用代理端口并填入。\n• 这是全软件唯一的代理配置入口，同时作用于本机刮削、图片下载、软件更新，以及通过 LMM 内置中继（47839 端口）联网的 Amane / MetaTube 容器，实时热生效，无需开启「允许局域网」。\n• 只有代理跑在局域网另一台独立设备（或自定义冷门端口/需账密）时才需填写地址；支持 http://、https://、socks5:// 与 socks5h://（纯 SOCKS5 端口可直接填 socks5://127.0.0.1:10808）。\n• 本机、局域网及国内主流网盘默认直连；「直连排除域名」用于补充必须直连的外网域名。'} />}
      description="默认 4 级自动探测，统一作用于本机与 47839 同步容器中继。"
    >
      <Stack spacing={1.5}>
        <Box sx={{ display: 'grid', gridTemplateColumns: { xs: '1fr', md: '180px minmax(0,1fr)' }, gap: 1.5 }}>
          <TextField select size="small" label="代理模式" value={network.proxyMode} onChange={event => setProviderNetwork({ ...network, proxyMode: event.target.value as ProviderNetworkSettings['proxyMode'] })}>
            <MenuItem value="System">自动（推荐）</MenuItem>
            <MenuItem value="Manual">仅手动代理</MenuItem>
            <MenuItem value="Direct">仅直连</MenuItem>
          </TextField>
          <TextField
            size="small"
            label={network.proxyMode === 'Manual' ? '手动代理地址' : '备用 / 自动发现代理地址（可选）'}
            placeholder={network.proxyMode === 'Manual' ? 'http://127.0.0.1:7897 或 socks5://127.0.0.1:10808' : '留空将自动查找本机代理端口（支持 HTTP / SOCKS5，如 7897 / 7890 / 10808）'}
            value={network.proxyUrl}
            disabled={network.proxyMode === 'Direct'}
            onChange={event => setProviderNetwork({ ...network, proxyUrl: event.target.value, username: '', password: '' })}
          />
        </Box>
        <Paper variant="outlined" sx={{ p: 1.25, borderRadius: 2 }}>
          <Stack spacing={1}>
            <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1} sx={{ alignItems: { sm: 'center' }, justifyContent: 'space-between' }}>
              <Stack direction="row" spacing={1} sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
                <StatusBadge
                  tone={autoNetworkBusy ? 'info' : (autoNetworkError || autoNetworkStatus?.allProbesFailed) ? 'warning' : autoNetworkStatus ? 'success' : 'neutral'}
                  label={autoNetworkBusy
                    ? '检测中…'
                    : autoNetworkStatus?.allProbesFailed
                      ? (autoNetworkStatus.proxyMode === 'Manual' ? '手动代理不可用' : '未检测到代理')
                      : autoNetworkStatus?.effectiveChannel === 'DetectedLocalPort'
                        ? '自动发现端口'
                        : autoNetworkStatus?.effectiveChannel === 'SystemProxy'
                          ? '系统代理'
                          : autoNetworkStatus?.effectiveChannel === 'SavedManual' || autoNetworkStatus?.effectiveChannel === 'ManualProxy'
                            ? '已填代理'
                            : autoNetworkStatus?.effectiveChannel === 'Direct'
                              ? '直连'
                              : '未检测'}
                />
                <Typography variant="caption" color="text.secondary">
                  {autoNetworkError || autoNetworkStatus?.summary || '打开页面后自动探测外网通道，也可点击右侧立即重新检测。'}
                </Typography>
              </Stack>
              <Button
                size="small"
                variant="outlined"
                startIcon={<RefreshRoundedIcon/>}
                disabled={autoNetworkBusy}
                onClick={() => void runAutoNetworkDetect(true)}
                sx={{ whiteSpace: 'nowrap', flexShrink: 0 }}
              >
                {autoNetworkBusy ? '检测中…' : '检测代理网络'}
              </Button>
            </Stack>
            {autoNetworkStatus && autoNetworkStatus.steps.length > 0 && (
              <Stack direction="row" spacing={0.75} useFlexGap sx={{ flexWrap: 'wrap' }}>
                {autoNetworkStatus.steps.map(step => (
                  <Tooltip key={step.step} title={step.detail}>
                    <Chip
                      size="small"
                      variant={step.status === 'selected' ? 'filled' : 'outlined'}
                      color={step.status === 'selected' ? 'success' : step.status === 'failed' ? 'warning' : 'default'}
                      label={`${step.label}：${step.status === 'selected' ? (step.proxyUrl ? `已用 ${step.proxyUrl.replace(/^https?:\/\//, '')}` : '已采用') : step.status === 'failed' ? '不可达' : '跳过'}`}
                    />
                  </Tooltip>
                ))}
              </Stack>
            )}
          </Stack>
        </Paper>
        {(() => {
          const bypassCount = (network.directBypassDomains ?? '')
            .split(/[,\n]+/)
            .map(item => item.trim())
            .filter(Boolean).length
          return (
            <Box>
              <ButtonBase
                onClick={() => setBypassDomainsOpen(open => !open)}
                sx={{
                  display: 'inline-flex',
                  alignItems: 'center',
                  gap: 0.5,
                  px: 0.5,
                  py: 0.25,
                  borderRadius: 1,
                  color: 'text.secondary',
                  '&:hover': { color: 'text.primary', bgcolor: 'action.hover' },
                }}
              >
                <ChevronRightRoundedIcon
                  sx={{
                    fontSize: 18,
                    transition: 'transform 150ms ease',
                    transform: bypassDomainsOpen ? 'rotate(90deg)' : 'rotate(0deg)',
                  }}
                />
                <Typography variant="caption" sx={{ fontWeight: 600 }}>
                  直连排除域名（可选）{bypassCount > 0 ? ` · 已填 ${bypassCount} 项` : ''}
                </Typography>
              </ButtonBase>
              <Collapse in={bypassDomainsOpen} unmountOnExit>
                <Box sx={{ mt: 1 }}>
                  <TextField
                    size="small"
                    fullWidth
                    label="直连排除域名（可选）"
                    placeholder="example.com, media.example.net"
                    value={network.directBypassDomains ?? ''}
                    onChange={event => setProviderNetwork({ ...network, directBypassDomains: event.target.value })}
                    helperText="逗号或换行分隔；命中域名始终直连，不走本页代理。"
                  />
                </Box>
              </Collapse>
            </Box>
          )
        })()}
      </Stack>
    </SurfaceSection>
    </Box>
    {diagnosticsError && <Alert severity="warning">{diagnosticsError}</Alert>}
    <Box data-guide-target="settings-plugins-ffmpeg">
    <SurfaceSection
      title="FFmpeg 截图工具"
      titleExtra={<HelpTip heading={(capabilities.isWeb || capabilities.isRemoteServer) ? 'NAS 内置 FFmpeg 说明' : 'Windows FFmpeg 安装指引'} title={(capabilities.isWeb || capabilities.isRemoteServer)
        ? 'Docker / NAS Server 镜像默认内置 FFmpeg。如检测异常，请点击「重新检测」或在 NAS 上检查容器状态。'
        : '1. 点击「一键下载并配置 FFmpeg」自动安装，或前往官方构建站下载 ffmpeg-release-essentials.zip 解压得到 ffmpeg.exe 与 ffprobe.exe；\n2. 将两个文件放入 plugins\\ffmpeg 目录，或点击「设置」手动选择 ffmpeg.exe；\n3. 点击「重新检测」并开启右上角开关即可使用截图与 GIF 功能；若未检测到，不影响扫描、播放与同步。'} />}
      description="负责视频截图、缩略图、预览图、GIF 与视频信息读取。"
    >
      <Stack spacing={1.5}>
        <PluginRow
          showSettingsButton={false}
          title={(capabilities.isWeb || capabilities.isRemoteServer) ? '容器内置 FFmpeg' : '本机 FFmpeg'}
          description={!ffmpegLoaded && !ffmpegError ? '正在检测 FFmpeg…' : ffmpeg?.found ? `${ffmpeg.message}（来源：${ffmpeg.source}）` : (!capabilities.isWeb && !capabilities.isRemoteServer ? `插件目录：${ffmpeg?.pluginDirectory || 'plugins\\ffmpeg'}` : 'Docker / NAS 内置 FFmpeg')}
          status={!ffmpegLoaded && !ffmpegError ? '检测中…' : (ffmpeg?.found ? '已检测到' : (ffmpegSettings?.enabled ? '未检测到' : '未检测到（默认关闭）'))}
          tone={!ffmpegLoaded && !ffmpegError ? 'info' : (ffmpeg?.found ? 'success' : 'warning')}
          enabled={ffmpegSettings?.enabled ?? false}
          onEnabledChange={toggleFfmpeg}
          expanded={false}
          onToggle={() => undefined}
          actions={<>
            <Button size="small" variant="outlined" startIcon={<RefreshRoundedIcon/>} onClick={() => { void refreshFfmpeg(); void bridge.ffmpegSettings().then(setFfmpegSettings).catch((reason: Error) => setNotice(reason.message)) }}>重新检测</Button>
            <Button size="small" variant="outlined" onClick={openFfmpegSettings}>设置</Button>
          </>}
        >
          <></>
        </PluginRow>
        {(ffmpegLoaded || Boolean(ffmpegError)) && !ffmpeg?.found && (
          <Alert severity={ffmpegSettings?.enabled ? 'warning' : 'info'}>
            {ffmpegError || ffmpeg?.message || '未检测到 FFmpeg。视频自动截图、缩略图和预览图功能已默认关闭（不影响媒体库扫描、播放与同步）。'}
          </Alert>
        )}
        <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', alignItems: 'center', justifyContent: 'flex-end' }}>
          {ffmpeg?.version && <Chip size="small" label={ffmpeg.version}/>}
          {ffmpeg?.probeVersion && <Chip size="small" label={ffmpeg.probeVersion}/>}
          {capabilities.canInstallLocalFfmpeg && (
            <Button
              size="small"
              variant={ffmpeg?.found ? 'outlined' : 'contained'}
              startIcon={<CloudDownloadRoundedIcon/>}
              disabled={ffmpegInstallBusy}
              onClick={() => void installLocalFfmpeg()}
            >
              {ffmpegInstallBusy ? '正在下载并配置…' : (ffmpeg?.found ? '重新一键下载 FFmpeg' : '一键下载并配置 FFmpeg')}
            </Button>
          )}
          {capabilities.canOpenLocalFolder && (
            <Button size="small" variant="outlined" startIcon={<FolderRoundedIcon/>} onClick={() => {
              const directory = ffmpeg?.pluginDirectory
              if (!directory) return
              desktopPlatform.openDirectory(directory).then(setNotice).catch((reason: Error) => setNotice(reason.message))
            }}>打开插件目录</Button>
          )}
          {!capabilities.isWeb && !capabilities.isRemoteServer && (
            <Button size="small" variant="outlined" startIcon={<CloudDownloadRoundedIcon/>} onClick={() => openExternalLink('https://www.gyan.dev/ffmpeg/builds/')}>手动下载主页</Button>
          )}
        </Stack>
        {ffmpegInstallBusy && (
          <Stack spacing={0.5}>
            <LinearProgress/>
            <Typography variant="caption" color="text.secondary">
              正在从官网下载 ffmpeg-release-essentials.zip 并自动提取 ffmpeg.exe 与 ffprobe.exe，请耐心等待…
            </Typography>
          </Stack>
        )}
      </Stack>
    </SurfaceSection>
    </Box>
    <ExtensionPairingCard setNotice={setNotice} />
    <FfmpegSettingsDialog open={ffmpegSettingsOpen} value={ffmpegSettings} detection={personDetection}
      onChange={setFfmpegSettings} onClose={() => setFfmpegSettingsOpen(false)} onSave={() => void saveFfmpegSettings()}/>
  </Stack>
}

function PluginRow({ title, description, status, tone, versionBadge, enabled, onEnabledChange, expanded, onToggle, onSave, actions, children, showSettingsButton = true }: { title: string; description: string; status: string; tone: 'success' | 'info' | 'neutral' | 'warning' | 'error'; versionBadge?: ReactNode; enabled?: boolean; onEnabledChange?: (enabled: boolean) => void; expanded: boolean; onToggle: () => void; onSave?: () => Promise<boolean>; actions?: ReactNode; children: ReactNode; showSettingsButton?: boolean }) {
  return <Paper variant="outlined" sx={{ borderRadius: 2, overflow: 'hidden' }}>
    <Box sx={{ px: { xs: 1.5, md: 2 }, py: 1.25 }}>
      <Stack direction={{ xs: 'column', md: 'row' }} spacing={1.5} sx={{ alignItems: { md: 'center' }, justifyContent: 'space-between' }}>
        <Box sx={{ minWidth: 0, flex: 1 }}><Typography sx={{ fontWeight: 850 }}>{title}</Typography><Typography variant="body2" color="text.secondary">{description}</Typography></Box>
        <Stack direction="row" spacing={1} useFlexGap sx={{ alignItems: 'center', flexWrap: 'wrap', justifyContent: { xs: 'flex-start', md: 'flex-end' } }}>
          {versionBadge}
          <StatusBadge tone={tone} label={status}/>
          {onEnabledChange && <SettingSwitch size="small" checked={Boolean(enabled)} onChange={event => onEnabledChange(event.target.checked)}/>}
          {actions}
          {showSettingsButton && <Button size="small" variant="outlined" onClick={onToggle}>设置</Button>}
        </Stack>
      </Stack>
    </Box>
    {showSettingsButton && <Dialog open={expanded} onClose={onToggle} fullWidth maxWidth={false} sx={{ '& .MuiDialog-container': { alignItems: 'center', justifyContent: { xs: 'center', md: 'flex-start' } }, '& .MuiDialog-paper': { ml: { xs: 1.5, md: 'calc(220px + 24px)', lg: 'calc(220px + 24px + 230px + 16px)' }, mr: { xs: 1.5, md: 3 }, width: { xs: 'calc(100vw - 24px)', md: 'min(900px, calc(100vw - 220px - 48px))', lg: 'min(900px, calc(100vw - 220px - 230px - 24px - 16px - 48px))' }, maxWidth: 'none' } }}>
      <DialogTitle>{title} 设置</DialogTitle>
      <DialogContent dividers><Stack spacing={1.5}>{children}</Stack></DialogContent>
      <DialogActions sx={{ flexWrap: 'wrap', gap: 1 }}><Button onClick={onToggle}>关闭</Button>{onSave && <Button variant="contained" onClick={async () => { const saved = await onSave(); if (saved) onToggle() }}>保存插件设置</Button>}</DialogActions>
    </Dialog>}
  </Paper>
}

function MirrorField({ label, value, onChange }: { label: string; value?: string[]; onChange: (value: string[]) => void }) {
  const joined = (value ?? []).join(', ')
  const [text, setText] = useState(joined)
  const focusedRef = useRef(false)
  useEffect(() => {
    if (!focusedRef.current) setText(joined)
  }, [joined])
  const parse = (raw: string) => raw.split(/[,，\n]/).map(item => item.trim()).filter(Boolean)
  return <TextField
    size="small"
    label={label}
    placeholder="https://example.com/, https://example2.com/"
    value={text}
    onFocus={() => { focusedRef.current = true }}
    onChange={event => {
      const next = event.target.value
      setText(next)
      onChange(parse(next))
    }}
    onBlur={() => {
      focusedRef.current = false
      const parsed = parse(text)
      setText(parsed.join(', '))
      onChange(parsed)
    }}
    helperText="多个地址用英文或中文逗号分隔"
  />
}

function FfmpegSettingsDialog({ open, value, detection, onChange, onClose, onSave }: {
  open: boolean
  value?: FfmpegPluginSettings
  detection?: PersonDetectionStatus
  onChange: (value: FfmpegPluginSettings) => void
  onClose: () => void
  onSave: () => void
}) {
  const capabilities = clientCapabilities()
  const set = <K extends keyof FfmpegPluginSettings>(key: K, next: FfmpegPluginSettings[K]) => value && onChange({ ...value, [key]: next })
  const chooseExecutable = async () => {
    const selected = await selectFile('executable', '.exe')
    if (selected?.path) set('executablePath', selected.path)
  }
  return <Dialog open={open} onClose={onClose} fullWidth maxWidth="md">
    <DialogTitle>FFmpeg 插件设置</DialogTitle>
    <DialogContent dividers>
      {!value ? <Typography color="text.secondary">正在加载...</Typography> : <Stack spacing={2}>
        {(capabilities.isWeb || capabilities.isRemoteServer)
          ? <Typography variant="body2" color="text.secondary">FFmpeg 由 Server 容器自动检测和管理，Web/远程模式不暴露服务器内部路径。</Typography>
          : <Stack spacing={1}><TextField label="FFmpeg" value={pathBaseName(value.executablePath, '自动检测')} slotProps={{ input: { readOnly: true } }} helperText="默认自动检测；只有需要覆盖时才指定 FFmpeg.exe。"/><Stack direction="row" spacing={1}><Button variant="outlined" onClick={() => void chooseExecutable()}>选择 FFmpeg.exe</Button><Button variant="text" onClick={() => set('executablePath', '')}>恢复自动检测</Button></Stack></Stack>}
        <Divider/><Typography variant="subtitle2">动图（GIF 截图）格式</Typography>
        <TextField
          select
          size="small"
          label="动图输出格式"
          value={value.animatedImageFormat === 'webp' ? 'webp' : 'gif'}
          onChange={event => set('animatedImageFormat', event.target.value === 'webp' ? 'webp' : 'gif')}
          helperText="默认普通 GIF（.gif）；动态 WebP（.webp）为真彩色且体积通常小一半以上，主流系统与浏览器通用。"
        >
          <MenuItem value="gif">普通 GIF（.gif · 传统通用，默认）</MenuItem>
          <MenuItem value="webp">动态 WebP（.webp · 高清小体积，推荐）</MenuItem>
        </TextField>
        <Divider/><Typography variant="subtitle2">截图</Typography>
        <TextField type="number" label="截图任务并行数量" value={value.parallelCount} onChange={event => set('parallelCount', Number(event.target.value))} slotProps={{ htmlInput: { min: 1, max: 5, step: 1 } }} helperText="默认 1，范围 1–5；FFmpeg 自动管理单个任务的线程。"/>
        <FormControlLabel control={<SettingSwitch checked={value.autoScreenshotAfterLocalImport} onChange={event => set('autoScreenshotAfterLocalImport', event.target.checked)}/>} label="导入媒体库后自动生成截图"/>
        <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: -1.25, ml: 0.5 }}>
          覆盖全部媒体库（含标准库）；大批量导入时自动排在扫描与元数据同步之后执行，不覆盖正式海报。
        </Typography>
        <FormControlLabel control={<SettingSwitch checked={value.skipWhenScreenshotsExist} onChange={event => set('skipWhenScreenshotsExist', event.target.checked)}/>} label="已有截图时跳过"/>
        <Box sx={{ display: 'grid', gridTemplateColumns: { xs: '1fr', sm: 'repeat(2,minmax(0,1fr))' }, gap: 1.5 }}>
          <TextField type="number" label="候选截图数量" value={value.candidateCount} onChange={event => set('candidateCount', Number(event.target.value) || 10)} slotProps={{ htmlInput: { min: 10, max: 100, step: 1 } }} helperText="默认 30 张，支持 10-100。"/>
          <TextField type="number" label="保留最佳截图数量" value={value.retainedCount} onChange={event => set('retainedCount', Number(event.target.value) || 1)} slotProps={{ htmlInput: { min: 1, max: 30, step: 1 } }} helperText="默认 12 张，保存到详情页截图。"/>
        </Box>
        <Box sx={{ display: 'grid', gridTemplateColumns: { xs: '1fr', sm: '1fr 140px 1fr 140px' }, gap: 1.5 }}>
          <TextField type="number" label="跳过开头" value={value.skipStartValue} onChange={event => set('skipStartValue', Number(event.target.value))}/>
          <TextField select label="单位" value={value.skipStartUnit} onChange={event => set('skipStartUnit', event.target.value as 'Percent' | 'Minutes')}><MenuItem value="Percent">百分比</MenuItem><MenuItem value="Minutes">分钟</MenuItem></TextField>
          <TextField type="number" label="跳过结尾" value={value.skipEndValue} onChange={event => set('skipEndValue', Number(event.target.value))}/>
          <TextField select label="单位" value={value.skipEndUnit} onChange={event => set('skipEndUnit', event.target.value as 'Percent' | 'Minutes')}><MenuItem value="Percent">百分比</MenuItem><MenuItem value="Minutes">分钟</MenuItem></TextField>
        </Box>
        <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap' }}>
          <FormControlLabel control={<SettingSwitch checked={value.filterBlackFrames} onChange={event => set('filterBlackFrames', event.target.checked)}/>} label="过滤黑屏"/>
          <FormControlLabel control={<SettingSwitch checked={value.filterDarkFrames} onChange={event => set('filterDarkFrames', event.target.checked)}/>} label="过滤过暗"/>
          <FormControlLabel control={<SettingSwitch checked={value.filterBlurredFrames} onChange={event => set('filterBlurredFrames', event.target.checked)}/>} label="过滤模糊"/>
          <FormControlLabel control={<SettingSwitch checked={value.filterDuplicateFrames} onChange={event => set('filterDuplicateFrames', event.target.checked)}/>} label="过滤重复截图"/>
          <FormControlLabel control={<SettingSwitch checked={value.filterNoPerson} onChange={event => set('filterNoPerson', event.target.checked)}/>} label="过滤无人场景"/>
        </Stack>
        <Alert severity={detection?.available ? 'success' : 'warning'}>{detection?.available ? '人物检测可用，检测完全在本机执行。' : detection?.unavailableReason || '人物检测不可用，将自动降级为基础画质过滤。'}</Alert>
      </Stack>}
    </DialogContent>
    <DialogActions><Button onClick={onClose}>取消</Button><Button variant="contained" disabled={!value} onClick={onSave}>保存插件设置</Button></DialogActions>
  </Dialog>
}


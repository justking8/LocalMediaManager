import CloudDownloadRoundedIcon from '@mui/icons-material/CloudDownloadRounded'
import FeedbackOutlinedIcon from '@mui/icons-material/FeedbackOutlined'
import FolderRoundedIcon from '@mui/icons-material/FolderRounded'
import RefreshRoundedIcon from '@mui/icons-material/RefreshRounded'
import { Box, Button, Card, CardContent, CircularProgress, Paper, Stack, Typography } from '@mui/material'
import { useCallback, useEffect, useState } from 'react'
import { buildInfo } from '@/buildInfo'
import { appConfirm } from '@/components/AppConfirmDialog'
import { HelpTip } from '@/components/HelpTip'
import { SurfaceSection } from '@/components/ProductComponents'
import { SettingRow, SettingSwitch } from '@/components/settings/SettingsPrimitives'
import { StatusBadge } from '@/components/workspace/StatusBadges'
import { bridge } from '@/services/bridge'
import { clientCapabilities } from '@/services/clientPlatform'
import { desktopPlatform } from '@/services/desktopPlatform'
import { getFrontendErrorSnapshot } from '@/services/frontendErrorBuffer'
import { flushPerformanceEvents } from '@/services/performanceDiagnostics'
import { classifyNoticeSeverity } from '@/services/noticeSeverity'
import { showToast } from '@/services/toast'
import { openFeedbackPage } from '@/services/updateCheck'
import { formatBytes } from '@/utils/format'
import type { DiagnosticCheck, RuntimeLogStatus, SystemDiagnostic } from '@/types/settings'

export function RuntimeLogsSection({ fnosManaged }: { fnosManaged?: boolean }) {
  const [status, setStatus] = useState<RuntimeLogStatus>()
  const [hideMediaFileNames, setHideMediaFileNames] = useState(true)
  const [busy, setBusy] = useState(false)
  const [exporting, setExporting] = useState(false)
  const setMessage = useCallback((msg: string) => {
    if (!msg) return
    showToast({
      message: msg,
      severity: classifyNoticeSeverity(msg, 'info'),
    })
  }, [])
  const refresh = useCallback(() => bridge.runtimeLogStatus().then(setStatus).catch(reason => setMessage((reason as Error).message)), [setMessage])
  useEffect(() => { void refresh() }, [refresh])

  const exportBundle = async () => {
    if (exporting) return
    setExporting(true)
    try {
      await flushPerformanceEvents().catch(() => undefined)
      const [desktopSnapshot, frontendErrors] = await Promise.all([
        desktopPlatform.collectDesktopLogSnapshot(),
        Promise.resolve(getFrontendErrorSnapshot()),
      ])
      await bridge.exportRuntimeLogBundle({
        hideMediaFileNames,
        frontendErrors,
        desktopSnapshot,
      })
      setMessage('日志包已导出（已自动脱敏，不含数据库、凭据与原始媒体文件）。')
      await refresh()
    } catch (reason) {
      setMessage((reason as Error).message)
    } finally {
      setExporting(false)
    }
  }

  const cleanupLogs = async () => {
    const confirmed = await appConfirm({
      title: '清理日志',
      message: '将清空当前运行日志、历史滚动日志、旧排障追踪与临时导出压缩包，不会影响数据库、配置或媒体文件。确定继续吗？',
      confirmText: '确认清理',
      tone: 'warning',
    })
    if (!confirmed) return
    setBusy(true)
    try {
      const result = await bridge.cleanupRuntimeLogs()
      setMessage(`已清理 ${result.deletedFiles} 个日志文件与 ${result.deletedDiagnosticSessions} 个排障会话（释放 ${formatBytes(result.freedBytes, { empty: '0 B', decimals: 1 })}）。`)
      await refresh()
    } catch (reason) {
      setMessage((reason as Error).message)
    } finally {
      setBusy(false)
    }
  }

  const openDir = async () => {
    setBusy(true)
    try {
      await bridge.openRuntimeLogDirectory()
      setMessage('已打开日志目录。')
    } catch (reason) {
      setMessage((reason as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return <SurfaceSection
    title="运行日志"
    titleExtra={<HelpTip heading="日志包范围与隐私脱敏" title={'一键导出日志包包含完整排障诊断信息：系统与代理/AI 脱敏摘要、后端运行日志、4xx/慢请求摘要、桌面端部署日志、Docker 刮削器状态与最近 150 行日志、网盘/远程故障日志、最近 30 条失败任务日志与前端超时/异常缓冲。\n绝不打包数据库、原始影片或图片，并自动剔除密码、Token、Cookie、API Key、代理账密与签名直链参数。'} />}
    description="滚动日志（≤20 MB），排障可一键导出脱敏日志包。"
  >
    <Stack spacing={1.75}>
      <Box sx={{ display: 'grid', gridTemplateColumns: { xs: '1fr', sm: 'repeat(2, minmax(0, 1fr))' }, gap: 1 }}>
        <DiagnosticValue label="日志记录模式" value="常开详细日志（滚动限容）"/>
        <DiagnosticValue label="当前日志体积" value={formatBytes(status?.totalBytes, { empty: '0 B', decimals: 1 })}/>
      </Box>

      {status?.logDirectory && (
        <Typography variant="caption" color="text.secondary" sx={{ overflowWrap: 'anywhere' }}>
          日志目录：{status.logDirectory}
        </Typography>
      )}

      <SettingRow
        label="导出时隐藏媒体文件名"
        description="默认开启，导出时隐藏媒体路径与文件名。"
        control={<SettingSwitch checked={hideMediaFileNames} onChange={event => setHideMediaFileNames(event.target.checked)}/>}
      />

      <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', justifyContent: 'flex-end' }}>
        {clientCapabilities().canOpenLocalFolder && (
          <Button variant="outlined" startIcon={<FolderRoundedIcon/>} disabled={busy || exporting} onClick={() => void openDir()}>
            打开日志目录
          </Button>
        )}
        <Button color="warning" variant="outlined" disabled={busy || exporting} onClick={() => void cleanupLogs()}>
          清理日志
        </Button>
        <Button variant="outlined" startIcon={<FeedbackOutlinedIcon/>} onClick={() => openFeedbackPage({ template: 'bug_report.yml', version: buildInfo.version, fnosManaged })}>
          去 GitHub 反馈问题
        </Button>
        <Button variant="contained" startIcon={exporting ? <CircularProgress size={16} color="inherit"/> : <CloudDownloadRoundedIcon/>} disabled={exporting} onClick={() => void exportBundle()}>
          {exporting ? '正在打包日志…' : '一键导出日志包'}
        </Button>
      </Stack>
    </Stack>
  </SurfaceSection>
}

function DiagnosticValue({ label, value }: { label: string; value: string }) {
  return <Paper variant="outlined" sx={{ p: 1.25, borderRadius: 1.5 }}><Typography variant="caption" color="text.secondary">{label}</Typography><Typography sx={{ fontWeight: 800, overflowWrap: 'anywhere' }}>{value}</Typography></Paper>
}

export function LogsSection({ diagnostics, runDiagnostics }: {
  diagnostics?: SystemDiagnostic
  runDiagnostics: () => void
}) {
  return <SurfaceSection
    title="基础诊断"
    titleExtra={<HelpTip heading="隐私与清理说明" title="诊断检查不会导出或暴露影片列表、原始图片、Cookie、Token 或完整个人路径；历史日志由「自动化任务 → 自动清理」按 30 天周期自动维护。" />}
    description="检查数据库、存储路径与核心服务运行状态。"
    action={<Button startIcon={<RefreshRoundedIcon/>} size="small" variant="outlined" onClick={runDiagnostics}>执行基础诊断</Button>}
  >
    {diagnostics?.checks.length
      ? <Stack spacing={1}>{diagnostics.checks.map(check => <DiagnosticRow key={check.key} check={check}/>)}</Stack>
      : <Typography variant="body2" color="text.secondary">点击右上角「执行基础诊断」以检查数据库、路径与服务状态。</Typography>}
  </SurfaceSection>
}
function DiagnosticRow({ check }: { check: DiagnosticCheck }) {
  return <Card variant="outlined"><CardContent sx={{ py: 1, '&:last-child': { pb: 1 } }}><Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}><StatusBadge tone={check.status === 'success' ? 'success' : check.status === 'error' ? 'error' : 'warning'} label={check.label}/><Typography variant="body2" color="text.secondary" sx={{ overflowWrap: 'anywhere' }}>{check.detail}</Typography></Stack></CardContent></Card>
}

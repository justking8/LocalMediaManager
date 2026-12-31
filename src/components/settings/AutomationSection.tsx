import RefreshRoundedIcon from '@mui/icons-material/RefreshRounded'
import { Alert, Box, Button, Dialog, DialogActions, DialogContent, DialogTitle, MenuItem, Paper, Stack, Table, TableBody, TableCell, TableContainer, TableHead, TableRow, TextField, Typography } from '@mui/material'
import { useCallback, useEffect, useMemo, useState } from 'react'
import { useNavigate } from 'react-router'
import { appConfirm } from '@/components/AppConfirmDialog'
import { HelpTip } from '@/components/HelpTip'
import { SettingSwitch, stable } from '@/components/settings/SettingsPrimitives'
import { StatusBadge } from '@/components/workspace/StatusBadges'
import { useMobileLayout } from '@/hooks/useMobileLayout'
import { bridge } from '@/services/bridge'
import { classifyNoticeSeverity } from '@/services/noticeSeverity'
import { showToast } from '@/services/toast'
import type { AutomationPlanRun } from '@/types/settings'

type AutomationDraft = { name: string; description: string; kind: 'interval' | 'daily' | 'weekly' | 'manual'; intervalHours: string; runAt: string; day: string; enabled: boolean }
const automationDays = [{ value: 1, label: '周一' }, { value: 2, label: '周二' }, { value: 4, label: '周三' }, { value: 8, label: '周四' }, { value: 16, label: '周五' }, { value: 32, label: '周六' }, { value: 64, label: '周日' }]
const automationKindLabel = (kind: string) => ({ interval: '每隔 N 小时', daily: '每天', weekly: '每周', manual: '手动' }[kind] || '手动')
const automationScheduleLabel = (schedule: { scheduleKind: string; intervalMinutes?: number | null; runAt?: string | null; daysOfWeekMask: number }) => {
  if (schedule.scheduleKind === 'interval') {
    const minutes = schedule.intervalMinutes || 0
    return minutes >= 60 && minutes % 60 === 0 ? `每 ${minutes / 60} 小时` : `每 ${minutes} 分钟`
  }
  if (schedule.scheduleKind === 'weekly') {
    const day = automationDays.find(item => item.value === (schedule.daysOfWeekMask & 127))
    return `${day?.label || '每周'} ${schedule.runAt || '未设置'}`
  }
  return schedule.scheduleKind === 'daily' ? `${schedule.runAt || '未设置'}` : '手动'
}
function formatCompactNextRun(value?: string | null) {
  if (!value) return '未安排'
  const d = new Date(value)
  if (!Number.isFinite(d.getTime())) return '未安排'
  const pad2 = (n: number) => String(n).padStart(2, '0')
  const offsetMatch = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})(?::\d{2}(?:\.\d+)?)?(Z|[+-]\d{2}:\d{2})$/i.exec(value.trim())
  if (offsetMatch) {
    const [, yyyy, mm, dd, hh, mi, offsetToken] = offsetMatch
    let serverOffsetMinutes = 0
    let offsetLabel = 'UTC'
    if (offsetToken.toUpperCase() !== 'Z') {
      const sign = offsetToken.startsWith('-') ? -1 : 1
      const [oh, om] = offsetToken.slice(1).split(':').map(Number)
      serverOffsetMinutes = sign * ((oh || 0) * 60 + (om || 0))
      const absH = Math.trunc(Math.abs(serverOffsetMinutes) / 60)
      const absM = Math.abs(serverOffsetMinutes) % 60
      offsetLabel = `UTC${sign >= 0 ? '+' : '-'}${absH}${absM > 0 ? `:${pad2(absM)}` : ''}`
    }
    const browserOffsetMinutes = -d.getTimezoneOffset()
    const baseText = `${yyyy}/${mm}/${dd} ${hh}:${mi}`
    return serverOffsetMinutes === browserOffsetMinutes ? baseText : `${baseText}（设备 ${offsetLabel}）`
  }
  return `${d.getFullYear()}/${pad2(d.getMonth() + 1)}/${pad2(d.getDate())} ${pad2(d.getHours())}:${pad2(d.getMinutes())}`
}
const automationStatusLabel = (status?: string | null) => ({ Completed: '本周期完成', CompletedWithWarnings: '完成（有提示）', Success: '本周期完成', Running: '正在执行', Preparing: '准备中', Failed: '执行失败', Blocked: '已阻塞', Cancelled: '已取消', Skipped: '已跳过', Pending: '等待执行', Paused: '已暂停' }[status || ''] || '尚未执行')
const automationRunStatusLabel = (status?: string | null) => ({ Completed: '完成', CompletedWithWarnings: '完成（有提示）', Success: '完成', Running: '正在执行', Preparing: '准备中', Failed: '失败', Blocked: '已阻塞', Cancelled: '已取消', Skipped: '已跳过', Pending: '等待执行', Paused: '已暂停' }[status || ''] || (status || '未知'))
const automationRunStatusTone = (status?: string | null): 'success' | 'warning' | 'error' | 'info' | 'neutral' => {
  if (status === 'Completed' || status === 'Success') return 'success'
  if (status === 'CompletedWithWarnings' || status === 'Skipped' || status === 'Paused') return 'warning'
  if (status === 'Failed' || status === 'Blocked') return 'error'
  if (status === 'Running' || status === 'Preparing' || status === 'Pending') return 'info'
  return 'neutral'
}
function formatRunDuration(startedAt?: string | null, finishedAt?: string | null) {
  if (!startedAt) return '—'
  if (!finishedAt) return '执行中'
  const ms = new Date(finishedAt).getTime() - new Date(startedAt).getTime()
  if (!Number.isFinite(ms) || ms < 0) return '—'
  if (ms < 1000) return '< 1 秒'
  const totalSec = Math.round(ms / 1000)
  if (totalSec < 60) return `${totalSec} 秒`
  const min = Math.floor(totalSec / 60)
  const sec = totalSec % 60
  return sec > 0 ? `${min} 分 ${sec} 秒` : `${min} 分钟`
}
const automationRunLabel = (run: { scheduleId: number; scheduleKey: string }, plans: Awaited<ReturnType<typeof bridge.automationPlans>>) => {
  for (const plan of plans) {
    const schedule = plan.schedules.find(item => item.id === run.scheduleId)
    if (schedule) return plan.schedules.length > 1 ? `${plan.name} · ${schedule.name}` : plan.name
  }
  return ({ incremental: '增量执行', full: '全量执行', default: '自动化计划' }[run.scheduleKey] || run.scheduleKey || '自动化计划')
}

export function AutomationSection() {
  const navigate = useNavigate()
  const { isMobile } = useMobileLayout()
  const [allPlans, setAllPlans] = useState<Awaited<ReturnType<typeof bridge.automationPlans>>>([])
  const plans = useMemo(() => allPlans.filter(plan => plan.planKey !== 'database_backup'), [allPlans])
  const [tab, setTab] = useState<'builtIn' | 'runs'>('builtIn')
  const [busyKeys, setBusyKeys] = useState<string[]>([])
  const [editing, setEditing] = useState<{ planId: number; scheduleId: number } | null>(null)
  const [draft, setDraft] = useState<AutomationDraft>({ name: '', description: '', kind: 'manual', intervalHours: '1', runAt: '', day: '1', enabled: false })
  const [draftBaseline, setDraftBaseline] = useState('')
  const [runs, setRuns] = useState<AutomationPlanRun[]>([])
  const [runPlanFilter, setRunPlanFilter] = useState('all')
  const [runStatusFilter, setRunStatusFilter] = useState('all')
  const [runPage, setRunPage] = useState(0)
  const [runsLoading, setRunsLoading] = useState(false)
  const [cleanupItems, setCleanupItems] = useState<Awaited<ReturnType<typeof bridge.automationCleanupItems>>>([])
  const [cleanupLoadError, setCleanupLoadError] = useState('')
  const setMessage = useCallback((msg: string) => {
    if (!msg || msg === '保存中…' || msg === '正在触发执行…') return
    showToast({
      message: msg,
      severity: classifyNoticeSeverity(msg, 'info'),
    })
  }, [])
  const load = useCallback(async () => { const nextPlans = await bridge.automationPlans(); setAllPlans(nextPlans) }, [])
  const loadRuns = useCallback(async () => {
    setRunsLoading(true)
    try { setRuns(await bridge.automationAllRuns()) }
    catch (reason) { setMessage((reason as Error).message) }
    finally { setRunsLoading(false) }
  }, [])
  useEffect(() => { void load().catch(reason => setMessage((reason as Error).message)) }, [load])
  useEffect(() => { if (tab === 'runs') void loadRuns() }, [tab, loadRuns])
  const setBusy = (key: string, value: boolean) => setBusyKeys(current => value ? [...new Set([...current, key])] : current.filter(item => item !== key))
  const toggle = async (id: number, enabled: boolean) => {
    const key = `plan-${id}`
    if (busyKeys.includes(key)) return
    setBusy(key, true); setMessage('保存中…')
    try {
      await bridge.automationPlanEnabled(id, enabled)
      const target = plans.find(plan => plan.id === id)
      if (target) {
        for (const schedule of target.schedules) {
          if (schedule.isEnabled !== enabled) await bridge.automationSchedule(schedule.id, { isEnabled: enabled, scheduleKind: schedule.scheduleKind as 'interval' | 'daily' | 'weekly' | 'manual', intervalMinutes: schedule.intervalMinutes, runAt: schedule.runAt, daysOfWeekMask: schedule.daysOfWeekMask })
        }
      }
      await load(); setMessage('自动化设置已保存')
    }
    catch (reason) { await load().catch(() => undefined); setMessage(`保存失败：${(reason as Error).message}`) }
    finally { setBusy(key, false) }
  }
  const toggleBuiltInSchedule = async (plan: (typeof plans)[number], schedule: (typeof plans)[number]['schedules'][number], enabled: boolean) => {
    if (plan.schedules.length === 1) return toggle(plan.id, enabled)
    const key = `schedule-${schedule.id}`
    if (busyKeys.includes(key)) return
    setBusy(key, true); setMessage('保存中…')
    try {
      await bridge.automationSchedule(schedule.id, { isEnabled: enabled, scheduleKind: schedule.scheduleKind as 'interval' | 'daily' | 'weekly' | 'manual', intervalMinutes: schedule.intervalMinutes, runAt: schedule.runAt, daysOfWeekMask: schedule.daysOfWeekMask })
      if (enabled && !plan.isEnabled) await bridge.automationPlanEnabled(plan.id, true)
      if (!enabled && plan.isEnabled && plan.schedules.every(item => item.id === schedule.id ? !enabled : !item.isEnabled)) await bridge.automationPlanEnabled(plan.id, false)
      await load(); setMessage('自动化设置已保存')
    } catch (reason) { await load().catch(() => undefined); setMessage(`保存失败：${(reason as Error).message}`) }
    finally { setBusy(key, false) }
  }
  const runNow = async (plan: (typeof plans)[number], schedule: (typeof plans)[number]['schedules'][number]) => {
    const key = `run-${schedule.id}`
    if (busyKeys.includes(key)) return
    setBusy(key, true); setMessage('正在触发执行…')
    try {
      const result = await bridge.runAutomationScheduleNow(plan.id, schedule.id)
      await load()
      if (tab === 'runs') await loadRuns()
      setMessage(result.message || '已触发立即执行')
    } catch (reason) {
      setMessage(`触发失败：${(reason as Error).message}`)
    } finally {
      setBusy(key, false)
    }
  }
  const openSchedule = (plan: (typeof plans)[number], schedule: (typeof plans)[number]['schedules'][number]) => {
    const nextDraft = { name: schedule.name, description: plan.description || '', kind: schedule.scheduleKind as AutomationDraft['kind'], intervalHours: String(Math.max(1, Math.round((schedule.intervalMinutes || 60) / 60))), runAt: schedule.runAt || '', day: String(automationDays.find(item => item.value === (schedule.daysOfWeekMask & 127))?.value || 1), enabled: plan.schedules.length === 1 ? (plan.isEnabled && schedule.isEnabled) : schedule.isEnabled }
    setEditing({ planId: plan.id, scheduleId: schedule.id }); setDraft(nextDraft); setDraftBaseline(stable(nextDraft))
    if (plan.planKey === 'cleanup') {
      setCleanupLoadError(''); setCleanupItems([])
      void bridge.automationCleanupItems().then(setCleanupItems).catch(reason => setCleanupLoadError((reason as Error).message))
    }
  }
  const save = async () => {
    if (!editing) return
    const interval = Math.max(1, Number(draft.intervalHours) || 0)
    if (draft.kind === 'interval' && !interval) return setMessage('请输入大于 0 的间隔小时数。')
    if (draft.kind !== 'interval' && draft.kind !== 'manual' && !/^([01]\d|2[0-3]):[0-5]\d$/.test(draft.runAt)) return setMessage('请输入有效的时间，格式为 HH:mm。')
    const scheduleValue = { isEnabled: draft.enabled, scheduleKind: draft.kind, intervalMinutes: draft.kind === 'interval' ? interval * 60 : null, runAt: draft.kind === 'daily' || draft.kind === 'weekly' ? draft.runAt : null, daysOfWeekMask: draft.kind === 'weekly' ? Number(draft.day) : 127 } as const
    const key = `schedule-${editing.scheduleId}`
    setBusy(key, true); setMessage('保存中…')
    try {
      await bridge.automationSchedule(editing.scheduleId, scheduleValue)
      const targetPlan = plans.find(plan => plan.id === editing.planId)
      if (targetPlan) {
        if (draft.enabled && !targetPlan.isEnabled) {
          await bridge.automationPlanEnabled(targetPlan.id, true)
        } else if (!draft.enabled && targetPlan.isEnabled
          && targetPlan.schedules.every(item => item.id === editing.scheduleId ? false : !item.isEnabled)) {
          await bridge.automationPlanEnabled(targetPlan.id, false)
        }
      }
      setEditing(null); await load(); setMessage('配置已保存')
    } catch (reason) { setMessage(`保存失败：${(reason as Error).message}`) }
    finally { setBusy(key, false) }
  }
  const closeEditor = () => {
    if (stable(draft) === draftBaseline) { setEditing(null); return }
    void appConfirm({ title: '放弃未保存修改', message: '配置尚未保存，确定放弃修改吗？', confirmText: '放弃修改', tone: 'warning' })
      .then((confirmed) => { if (confirmed) setEditing(null) })
  }
  const editingPlan = editing?.planId ? plans.find(plan => plan.id === editing.planId) : undefined
  const explanation = editingPlan?.planKey === 'health_check'
    ? (draft.name.includes('增量') ? '仅执行数据库关联、路径与任务状态轻量检查，扫描只记录问题，不自动修改任何数据。' : '执行完整只读健康检查并刷新快照，按媒体库类型区分检查口径，不自动修复或删除数据。')
    : editingPlan?.planKey === 'actor_profile_complete'
      ? '按批次补全缺失头像或基础资料的演员（优先使用 Amane / MetaTube 缓存头像），不会覆盖已手动编辑的字段。'
      : editingPlan?.planKey === 'actor_health_audit'
        ? '每天只读扫描高置信重复演员、异常串并/维基乱码、欧美跨库误关联、误入自定义与安全废卡，记录到任务中心并更新演员页角标，绝不自动修改或删除任何演员与影片。'
        : editingPlan?.planKey === 'smart_auto_tag'
        ? '扫描文件名后缀与同目录外挂字幕，自动补打字幕 / AI-破解 / 无码 / 有码标签；尊重人工纠错记忆且绝不自动打评分标签。'
        : editingPlan?.planKey === 'orphan_resource_scan'
          ? '定期只读扫描磁盘孤立资源并刷新统计，不会自动删除任何文件。'
          : editingPlan?.planKey === 'missing_screenshot_backfill'
            ? '为尚无截图的本地影片按批补抽最佳截图（自动跳过网盘与挂载库以防风控）；普通/文件夹库缺少封面时自动选择最佳截图为封面，标准库绝不覆盖已有海报/背景图。'
            : draft.name.includes('增量') ? '定期检查本地媒体库中新增或发生变化的文件（网盘与挂载库由各自的「定时全量扫」独立控制）；不会删除正式影片，也不会覆盖评分、收藏和标签。'
            : draft.name.includes('全库') ? '遍历本地媒体库并核对文件与数据库状态（网盘与挂载库由各自的「定时全量扫」独立控制）；不会自动删除原始影片或个人数据。'
            : draft.name.includes('元数据') ? '检查标准媒体库中资料缺失的影片并补充已有来源支持的内容；完整资料会跳过，不强制重同步、不覆盖人工修改、评分、收藏、标签或有效图片。'
            : draft.name.includes('清理') ? '按固定规则分批清理所有到期任务历史、超过 30 天的应用与运行历史日志、超过 24 小时的日志导出临时包、到期补全报告及过期临时目录；不会清理原始影片、正式图片、NFO、数据库文件、WAL 或个人数据。'
            : '配置该自动化计划的执行周期和时间。'
  const runEntries = useMemo(() => runs.map(item => ({
    run: item,
    label: automationRunLabel(item, allPlans),
  })), [runs, allPlans])
  const runPlanOptions = useMemo(() => Array.from(new Set(runEntries.map(item => item.label))).sort((a, b) => a.localeCompare(b, 'zh-Hans-CN')), [runEntries])
  const filteredRuns = useMemo(() => runEntries.filter(({ run: r, label }) => {
    if (runPlanFilter !== 'all' && label !== runPlanFilter) return false
    if (runStatusFilter === 'success') return r.status === 'Completed' || r.status === 'CompletedWithWarnings' || r.status === 'Success'
    if (runStatusFilter === 'failed') return r.status === 'Failed' || r.status === 'Blocked'
    return true
  }), [runEntries, runPlanFilter, runStatusFilter])
  const RUNS_PAGE_SIZE = 20
  const runTotalPages = Math.max(1, Math.ceil(filteredRuns.length / RUNS_PAGE_SIZE))
  const safeRunPage = Math.min(runPage, runTotalPages - 1)
  const visibleRuns = filteredRuns.slice(safeRunPage * RUNS_PAGE_SIZE, (safeRunPage + 1) * RUNS_PAGE_SIZE)
  const row = (plan: (typeof plans)[number]) => {
    const scheduleRows = plan.schedules.map(schedule => <TableRow key={schedule.id}>
      <TableCell sx={{ pl: plan.schedules.length > 1 ? 3 : 1.5, fontWeight: 700 }}>{plan.schedules.length > 1 ? `${plan.name} · ${schedule.name || (schedule.scheduleKey === 'incremental' ? '增量' : schedule.scheduleKey === 'full' ? '全量' : schedule.scheduleKey)}` : plan.name}</TableCell>
      <TableCell>{automationKindLabel(schedule.scheduleKind)}</TableCell><TableCell>{automationScheduleLabel(schedule)}</TableCell><TableCell>{automationStatusLabel(schedule.lastStatus)}</TableCell>
      <TableCell><SettingSwitch size="small" checked={plan.isEnabled && schedule.isEnabled} disabled={busyKeys.length > 0} onChange={(_, value) => void toggleBuiltInSchedule(plan, schedule, value)}/></TableCell>
      <TableCell sx={{ fontVariantNumeric: 'tabular-nums' }}>{plan.isEnabled && schedule.isEnabled ? formatCompactNextRun(schedule.nextRunAt) : '未安排'}</TableCell>
      <TableCell>
        <Stack direction="row" spacing={0.5} sx={{ flexWrap: 'nowrap' }}>
          <Button size="small" disabled={busyKeys.length > 0} onClick={() => void runNow(plan, schedule)} sx={{ minWidth: 'auto', px: 0.75, py: 0.25 }}>
            {busyKeys.includes(`run-${schedule.id}`) ? '触发中…' : '立即执行'}
          </Button>
          <Button size="small" disabled={busyKeys.length > 0} onClick={() => openSchedule(plan, schedule)} sx={{ minWidth: 'auto', px: 0.75, py: 0.25 }}>配置</Button>
        </Stack>
      </TableCell>
    </TableRow>)
    if (plan.schedules.length <= 1) return scheduleRows
    return [<TableRow key={`${plan.id}-parent`}><TableCell sx={{ pl: 1.5, fontWeight: 700 }}>{plan.name}</TableCell><TableCell colSpan={2}>包含 {plan.schedules.length} 个子调度</TableCell><TableCell>{automationStatusLabel(plan.schedules.find(schedule => schedule.lastStatus)?.lastStatus)}</TableCell><TableCell><SettingSwitch size="small" checked={plan.isEnabled} disabled={busyKeys.length > 0} onChange={(_, value) => void toggle(plan.id, value)}/></TableCell><TableCell>{plan.isEnabled ? '按子调度执行' : '未安排'}</TableCell><TableCell /></TableRow>, ...scheduleRows]
  }
  return <Stack spacing={1.5} sx={{ minWidth: 0 }}>
    <Stack direction="row" spacing={1} useFlexGap sx={{ alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' }}>
      <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap' }}><Button size={isMobile ? 'small' : 'medium'} variant={tab === 'builtIn' ? 'contained' : 'outlined'} onClick={() => setTab('builtIn')}>内置计划</Button><Button size={isMobile ? 'small' : 'medium'} variant={tab === 'runs' ? 'contained' : 'outlined'} onClick={() => setTab('runs')}>执行记录</Button></Stack>
      <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center' }}>
        <Button size="small" variant="text" onClick={() => navigate('/tasks')}>前往任务中心</Button>
        <HelpTip heading="自动化任务说明" title={'自动执行开关即时保存；周期与执行时间请在「配置」弹窗中修改。\n所有内置计划均不会删除原始影片，也不会覆盖个人评分、收藏与自定义标签。'}/>
      </Stack>
    </Stack>
    {tab === 'builtIn' && (
      <Typography variant="caption" color="text.secondary" sx={{ lineHeight: 1.5 }}>
        内置定时计划覆盖增量/全量扫描、演员健康体检与定期维护（数据库定时备份请在「数据与备份」单独配置）；打开开关即自动保存，也可点「立即执行」手动触发。
      </Typography>
    )}
    {tab === 'builtIn' && (isMobile ? <Stack spacing={1}>
      {plans.map(plan => <Paper key={plan.id} variant="outlined" sx={{ p: 1.25, borderRadius: 2 }}>
        <Stack spacing={1}>
          <Stack direction="row" spacing={1} sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
            <Typography variant="subtitle2" sx={{ fontWeight: 800, minWidth: 0 }}>{plan.name}</Typography>
            <SettingSwitch size="small" checked={plan.isEnabled} disabled={busyKeys.length > 0} onChange={(_, value) => void toggle(plan.id, value)}/>
          </Stack>
          {plan.schedules.map(schedule => <Paper key={schedule.id} variant="outlined" sx={{ p: 1, borderRadius: 1.5, bgcolor: 'action.hover' }}>
            <Stack spacing={0.5}>
              <Stack direction="row" spacing={1} sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
                <Typography variant="body2" sx={{ fontWeight: 700, minWidth: 0 }}>
                  {plan.schedules.length > 1 ? (schedule.name || (schedule.scheduleKey === 'incremental' ? '增量' : schedule.scheduleKey === 'full' ? '全量' : schedule.scheduleKey)) : automationKindLabel(schedule.scheduleKind)}
                </Typography>
                {plan.schedules.length > 1 && <SettingSwitch size="small" checked={plan.isEnabled && schedule.isEnabled} disabled={busyKeys.length > 0} onChange={(_, value) => void toggleBuiltInSchedule(plan, schedule, value)}/>}
              </Stack>
              <Typography variant="caption" color="text.secondary">{automationKindLabel(schedule.scheduleKind)} · {automationScheduleLabel(schedule)} · {automationStatusLabel(schedule.lastStatus)}</Typography>
              <Stack direction="row" spacing={1} sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
                <Typography variant="caption" color="text.secondary">下次：{plan.isEnabled && schedule.isEnabled ? formatCompactNextRun(schedule.nextRunAt) : '未安排'}</Typography>
                <Stack direction="row" spacing={0.5}>
                  <Button size="small" disabled={busyKeys.length > 0} onClick={() => void runNow(plan, schedule)}>
                    {busyKeys.includes(`run-${schedule.id}`) ? '触发中…' : '立即执行'}
                  </Button>
                  <Button size="small" disabled={busyKeys.length > 0} onClick={() => openSchedule(plan, schedule)}>配置</Button>
                </Stack>
              </Stack>
            </Stack>
          </Paper>)}
        </Stack>
      </Paper>)}
    </Stack> : <TableContainer component={Paper} variant="outlined" sx={{ overflowX: 'auto' }}><Table size="small" sx={{ '& th, & td': { whiteSpace: 'nowrap', px: 1.25, py: 0.85 } }}><TableHead><TableRow>{['计划名称', '周期', '时间／间隔', '本周期', '自动执行', '下次执行', '操作'].map(label => <TableCell key={label} sx={{ fontWeight: 700 }}>{label}</TableCell>)}</TableRow></TableHead><TableBody>{plans.flatMap(row)}</TableBody></Table></TableContainer>)}
    {tab === 'runs' && <Stack spacing={1.25}>
      <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap', alignItems: 'center' }}>
        <TextField select size="small" label="计划" value={runPlanFilter} onChange={e => { setRunPlanFilter(e.target.value); setRunPage(0) }} sx={{ minWidth: { xs: 0, sm: 180 }, flex: { xs: '1 1 calc(50% - 4px)', sm: '0 0 auto' } }}>
          <MenuItem value="all">全部计划</MenuItem>
          {runPlanOptions.map(label => <MenuItem key={label} value={label}>{label}</MenuItem>)}
        </TextField>
        <TextField select size="small" label="状态" value={runStatusFilter} onChange={e => { setRunStatusFilter(e.target.value); setRunPage(0) }} sx={{ minWidth: { xs: 0, sm: 140 }, flex: { xs: '1 1 calc(50% - 4px)', sm: '0 0 auto' } }}>
          <MenuItem value="all">全部状态</MenuItem>
          <MenuItem value="success">成功</MenuItem>
          <MenuItem value="failed">失败</MenuItem>
        </TextField>
        <Box sx={{ flex: 1, display: { xs: 'none', sm: 'block' } }}/>
        <Button size="small" variant="outlined" startIcon={<RefreshRoundedIcon/>} disabled={runsLoading} onClick={() => void loadRuns()}>{runsLoading ? '刷新中…' : '刷新记录'}</Button>
      </Stack>
      {isMobile ? <Stack spacing={1}>
        {visibleRuns.length === 0 ? (
          <Paper variant="outlined" sx={{ p: 2, textAlign: 'center' }}><Typography variant="body2" color="text.secondary">{runsLoading ? '正在读取执行记录…' : '暂无符合条件的执行记录'}</Typography></Paper>
        ) : visibleRuns.map(({ run, label }) => (
          <Paper key={run.id} variant="outlined" sx={{ p: 1.25, borderRadius: 2 }}>
            <Stack spacing={0.5}>
              <Stack direction="row" spacing={1} sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
                <Typography variant="subtitle2" sx={{ fontWeight: 750, minWidth: 0 }}>{label}</Typography>
                <StatusBadge tone={automationRunStatusTone(run.status)} label={automationRunStatusLabel(run.status)}/>
              </Stack>
              <Typography variant="caption" color="text.secondary">
                {run.startedAt ? new Date(run.startedAt).toLocaleString() : '等待执行'} · 耗时 {formatRunDuration(run.startedAt, run.finishedAt)}
              </Typography>
              <Stack direction="row" spacing={1} sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
                {run.errorMessage ? <Typography variant="caption" color="error" sx={{ overflowWrap: 'anywhere' }}>{run.errorMessage}</Typography> : <Typography variant="caption" color="text.secondary">{run.status === 'Running' ? '正在执行' : '执行正常'}</Typography>}
                {run.taskId && <Button size="small" variant="text" onClick={() => navigate('/tasks')} sx={{ py: 0, minHeight: 24 }}>任务 #{run.taskId}</Button>}
              </Stack>
            </Stack>
          </Paper>
        ))}
      </Stack> : <TableContainer component={Paper} variant="outlined">
        <Table size="small">
          <TableHead>
            <TableRow>
              <TableCell>计划名称</TableCell>
              <TableCell sx={{ width: 110 }}>状态</TableCell>
              <TableCell sx={{ width: 175 }}>开始时间</TableCell>
              <TableCell sx={{ width: 96 }}>耗时</TableCell>
              <TableCell>说明 / 关联任务</TableCell>
            </TableRow>
          </TableHead>
          <TableBody>
            {visibleRuns.length === 0 ? (
              <TableRow><TableCell colSpan={5}><Typography variant="body2" color="text.secondary" sx={{ py: 1.5, textAlign: 'center' }}>{runsLoading ? '正在读取执行记录…' : '暂无符合条件的执行记录'}</Typography></TableCell></TableRow>
            ) : visibleRuns.map(({ run, label }) => (
              <TableRow key={run.id} hover>
                <TableCell sx={{ fontWeight: 700 }}>{label}</TableCell>
                <TableCell><StatusBadge tone={automationRunStatusTone(run.status)} label={automationRunStatusLabel(run.status)}/></TableCell>
                <TableCell sx={{ whiteSpace: 'nowrap' }}>{run.startedAt ? new Date(run.startedAt).toLocaleString() : '等待执行'}</TableCell>
                <TableCell sx={{ whiteSpace: 'nowrap' }}>{formatRunDuration(run.startedAt, run.finishedAt)}</TableCell>
                <TableCell>
                  <Stack direction="row" spacing={1} sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
                    {run.errorMessage ? <Typography variant="caption" color="error" sx={{ overflowWrap: 'anywhere' }}>{run.errorMessage}</Typography> : <Typography variant="caption" color="text.secondary">{run.status === 'Running' ? '正在执行' : '执行正常'}</Typography>}
                    {run.taskId && <Button size="small" variant="text" onClick={() => navigate('/tasks')} sx={{ py: 0, minHeight: 24 }}>任务 #{run.taskId}</Button>}
                  </Stack>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </TableContainer>}
      {filteredRuns.length > RUNS_PAGE_SIZE && (
        <Stack direction="row" spacing={1.5} sx={{ alignItems: 'center', justifyContent: 'flex-end' }}>
          <Button size="small" disabled={safeRunPage === 0} onClick={() => setRunPage(p => Math.max(0, p - 1))}>上一页</Button>
          <Typography variant="caption" color="text.secondary">第 {safeRunPage + 1} / {runTotalPages} 页（共 {filteredRuns.length} 条）</Typography>
          <Button size="small" disabled={safeRunPage >= runTotalPages - 1} onClick={() => setRunPage(p => Math.min(runTotalPages - 1, p + 1))}>下一页</Button>
        </Stack>
      )}
    </Stack>}
    <Dialog open={editing !== null} onClose={closeEditor} fullWidth maxWidth="sm"><DialogTitle>{`配置${draft.name}`}</DialogTitle><DialogContent dividers><Stack spacing={1.5} sx={{ pt: .5 }}><Typography variant="body2" color="text.secondary">{explanation}</Typography><TextField select label="执行周期" value={draft.kind} onChange={e => setDraft({ ...draft, kind: e.target.value as AutomationDraft['kind'] })} fullWidth>{[['interval', '每隔 N 小时'], ['daily', '每天'], ['weekly', '每周']].map(([value, label]) => <MenuItem key={value} value={value}>{label}</MenuItem>)}</TextField>{draft.kind === 'interval' && <TextField label="间隔小时数" type="number" value={draft.intervalHours} onChange={e => setDraft({ ...draft, intervalHours: e.target.value })} fullWidth/>}{draft.kind === 'daily' && <TextField label="执行时间" type="time" value={draft.runAt} onChange={e => setDraft({ ...draft, runAt: e.target.value })} fullWidth/>}{draft.kind === 'weekly' && <Stack direction="row" spacing={1}><TextField select label="星期" value={draft.day} onChange={e => setDraft({ ...draft, day: e.target.value })} fullWidth>{automationDays.map(day => <MenuItem key={day.value} value={day.value}>{day.label}</MenuItem>)}</TextField><TextField label="执行时间" type="time" value={draft.runAt} onChange={e => setDraft({ ...draft, runAt: e.target.value })} fullWidth/></Stack>}{editing?.planId && plans.find(plan => plan.id === editing.planId)?.planKey === 'cleanup' && <Box sx={{ mt: 1 }}>
      <Typography variant="subtitle2" sx={{ mb: 1 }}>清理项目与保留周期（规则固定）</Typography>
      {cleanupLoadError && <Alert severity="error">清理项目读取失败：{cleanupLoadError}</Alert>}
      {!cleanupLoadError && cleanupItems.length === 0 && <Typography color="text.secondary">正在读取清理项目…</Typography>}
      {cleanupItems.map(item => <Paper key={item.key} variant="outlined" sx={{ p: 1.25, mb: 1 }}>
        <Typography variant="body2" sx={{ fontWeight: 700 }}>{item.name} · {item.retention}</Typography>
        <Typography variant="body2" color="text.secondary">{item.content}</Typography>
      </Paper>)}
    </Box>}</Stack></DialogContent><DialogActions><Button onClick={closeEditor}>取消</Button><Button variant="contained" onClick={() => void save()} disabled={busyKeys.length > 0}>保存</Button></DialogActions></Dialog>
  </Stack>
}


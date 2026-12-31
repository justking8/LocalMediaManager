import ContentCopyRoundedIcon from '@mui/icons-material/ContentCopyRounded'
import LanguageRoundedIcon from '@mui/icons-material/LanguageRounded'
import LockOpenRoundedIcon from '@mui/icons-material/LockOpenRounded'
import LockRoundedIcon from '@mui/icons-material/LockRounded'
import OpenInNewRoundedIcon from '@mui/icons-material/OpenInNewRounded'
import { Alert, Box, Button, CircularProgress, Dialog, DialogActions, DialogContent, DialogTitle, FormControl, InputLabel, MenuItem, Paper, Select, Stack, Switch, TextField, ToggleButton, ToggleButtonGroup, Typography } from '@mui/material'
import { useEffect, useState } from 'react'
import { accessLock, ACCESS_LOCK_CHANGED_EVENT, type AccessLockStatus } from '@/services/accessLock'
import { bridge } from '@/services/bridge'
import type { DirectWebAccessStatus, MediaLibrary } from '@/types/media'
import { copyTextToClipboard } from '@/utils/clipboard'

function libraryTypeLabel(libraryType?: MediaLibrary['libraryType']): string {
  switch (libraryType) {
    case 'MovieTmdb': return '院线电影库'
    case 'Imported': return '只读资料库'
    case 'Folder': return '文件夹媒体库'
    case 'Local': return '普通媒体库'
    default: return '标准影片库'
  }
}

const presets = [
  '你最喜欢的一部电影是？',
  '你第一只宠物的名字是？',
  '你最喜欢的城市是？',
  '你小学班主任的名字是？',
  '你最喜欢的一本书是？',
  '你第一次旅行的目的地是？',
]
const custom = '自定义密保问题…'

type LockDialogMode = 'none' | 'enable' | 'edit' | 'disable'
type EditSubTab = 'password' | 'security'

export function AccessLockSettingsSection() {
  const [status, setStatus] = useState<AccessLockStatus>()
  const [loading, setLoading] = useState(true)
  const [loadError, setLoadError] = useState('')
  const [dialogMode, setDialogMode] = useState<LockDialogMode>('none')
  const [editTab, setEditTab] = useState<EditSubTab>('password')
  const [currentPassword, setCurrentPassword] = useState('')
  const [password, setPassword] = useState('')
  const [confirmPassword, setConfirmPassword] = useState('')
  const [questionChoice, setQuestionChoice] = useState(presets[0])
  const [customQuestion, setCustomQuestion] = useState('')
  const [answer, setAnswer] = useState('')
  const [busy, setBusy] = useState(false)
  const [idleLockBusy, setIdleLockBusy] = useState(false)
  const [camouflageBusy, setCamouflageBusy] = useState(false)
  const [camouflageGuideOpen, setCamouflageGuideOpen] = useState(false)
  const [lockAllConfirmOpen, setLockAllConfirmOpen] = useState(false)
  const [lockAllBusy, setLockAllBusy] = useState(false)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [directWeb, setDirectWeb] = useState<DirectWebAccessStatus>()
  const [directWebBusy, setDirectWebBusy] = useState(false)
  const [directWebError, setDirectWebError] = useState('')
  const [directWebNotice, setDirectWebNotice] = useState('')
  const [publicEligibleLibs, setPublicEligibleLibs] = useState<MediaLibrary[]>([])
  const [publicLibBusyId, setPublicLibBusyId] = useState<number | null>(null)

  const refresh = async () => {
    setLoading(true)
    setLoadError('')
    let nextStatus: AccessLockStatus | undefined
    try {
      nextStatus = await accessLock.status()
      setStatus(nextStatus)
    } catch (reason) {
      setStatus(undefined)
      setLoadError(reason instanceof Error ? reason.message : '无法读取访问密码锁状态。')
    } finally {
      setLoading(false)
    }
    if (nextStatus?.enabled && nextStatus.locked) return
    bridge.directWebAccessStatus()
      .then((res) => { setDirectWeb(res); setDirectWebError('') })
      .catch(() => { /* optional fnOS-only capability */ })
    bridge.libraries()
      .then((items) => { setPublicEligibleLibs(items.filter(lib => lib.libraryType === 'MovieTmdb')) })
      .catch(() => { /* ignore when unauthenticated */ })
  }
  useEffect(() => { void refresh() }, [])

  const togglePublicLibrary = async (lib: MediaLibrary, nextPublic: boolean) => {
    if (publicLibBusyId !== null) return
    setPublicLibBusyId(lib.id)
    setError('')
    setNotice('')
    try {
      const res = await bridge.setLibraryPublicSpace(lib.id, nextPublic)
      setPublicEligibleLibs(prev => prev.map(item => item.id === lib.id ? { ...item, isPublicSpace: nextPublic } : item))
      setNotice(res.message || (nextPublic ? `「${lib.name}」已设为公开电影库。` : `「${lib.name}」已取消公开展示。`))
      window.dispatchEvent(new Event(ACCESS_LOCK_CHANGED_EVENT))
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '更新公开库开关失败。')
    } finally {
      setPublicLibBusyId(null)
    }
  }

  const toggleDirectWeb = async (nextEnabled: boolean) => {
    if (directWebBusy) return
    setDirectWebBusy(true)
    setDirectWebError('')
    setDirectWebNotice('')
    try {
      const updated = await bridge.setDirectWebAccess(nextEnabled)
      setDirectWeb(updated)
      setDirectWebNotice(updated.message ?? (nextEnabled ? '独立网页直连已开启。' : '独立网页直连已关闭。'))
    } catch (reason) {
      setDirectWebError(reason instanceof Error ? reason.message : '更新独立网页直连开关失败。')
    } finally {
      setDirectWebBusy(false)
    }
  }

  const directWebUrl = directWeb?.port
    ? `http://${window.location.hostname || '127.0.0.1'}:${directWeb.port}`
    : ''

  const copyDirectWebUrl = async () => {
    if (!directWebUrl) return
    const copied = await copyTextToClipboard(directWebUrl)
    setDirectWebNotice(copied ? `已复制直连地址：${directWebUrl}` : `当前浏览器限制自动复制，请手动复制：${directWebUrl}`)
  }

  const resetDialogFields = () => {
    setError('')
    setCurrentPassword('')
    setPassword('')
    setConfirmPassword('')
    setQuestionChoice(presets[0])
    setCustomQuestion('')
    setAnswer('')
  }

  const openEnableDialog = () => {
    resetDialogFields()
    setDialogMode('enable')
  }

  const openEditDialog = () => {
    resetDialogFields()
    setEditTab('password')
    setDialogMode('edit')
  }

  const openDisableDialog = () => {
    resetDialogFields()
    setDialogMode('disable')
  }

  const closeDialog = () => {
    if (busy) return
    setDialogMode('none')
    setError('')
  }

  const saveEnable = async () => {
    setBusy(true); setError(''); setNotice('')
    const question = questionChoice === custom ? customQuestion.trim() : questionChoice
    try {
      await accessLock.configure(password, confirmPassword, question, answer, undefined, 'both')
      setDialogMode('none')
      setNotice('访问密码锁已开启。')
      await refresh()
      window.dispatchEvent(new Event(ACCESS_LOCK_CHANGED_EVENT))
    } catch (reason) { setError(reason instanceof Error ? reason.message : '开启失败。') }
    finally { setBusy(false) }
  }

  const saveEdit = async () => {
    if (!currentPassword.trim()) { setError('请先输入当前访问密码。'); return }
    setBusy(true); setError(''); setNotice('')
    try {
      if (editTab === 'password') {
        await accessLock.configure(password, confirmPassword, '', '', currentPassword, 'password')
        setDialogMode('none')
        setNotice('访问密码已更新，原有找回密保已自动保留。')
      } else {
        const question = questionChoice === custom ? customQuestion.trim() : questionChoice
        await accessLock.configure('', '', question, answer, currentPassword, 'security')
        setDialogMode('none')
        setNotice('找回密保已更新，当前访问密码保持不变。')
      }
      await refresh()
      window.dispatchEvent(new Event(ACCESS_LOCK_CHANGED_EVENT))
    } catch (reason) { setError(reason instanceof Error ? reason.message : '保存失败。') }
    finally { setBusy(false) }
  }

  const disable = async () => {
    if (!currentPassword.trim()) { setError('请先输入当前访问密码。'); return }
    setBusy(true); setError(''); setNotice('')
    try {
      await accessLock.disable(currentPassword)
      setDialogMode('none')
      setNotice('访问密码锁已关闭。')
      await refresh()
      window.dispatchEvent(new Event(ACCESS_LOCK_CHANGED_EVENT))
    } catch (reason) { setError(reason instanceof Error ? reason.message : '关闭失败。') }
    finally { setBusy(false) }
  }

  const toggleIdleAutoLock = async (nextEnabled: boolean) => {
    if (idleLockBusy) return
    setIdleLockBusy(true)
    setError('')
    setNotice('')
    try {
      const updated = await accessLock.setIdleAutoLock(nextEnabled)
      setStatus(prev => (prev ? { ...prev, idleAutoLockEnabled: nextEnabled } : prev))
      setNotice(updated.message || (nextEnabled ? '已开启无操作 30 分钟自动锁定。' : '已关闭无操作 30 分钟自动锁定。'))
      window.dispatchEvent(new Event(ACCESS_LOCK_CHANGED_EVENT))
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '更新自动锁定开关失败。')
    } finally {
      setIdleLockBusy(false)
    }
  }

  const applyCamouflage = async (nextEnabled: boolean) => {
    if (camouflageBusy) return
    setCamouflageBusy(true)
    setError('')
    setNotice('')
    try {
      const updated = await accessLock.setCamouflage(nextEnabled)
      setCamouflageGuideOpen(false)
      setStatus(prev => (prev ? { ...prev, camouflageEnabled: nextEnabled } : prev))
      setNotice(updated.message || (nextEnabled ? '已开启隐私伪装模式。' : '已关闭隐私伪装模式。'))
      window.dispatchEvent(new Event(ACCESS_LOCK_CHANGED_EVENT))
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '更新隐私伪装模式失败。')
    } finally {
      setCamouflageBusy(false)
    }
  }

  const handleCamouflageSwitchChange = (nextEnabled: boolean) => {
    if (nextEnabled) {
      setError('')
      setCamouflageGuideOpen(true)
      return
    }
    void applyCamouflage(false)
  }

  const lockAllDevices = async () => {
    if (lockAllBusy) return
    setLockAllBusy(true)
    setError('')
    setNotice('')
    try {
      await accessLock.lockAll()
      setLockAllConfirmOpen(false)
      window.dispatchEvent(new Event(ACCESS_LOCK_CHANGED_EVENT))
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '锁定全部设备失败。')
    } finally {
      setLockAllBusy(false)
    }
  }

  return <Stack spacing={2}>
  <Paper variant="outlined" sx={{ p: { xs: 1.75, sm: 2.25 }, borderRadius: 2.5 }}>
    <Stack spacing={1.5}>
      <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1.2} sx={{ alignItems: { xs: 'flex-start', sm: 'center' }, justifyContent: 'space-between', flexWrap: 'wrap' }}>
        <Stack direction="row" spacing={1.2} sx={{ alignItems: 'center', minWidth: 0 }}>
          <LockRoundedIcon color={status?.enabled ? 'primary' : 'disabled'}/>
          <div>
            <Typography variant="subtitle1" sx={{ fontWeight: 800 }}>访问密码锁</Typography>
            <Typography variant="body2" color="text.secondary">
              {loading ? '正在检查访问密码锁状态…' : status?.enabled ? '已开启；打开应用需要输入访问密码。' : '默认关闭；开启后桌面端、NAS 和网页端都需要密码解锁。'}
            </Typography>
          </div>
        </Stack>
        <Stack direction="row" spacing={1} useFlexGap sx={{ alignItems: 'center', flexWrap: 'wrap', flexShrink: 0 }}>
          {loading ? <CircularProgress size={20}/> : status?.enabled ? <>
            <Button variant="outlined" disabled={Boolean(loadError)} onClick={openEditDialog}>修改密码或密保</Button>
            <Button variant="outlined" color="warning" disabled={Boolean(loadError) || lockAllBusy} onClick={() => { setError(''); setLockAllConfirmOpen(true) }}>锁定全部设备</Button>
            <Button color="error" variant="text" disabled={Boolean(loadError)} onClick={openDisableDialog}>关闭密码锁</Button>
          </> : (
            <Button variant="contained" disabled={Boolean(loadError)} onClick={openEnableDialog}>开启密码锁</Button>
          )}
        </Stack>
      </Stack>
      {loadError && <Alert severity="error" action={<Button color="inherit" size="small" onClick={() => void refresh()}>重试</Button>}>{loadError}</Alert>}
      {!loading && !loadError && (
        <>
          <Box sx={{ pt: 1.25, borderTop: 1, borderColor: 'divider', display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 1.5 }}>
            <Box sx={{ minWidth: 0 }}>
              <Typography variant="body2" sx={{ fontWeight: 700 }}>无操作 30 分钟自动锁定</Typography>
              <Typography variant="caption" color="text.secondary" sx={{ display: 'block' }}>
                连续 30 分钟无交互自动锁屏（播放时不计时）；未勾选「记住 30 天」时关闭标签页立即锁定。
              </Typography>
            </Box>
            <Switch
              checked={status?.idleAutoLockEnabled ?? true}
              disabled={idleLockBusy}
              onChange={(_, checked) => void toggleIdleAutoLock(checked)}
              slotProps={{ input: { 'aria-label': '无操作 30 分钟自动锁定' } }}
            />
          </Box>

          <Box sx={{ pt: 1.25, borderTop: 1, borderColor: 'divider', display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 1.5 }}>
            <Box sx={{ minWidth: 0 }}>
              <Typography variant="body2" sx={{ fontWeight: 700 }}>隐私伪装模式</Typography>
              <Typography variant="caption" color="text.secondary" sx={{ display: 'block', lineHeight: 1.55 }}>
                {status?.enabled
                  ? '未解锁时隐藏锁屏页与全部设置/管理菜单，以普通影院界面防窥（浏览器插件同步仅显示公开数量）。'
                  : '需先开启访问密码锁；开启后未解锁时以普通影院界面防窥，隐藏全部设置与管理菜单。'}
              </Typography>
              {status?.enabled && status?.camouflageEnabled && (
                <Typography variant="caption" color="primary.main" sx={{ display: 'block', mt: 0.35, fontWeight: 600 }}>
                  备忘：2 秒内连点左上角 LMM 图标 3 下唤出密码框。
                </Typography>
              )}
            </Box>
            <Switch
              checked={Boolean(status?.enabled && status?.camouflageEnabled)}
              disabled={!status?.enabled || camouflageBusy}
              onChange={(_, checked) => handleCamouflageSwitchChange(checked)}
              slotProps={{ input: { 'aria-label': '隐私伪装模式' } }}
            />
          </Box>

          <Box sx={{ pt: 1.25, borderTop: 1, borderColor: 'divider' }}>
            <Typography variant="body2" sx={{ fontWeight: 700 }}>公开电影库</Typography>
            <Typography variant="caption" color="text.secondary" sx={{ display: 'block', lineHeight: 1.55, mb: publicEligibleLibs.length > 0 ? 1 : 0.4 }}>
              未开启时界面展示内置 60 部伪装虚拟电影卡片；开启后去除伪装界面直接展示所选院线电影库（仅未解锁可见，不混入私密库）。
            </Typography>
            {publicEligibleLibs.length > 0 ? (
              <Stack spacing={0.5}>
                {publicEligibleLibs.map(lib => (
                  <Box
                    key={lib.id}
                    sx={{
                      px: 1.25,
                      py: 0.65,
                      borderRadius: 1.75,
                      border: 1,
                      borderColor: lib.isPublicSpace ? 'primary.main' : 'divider',
                      display: 'flex',
                      alignItems: 'center',
                      justifyContent: 'space-between',
                      gap: 1.5,
                    }}
                  >
                    <Box sx={{ minWidth: 0 }}>
                      <Typography variant="body2" noWrap sx={{ fontWeight: 650 }}>
                        {lib.name}
                      </Typography>
                      <Typography variant="caption" color="text.secondary" noWrap sx={{ display: 'block' }}>
                        {libraryTypeLabel(lib.libraryType)} · {lib.movieCount} 部影片{!lib.enabled ? ' · 已停用' : ''}
                      </Typography>
                    </Box>
                    <Switch
                      size="small"
                      checked={lib.isPublicSpace === true}
                      disabled={publicLibBusyId !== null}
                      onChange={(_, checked) => void togglePublicLibrary(lib, checked)}
                      slotProps={{ input: { 'aria-label': `公开电影库 ${lib.name}` } }}
                    />
                  </Box>
                ))}
              </Stack>
            ) : (
              <Typography variant="caption" color="text.secondary" sx={{ display: 'block', fontStyle: 'italic' }}>
                暂无院线电影库；在「媒体库」新建「院线电影库（配合隐私模式使用）」后，可在此开启。
              </Typography>
            )}
          </Box>
        </>
      )}
      {error && dialogMode === 'none' && !camouflageGuideOpen && <Alert severity="error">{error}</Alert>}
      {notice && <Alert severity="success">{notice}</Alert>}
      <Typography variant="caption" color="text.secondary">
        错密尝试会在下次解锁时提醒；忘记密码可删数据目录 access-lock.json 或设 LMM_RESET_ACCESS_LOCK=1 重置。
      </Typography>

      {/* 0. 锁定并注销全部已记住设备确认弹窗 */}
      <Dialog open={lockAllConfirmOpen} onClose={() => { if (!lockAllBusy) setLockAllConfirmOpen(false) }} fullWidth maxWidth="xs">
        <DialogTitle>锁定全部已记住设备</DialogTitle>
        <DialogContent>
          <Stack spacing={1.25} sx={{ pt: 0.5 }}>
            <Typography variant="body2" color="text.secondary" sx={{ lineHeight: 1.65 }}>
              将立即注销所有手机、平板、电脑浏览器及桌面端的已解锁会话（含勾选「记住 30 天」的设备），当前页面也会立即锁定，所有设备需重新输入访问密码。
            </Typography>
            {error && <Alert severity="error">{error}</Alert>}
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setLockAllConfirmOpen(false)} disabled={lockAllBusy}>取消</Button>
          <Button variant="contained" color="warning" onClick={() => void lockAllDevices()} disabled={lockAllBusy}>
            {lockAllBusy ? '锁定中…' : '立即锁定全部设备'}
          </Button>
        </DialogActions>
      </Dialog>

      {/* 0. 隐私伪装模式：首次开启防忘引导确认弹窗 */}
      <Dialog open={camouflageGuideOpen} onClose={() => { if (!camouflageBusy) setCamouflageGuideOpen(false) }} fullWidth maxWidth="xs">
        <DialogTitle>开启隐私伪装模式</DialogTitle>
        <DialogContent>
          <Stack spacing={1.5} sx={{ pt: 0.5 }}>
            <Alert severity="info">
              请务必记住以下解锁与恢复方式，开启后打开软件将不再直接弹出密码框。
            </Alert>
            <Box component="ol" sx={{ m: 0, pl: 2.25, display: 'grid', gap: 1, typography: 'body2', lineHeight: 1.65 }}>
              <li>
                <strong>如何解锁进入真实库：</strong>在伪装界面的左上角，<strong>2 秒内连续点击 LMM 图标 3 下</strong>，即可弹出访问密码输入框（支持桌面端、网页端与手机端）。
              </li>
              <li>
                <strong>公开电影库与防窥隔离：</strong>未开启公开电影库时，界面展示内置 60 部伪装虚拟电影卡片；开启所选院线电影库后，去除伪装界面直接展示并内置播放所选院线电影库（仅未解锁可见，不混入私密库）；<strong>设置、指南、反馈与所有管理菜单全部隐藏</strong>，<strong>LMM 浏览器插件</strong>同步仅显示公开数量，私密接口全程 401 拦截。
              </li>
              <li>
                <strong>各版本/各端影响范围：</strong>Windows 安装版与便携版（本机及远程连 NAS）、飞牛 fnOS（:5666 / :47832）与通用 Docker 网页端（含手机端）全部生效；网页端各浏览器会话独立隔离，手机已解锁不会放行其他电脑浏览器及插件。
              </li>
              <li>
                <strong>忘记密码或恢复方法：</strong>唤出密码框后可点「忘记密码？」通过密保重置；极端情况删除数据目录下的 <code>access-lock.json</code>（或设置环境变量 <code>LMM_RESET_ACCESS_LOCK=1</code> 后重启服务）即可恢复。
              </li>
            </Box>
            {error && <Alert severity="error">{error}</Alert>}
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setCamouflageGuideOpen(false)} disabled={camouflageBusy}>取消</Button>
          <Button variant="contained" onClick={() => void applyCamouflage(true)} disabled={camouflageBusy}>
            {camouflageBusy ? '开启中…' : '我已记住，确认开启'}
          </Button>
        </DialogActions>
      </Dialog>

      {/* 1. 开启访问密码锁弹窗 */}
      <Dialog open={dialogMode === 'enable'} onClose={closeDialog} fullWidth maxWidth="xs">
        <DialogTitle>开启访问密码锁</DialogTitle>
        <DialogContent>
          <Stack spacing={1.5} sx={{ pt: 0.75 }}>
            <Typography variant="caption" color="text.secondary">
              设置访问密码与找回密保，保护桌面端、NAS 与网页端访问。
            </Typography>
            <TextField type="password" label="访问密码" value={password} onChange={event => setPassword(event.target.value)} autoFocus />
            <TextField type="password" label="确认密码" value={confirmPassword} onChange={event => setConfirmPassword(event.target.value)} />
            <FormControl>
              <InputLabel>密保问题</InputLabel>
              <Select label="密保问题" value={questionChoice} onChange={event => setQuestionChoice(event.target.value)}>
                {presets.map(item => <MenuItem key={item} value={item}>{item}</MenuItem>)}
                <MenuItem value={custom}>{custom}</MenuItem>
              </Select>
            </FormControl>
            {questionChoice === custom && <TextField label="自定义密保问题" value={customQuestion} onChange={event => setCustomQuestion(event.target.value)} />}
            <TextField label="密保答案" value={answer} onChange={event => setAnswer(event.target.value)} />
            {error && <Alert severity="error">{error}</Alert>}
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button onClick={closeDialog} disabled={busy}>取消</Button>
          <Button variant="contained" onClick={() => void saveEnable()} disabled={busy}>{busy ? '开启中…' : '确认开启'}</Button>
        </DialogActions>
      </Dialog>

      {/* 2. 独立「修改密码或密保」弹窗（方案 A：顶部切换改密码 / 改密保，无红色关闭按钮） */}
      <Dialog open={dialogMode === 'edit'} onClose={closeDialog} fullWidth maxWidth="xs">
        <DialogTitle>修改密码或密保</DialogTitle>
        <DialogContent>
          <Stack spacing={1.5} sx={{ pt: 0.5 }}>
            <ToggleButtonGroup
              exclusive
              fullWidth
              size="small"
              color="primary"
              value={editTab}
              onChange={(_, next: EditSubTab | null) => {
                if (!next) return
                setEditTab(next)
                setError('')
              }}
              aria-label="修改项切换"
            >
              <ToggleButton value="password">修改访问密码</ToggleButton>
              <ToggleButton value="security">修改找回密保</ToggleButton>
            </ToggleButtonGroup>
            <Typography variant="caption" color="text.secondary">
              {editTab === 'password'
                ? '更新访问密码，原有找回密保将自动保留。'
                : '更新密保问题与答案，当前访问密码保持不变。'}
            </Typography>
            <TextField
              type="password"
              label="当前访问密码"
              value={currentPassword}
              onChange={event => setCurrentPassword(event.target.value)}
              autoFocus
            />
            {editTab === 'password' ? (
              <>
                <TextField type="password" label="新访问密码" value={password} onChange={event => setPassword(event.target.value)} />
                <TextField
                  type="password"
                  label="确认新密码"
                  value={confirmPassword}
                  onChange={event => setConfirmPassword(event.target.value)}
                  onKeyDown={event => { if (event.key === 'Enter' && !busy) void saveEdit() }}
                />
              </>
            ) : (
              <>
                <FormControl>
                  <InputLabel>新的密保问题</InputLabel>
                  <Select label="新的密保问题" value={questionChoice} onChange={event => setQuestionChoice(event.target.value)}>
                    {presets.map(item => <MenuItem key={item} value={item}>{item}</MenuItem>)}
                    <MenuItem value={custom}>{custom}</MenuItem>
                  </Select>
                </FormControl>
                {questionChoice === custom && <TextField label="自定义密保问题" value={customQuestion} onChange={event => setCustomQuestion(event.target.value)} />}
                <TextField
                  label="新的密保答案"
                  value={answer}
                  onChange={event => setAnswer(event.target.value)}
                  onKeyDown={event => { if (event.key === 'Enter' && !busy) void saveEdit() }}
                />
              </>
            )}
            {error && <Alert severity="error">{error}</Alert>}
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button onClick={closeDialog} disabled={busy}>取消</Button>
          <Button variant="contained" onClick={() => void saveEdit()} disabled={busy}>
            {busy ? '保存中…' : (editTab === 'password' ? '保存新密码' : '保存新密保')}
          </Button>
        </DialogActions>
      </Dialog>

      {/* 3. 独立「关闭访问密码锁」极简弹窗（仅 1 个当前密码框） */}
      <Dialog open={dialogMode === 'disable'} onClose={closeDialog} fullWidth maxWidth="xs">
        <DialogTitle>
          <Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}>
            <LockOpenRoundedIcon color="error" fontSize="small" />
            <span>关闭访问密码锁</span>
          </Stack>
        </DialogTitle>
        <DialogContent>
          <Stack spacing={1.5} sx={{ pt: 0.75 }}>
            <Alert severity="warning">
              关闭后，桌面端、NAS 与网页端打开将不再需要密码即可直接访问媒体库。
            </Alert>
            <TextField
              type="password"
              label="当前访问密码"
              value={currentPassword}
              onChange={event => setCurrentPassword(event.target.value)}
              onKeyDown={event => { if (event.key === 'Enter' && !busy) void disable() }}
              autoFocus
            />
            {error && <Alert severity="error">{error}</Alert>}
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button onClick={closeDialog} disabled={busy}>取消</Button>
          <Button color="error" variant="contained" onClick={() => void disable()} disabled={busy}>
            {busy ? '关闭中…' : '确认关闭'}
          </Button>
        </DialogActions>
      </Dialog>
    </Stack>
  </Paper>

  {directWeb?.available && (
    <Paper variant="outlined" sx={{ p: { xs: 1.75, sm: 2.25 }, borderRadius: 2.5 }}>
      <Stack spacing={1.5}>
        <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1.2} sx={{ alignItems: { xs: 'flex-start', sm: 'center' }, justifyContent: 'space-between', flexWrap: 'wrap' }}>
          <Stack direction="row" spacing={1.2} sx={{ alignItems: 'center', minWidth: 0 }}>
            <LanguageRoundedIcon color={directWeb.enabled ? 'primary' : 'disabled'}/>
            <div>
              <Typography variant="subtitle1" sx={{ fontWeight: 800 }}>独立网页直连访问</Typography>
              <Typography variant="body2" color="text.secondary">
                {directWeb.enabled
                  ? `已开启（端口 ${directWeb.port}）；可在局域网浏览器直接访问，无需经过飞牛桌面入口。`
                  : `默认关闭；开启后可通过局域网浏览器直接访问（专属端口 ${directWeb.port}），无需重启容器即时生效。`}
              </Typography>
            </div>
          </Stack>
          <Switch
            checked={directWeb.enabled}
            disabled={directWebBusy}
            onChange={(_, checked) => void toggleDirectWeb(checked)}
            slotProps={{ input: { 'aria-label': '开启独立网页直连访问' } }}
          />
        </Stack>

        {!status?.enabled && (
          <Alert severity="warning">
            建议先开启上方「访问密码锁」，再开启独立网页直连，避免局域网内他人免密访问。
          </Alert>
        )}

        {directWeb.enabled && directWebUrl && (
          <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, flexWrap: 'wrap', p: 1.25, borderRadius: 2, bgcolor: 'action.hover' }}>
            <Typography variant="body2" sx={{ fontFamily: 'monospace', fontWeight: 700, flex: 1, minWidth: 180 }}>
              {directWebUrl}
            </Typography>
            <Button size="small" variant="outlined" startIcon={<ContentCopyRoundedIcon fontSize="small"/>} onClick={() => void copyDirectWebUrl()}>
              复制地址
            </Button>
            <Button size="small" variant="contained" startIcon={<OpenInNewRoundedIcon fontSize="small"/>} onClick={() => window.open(directWebUrl, '_blank', 'noopener,noreferrer')}>
              新标签打开
            </Button>
          </Box>
        )}

        {directWebError && <Alert severity="error">{directWebError}</Alert>}
        {directWebNotice && <Alert severity="success">{directWebNotice}</Alert>}
      </Stack>
    </Paper>
  )}
  </Stack>
}

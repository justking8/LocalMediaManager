import LockRoundedIcon from '@mui/icons-material/LockRounded'
import { Alert, Box, Button, Checkbox, CircularProgress, FormControlLabel, Paper, Snackbar, Stack, TextField, Typography } from '@mui/material'
import { lazy, Suspense, useEffect, useRef, useState } from 'react'
import { BrandMark } from '@/components/BrandMark'
import { accessLock, type AccessLockResult, type AccessLockStatus } from '@/services/accessLock'
import { clientCapabilities } from '@/services/clientPlatform'
import { isNetworkFailure, translateBridgeError } from '@/utils/bridgeErrorTranslator'

const CamouflageWorkspace = lazy(() => import('@/components/CamouflageWorkspace'))

function formatLocalAttemptTime(iso?: string | null): string {
  if (!iso) return ''
  const parsed = new Date(iso)
  if (Number.isNaN(parsed.getTime())) return ''
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${parsed.getFullYear()}-${pad(parsed.getMonth() + 1)}-${pad(parsed.getDate())} ${pad(parsed.getHours())}:${pad(parsed.getMinutes())}`
}

const IDLE_LOCK_TIMEOUT_MS = 30 * 60 * 1000
const IDLE_CHECK_INTERVAL_MS = 15_000

function isAnyVideoActivelyPlaying(): boolean {
  if (typeof document === 'undefined') return false
  const videos = document.querySelectorAll('video')
  for (const video of videos) {
    if (!video.paused && !video.ended && video.readyState >= 2) return true
  }
  return false
}

function formatStartupConnectionError(rawMessage: string, isRemoteDesktop: boolean, isDesktop: boolean): string {
  if (!isNetworkFailure(rawMessage)) return translateBridgeError(rawMessage) || '无法读取访问密码锁状态。'
  if (isRemoteDesktop) {
    const serverUrl = accessLock.currentRuntime()?.serverUrl || '已配置的远程服务器'
    return `无法连接到远程服务器（${serverUrl}）。请检查 NAS 是否开机、网络是否连通、HTTPS 自签证书是否已信任，或先切回本机模式修改地址。`
  }
  if (isDesktop) {
    return '无法连接到本机后台服务（127.0.0.1:47831）。后台服务可能仍在冷启动、端口被占用或被安全软件拦截，请稍候点击「重试」或重启软件。'
  }
  return '无法连接到服务器，服务可能正在启动或重启中，请稍候点击「重试」。'
}

export function AccessLockGate({ children }: { children: React.ReactNode }) {
  const [status, setStatus] = useState<AccessLockStatus>()
  const [error, setError] = useState('')
  const [lockNotice, setLockNotice] = useState('')
  const [failedAlertMessage, setFailedAlertMessage] = useState('')
  const [waitingHint, setWaitingHint] = useState('')
  const [switchingLocal, setSwitchingLocal] = useState(false)
  const [reloadKey, setReloadKey] = useState(0)
  const lastActivityRef = useRef(Date.now())
  const canConfigureRuntime = clientCapabilities().canConfigureRuntime
  const isRemoteDesktop = canConfigureRuntime && accessLock.currentRuntime()?.serverMode === 'Remote'
  useEffect(() => {
    let active = true
    let retryTimer: number | undefined
    // Fast initial probes catch Bridge readiness immediately after process start,
    // while keeping ~22 s total budget for first-run fresh DB initialization.
    const delays = [180, 220, 260, 320, 400, 500, 700, 900, 1100, 1400, 1700, 2000, 2200, 2500, 2500, 2500, 2500]
    const refresh = (attempt = 0) => {
      setError('')
      accessLock.status(0).then(value => {
        if (!active) return
        setWaitingHint('')
        // Non-remembered session must re-lock when reopened in a new tab / after closing the tab.
        if (value.enabled && !value.locked && !value.remembered && !accessLock.hasTabUnlockedMarker()) {
          void accessLock.lock().catch(() => { /* best effort clear server session */ })
          setStatus({ ...value, locked: true })
          return
        }
        lastActivityRef.current = Date.now()
        setStatus(value)
      })
        .catch(reason => {
          if (!active) return
          if (attempt < delays.length) {
            if (isRemoteDesktop) {
              setWaitingHint(attempt >= 5
                ? `正在连接远程服务器（第 ${attempt + 1}/${delays.length + 1} 次尝试）…`
                : '正在连接远程服务器…')
            } else if (attempt >= 8) {
              setWaitingHint(`正在等待本地后台服务就绪（第 ${attempt + 1}/${delays.length + 1} 次尝试）…`)
            } else if (attempt >= 3) {
              setWaitingHint('正在初始化本地数据库与服务，请稍候…')
            } else {
              setWaitingHint('正在启动本地媒体服务…')
            }
            retryTimer = window.setTimeout(() => refresh(attempt + 1), delays[attempt])
          } else {
            setWaitingHint('')
            const raw = reason instanceof Error ? reason.message : '无法读取访问密码锁状态。'
            setError(formatStartupConnectionError(raw, isRemoteDesktop, canConfigureRuntime))
          }
        })
    }
    void refresh()
    const onChanged = () => void refresh()
    window.addEventListener('lmm:access-lock-changed', onChanged)
    return () => { active = false; if (retryTimer !== undefined) window.clearTimeout(retryTimer); window.removeEventListener('lmm:access-lock-changed', onChanged) }
  }, [reloadKey, isRemoteDesktop, canConfigureRuntime])

  // Universal 30-minute idle auto-lock (applies whether "remember 30 days" is checked or not,
  // controlled by the setting toggle, paused while an in-app video is actively playing).
  const idleAutoLockActive = Boolean(status?.enabled && !status.locked && status.idleAutoLockEnabled !== false)
  useEffect(() => {
    if (!idleAutoLockActive) return
    lastActivityRef.current = Date.now()
    let lockedTriggered = false

    const triggerIdleLock = () => {
      if (lockedTriggered) return
      lockedTriggered = true
      setLockNotice('超过 30 分钟无操作，已自动锁定。')
      void accessLock.lock().catch(() => { /* best effort clear server session */ })
      setStatus(prev => (prev ? { ...prev, locked: true, remembered: false } : prev))
    }

    const touchActivity = () => {
      const now = Date.now()
      if (now - lastActivityRef.current > 1000) {
        lastActivityRef.current = now
      }
    }

    const checkIdle = () => {
      if (isAnyVideoActivelyPlaying()) {
        lastActivityRef.current = Date.now()
        return
      }
      if (Date.now() - lastActivityRef.current >= IDLE_LOCK_TIMEOUT_MS) {
        triggerIdleLock()
      }
    }

    const onVisibilityOrFocus = () => {
      if (document.visibilityState === 'visible') {
        checkIdle()
      }
    }

    const events: Array<keyof WindowEventMap> = ['pointerdown', 'pointermove', 'keydown', 'wheel', 'touchstart']
    events.forEach(name => window.addEventListener(name, touchActivity, { passive: true }))
    window.addEventListener('focus', onVisibilityOrFocus)
    document.addEventListener('visibilitychange', onVisibilityOrFocus)
    const timer = window.setInterval(checkIdle, IDLE_CHECK_INTERVAL_MS)

    return () => {
      events.forEach(name => window.removeEventListener(name, touchActivity))
      window.removeEventListener('focus', onVisibilityOrFocus)
      document.removeEventListener('visibilitychange', onVisibilityOrFocus)
      window.clearInterval(timer)
    }
  }, [idleAutoLockActive])

  const switchToLocalMode = async () => {
    setSwitchingLocal(true)
    try {
      await accessLock.switchToLocalMode()
      setStatus(undefined)
      setError('')
      setReloadKey(value => value + 1)
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '切回本机模式失败，请重启软件。')
    } finally {
      setSwitchingLocal(false)
    }
  }

  if (error) return (
    <Box sx={{ minHeight: '100vh', display: 'grid', placeItems: 'center', p: 3 }}>
      <Stack spacing={1.5} sx={{ alignItems: 'center', maxWidth: 460 }}>
        <Alert severity="error" sx={{ width: '100%' }}>{error}</Alert>
        <Stack direction="row" spacing={1.25}>
          <Button variant="contained" disabled={switchingLocal} onClick={() => { setStatus(undefined); setError(''); setReloadKey(value => value + 1) }}>重试</Button>
          {isRemoteDesktop && (
            <Button variant="outlined" disabled={switchingLocal} onClick={() => void switchToLocalMode()}>
              {switchingLocal ? '切换中…' : '切回本机模式'}
            </Button>
          )}
        </Stack>
      </Stack>
    </Box>
  )
  if (!status) return (
    <Box sx={{ minHeight: '100vh', display: 'grid', placeItems: 'center', bgcolor: 'background.default', p: 3 }}>
      <Stack spacing={2} sx={{ alignItems: 'center' }}>
        <BrandMark/>
        <Stack direction="row" spacing={1.25} sx={{ alignItems: 'center' }}>
          <CircularProgress size={18}/>
          <Typography variant="body2" color="text.secondary">
            {waitingHint || (isRemoteDesktop ? '正在连接远程服务器…' : '正在启动本地媒体服务…')}
          </Typography>
        </Stack>
      </Stack>
    </Box>
  )
  const handleUnlocked = (remembered: boolean, result: AccessLockResult) => {
    setLockNotice('')
    lastActivityRef.current = Date.now()
    if ((result.previousFailedAttempts ?? 0) > 0) {
      const timeStr = formatLocalAttemptTime(result.lastFailedAttemptUtc)
      setFailedAlertMessage(
        timeStr
          ? `安全提醒：自上次解锁以来检测到 ${result.previousFailedAttempts} 次访问密码错误尝试（最近一次：${timeStr}）。`
          : `安全提醒：自上次解锁以来检测到 ${result.previousFailedAttempts} 次访问密码错误尝试。`,
      )
    }
    setStatus(prev => (prev ? {
      ...prev,
      locked: false,
      remembered,
      failedAttemptsSinceLastUnlock: 0,
      lastFailedAttemptUtc: null,
    } : prev))
    window.dispatchEvent(new Event('lmm:access-lock-changed'))
  }

  if (!status.enabled || !status.locked) {
    return (
      <>
        {children}
        <Snackbar
          open={Boolean(failedAlertMessage)}
          autoHideDuration={15000}
          onClose={() => setFailedAlertMessage('')}
          anchorOrigin={{ vertical: 'top', horizontal: 'center' }}
        >
          <Alert severity="warning" variant="filled" onClose={() => setFailedAlertMessage('')} sx={{ maxWidth: 540 }}>
            {failedAlertMessage}
          </Alert>
        </Snackbar>
      </>
    )
  }

  if (status.camouflageEnabled) {
    return (
      <Suspense fallback={
        <Box sx={{ minHeight: '100vh', display: 'grid', placeItems: 'center', bgcolor: 'background.default', p: 3 }}>
          <CircularProgress size={22}/>
        </Box>
      }>
        <CamouflageWorkspace status={status} onUnlocked={handleUnlocked} />
      </Suspense>
    )
  }

  return <AccessLockScreen
    status={status}
    lockNotice={lockNotice}
    onUnlocked={handleUnlocked}
  />
}

function AccessLockScreen({ status, lockNotice, onUnlocked }: { status: AccessLockStatus; lockNotice?: string; onUnlocked: (remembered: boolean, result: AccessLockResult) => void }) {
  const [password, setPassword] = useState('')
  const [remember, setRemember] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [forgot, setForgot] = useState(false)
  const [answer, setAnswer] = useState('')
  const [newPassword, setNewPassword] = useState('')
  const [confirmPassword, setConfirmPassword] = useState('')

  const unlock = async () => {
    if (!password) { setError('请输入访问密码。'); return }
    setBusy(true); setError('')
    try { const res = await accessLock.unlock(password, remember); onUnlocked(remember, res) }
    catch (reason) { setError(reason instanceof Error ? reason.message : '解锁失败。') }
    finally { setBusy(false) }
  }
  const reset = async () => {
    setBusy(true); setError('')
    try { const res = await accessLock.reset(answer, newPassword, confirmPassword); onUnlocked(false, res) }
    catch (reason) { setError(reason instanceof Error ? reason.message : '重置失败。') }
    finally { setBusy(false) }
  }

  return <Box sx={{ minHeight: '100vh', display: 'grid', placeItems: 'center', bgcolor: 'background.default', p: 2 }}>
    <Paper elevation={0} sx={{ width: '100%', maxWidth: 390, p: { xs: 2.5, sm: 3.5 }, border: 1, borderColor: 'divider', borderRadius: 3 }}>
      <Stack spacing={2}>
        <Box sx={{ display: 'flex', alignItems: 'center', gap: 1.2 }}>
          <LockRoundedIcon color="primary"/>
          <Box><Typography variant="h6" sx={{ fontWeight: 800 }}>本地媒体管理器</Typography><Typography variant="caption" color="text.secondary">访问已锁定</Typography></Box>
        </Box>
        {lockNotice && <Alert severity="info">{lockNotice}</Alert>}
        {!forgot ? <>
          <TextField autoFocus fullWidth type="password" label="访问密码" value={password} onChange={event => setPassword(event.target.value)} onKeyDown={event => { if (event.key === 'Enter') void unlock() }} disabled={busy}/>
          <Box>
            <FormControlLabel control={<Checkbox checked={remember} onChange={event => setRemember(event.target.checked)}/>} label="在此设备记住 30 天"/>
            <Typography variant="caption" color="text.secondary" sx={{ display: 'block', pl: 3.75, mt: -0.5 }}>
              {remember
                ? '关闭标签页重开无需重输；若开启「无操作自动锁定」，闲置 30 分钟仍会自动锁定。'
                : '未勾选时，关闭标签页后重新打开需重新输入密码。'}
            </Typography>
          </Box>
          {error && <Alert severity="error">{error}</Alert>}
          {status.retryAfterSeconds ? <Typography variant="caption" color="error.main">请等待 {status.retryAfterSeconds} 秒后重试。</Typography> : null}
          <Button variant="contained" size="large" onClick={() => void unlock()} disabled={busy}>{busy ? '解锁中…' : '解锁'}</Button>
          <Button sx={{ alignSelf: 'center' }} onClick={() => { setForgot(true); setError('') }}>忘记密码？</Button>
        </> : <>
          <Typography variant="body2" color="text.secondary">密保问题：{status.securityQuestion || '未设置'}</Typography>
          <TextField fullWidth label="密保答案" value={answer} onChange={event => setAnswer(event.target.value)} disabled={busy}/>
          <TextField fullWidth type="password" label="新访问密码" value={newPassword} onChange={event => setNewPassword(event.target.value)} disabled={busy}/>
          <TextField fullWidth type="password" label="确认新密码" value={confirmPassword} onChange={event => setConfirmPassword(event.target.value)} disabled={busy}/>
          {error && <Alert severity="error">{error}</Alert>}
          <Button variant="contained" onClick={() => void reset()} disabled={busy}>{busy ? '重置中…' : '重置密码并解锁'}</Button>
          <Button sx={{ alignSelf: 'center' }} onClick={() => { setForgot(false); setError('') }}>返回密码解锁</Button>
        </>}
      </Stack>
    </Paper>
  </Box>
}

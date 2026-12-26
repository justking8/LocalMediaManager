import ContentCopyRoundedIcon from '@mui/icons-material/ContentCopyRounded'
import FolderOpenRoundedIcon from '@mui/icons-material/FolderOpenRounded'
import TaskAltRoundedIcon from '@mui/icons-material/TaskAltRounded'
import { Alert, Box, Button, Dialog, DialogActions, DialogContent, DialogTitle, Stack, Typography } from '@mui/material'
import { useEffect, useRef, useState } from 'react'
import { bridge, LMM_BACKUP_DIR_MIGRATION_EVENT } from '@/services/bridge'
import { clientCapabilities } from '@/services/clientPlatform'
import { desktopPlatform } from '@/services/desktopPlatform'
import { showToast } from '@/services/toast'
import { formatVisiblePath } from '@/services/visiblePath'
import type { BackupDirectoryMigrationStatus } from '@/types/settings'
import { copyTextToClipboard } from '@/utils/clipboard'
import { formatBytes } from '@/utils/format'

function formatMultiPath(raw: string, remoteMode: boolean): string {
  if (!raw) return ''
  return raw
    .split('；')
    .map(part => {
      const trimmed = part.trim()
      if (!trimmed) return ''
      return remoteMode ? (formatVisiblePath(trimmed) || trimmed) : trimmed
    })
    .filter(Boolean)
    .join('；')
}

export function BackupDirectoryMigrationDoneDialog({ bridgeOnline }: { bridgeOnline: boolean }) {
  const [status, setStatus] = useState<BackupDirectoryMigrationStatus>()
  const prevActiveRef = useRef(false)
  const pollTimerRef = useRef<number | undefined>(undefined)

  useEffect(() => {
    if (!bridgeOnline) return
    let disposed = false

    const schedulePoll = (delayMs: number) => {
      if (pollTimerRef.current !== undefined) window.clearTimeout(pollTimerRef.current)
      pollTimerRef.current = window.setTimeout(() => { void refresh() }, delayMs)
    }

    let selfDispatching = false

    const refresh = async () => {
      if (disposed) return
      try {
        const next = await bridge.backupDirectoryMigrationStatus()
        if (disposed) return
        const wasActive = prevActiveRef.current
        prevActiveRef.current = next.active
        setStatus(next)
        if (wasActive !== next.active || next.active) {
          selfDispatching = true
          try {
            window.dispatchEvent(new CustomEvent(LMM_BACKUP_DIR_MIGRATION_EVENT, { detail: next }))
          } finally {
            selfDispatching = false
          }
        }
        if (next.active) {
          schedulePoll(1200)
        }
      } catch {
        // Ignore transient offline errors
      }
    }

    const onEvent = (event: Event) => {
      if (selfDispatching) return
      const detail = (event as CustomEvent<Partial<BackupDirectoryMigrationStatus> | undefined>).detail
      if (detail?.active) {
        prevActiveRef.current = true
        schedulePoll(500)
      }
    }

    window.addEventListener(LMM_BACKUP_DIR_MIGRATION_EVENT, onEvent)
    void refresh()
    return () => {
      disposed = true
      window.removeEventListener(LMM_BACKUP_DIR_MIGRATION_EVENT, onEvent)
      if (pollTimerRef.current !== undefined) {
        window.clearTimeout(pollTimerRef.current)
        pollTimerRef.current = undefined
      }
    }
  }, [bridgeOnline])

  const open = Boolean(
    status
    && !status.active
    && status.state === 'completed'
    && !status.completionAcknowledged
    && status.targetDirectory,
  )

  if (!open || !status) return null

  const capabilities = clientCapabilities()
  const remoteMode = capabilities.isWeb || capabilities.isRemoteServer
  const primaryOldPath = (status.sourceDirectories && status.sourceDirectories.length > 0)
    ? status.sourceDirectories[0]
    : (status.sourceDirectory ?? '')
  const rawOldDisplay = status.sourceDirectory ?? primaryOldPath
  const rawNewPath = status.targetDirectory ?? ''
  const displayOldPath = formatMultiPath(rawOldDisplay, remoteMode)
  const displayNewPath = remoteMode ? (formatVisiblePath(rawNewPath) || rawNewPath) : rawNewPath

  const handleClose = () => {
    const next = { ...status, active: false, completionAcknowledged: true }
    setStatus(next)
    window.dispatchEvent(new CustomEvent(LMM_BACKUP_DIR_MIGRATION_EVENT, { detail: next }))
    void bridge.acknowledgeBackupDirectoryMigration().catch(() => undefined)
  }

  const handleOpenOldFolder = async () => {
    try {
      await desktopPlatform.openDirectory(primaryOldPath)
    } catch (reason) {
      showToast({ severity: 'error', message: reason instanceof Error ? reason.message : '无法打开旧目录，请手动前往查看。' })
    }
  }

  const handleCopyOldPath = async () => {
    const ok = await copyTextToClipboard(displayOldPath || rawOldDisplay)
    showToast({
      severity: ok ? 'success' : 'warning',
      message: ok ? '已复制旧目录路径到剪贴板' : '复制失败，请手动选中上方路径复制',
    })
  }

  const hasOldBackups = status.oldBackupBytes > 0

  return (
    <Dialog open={open} onClose={handleClose} fullWidth maxWidth="sm">
      <DialogTitle sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
        <TaskAltRoundedIcon color="success" />
        <span>备份目录迁移已完成</span>
      </DialogTitle>
      <DialogContent dividers>
        <Stack spacing={1.5}>
          <Alert severity="success">
            {status.copiedFiles > 0 ? (
              <>
                已完成已有备份的流式 SHA-256 校验复制并切换备份目录：共校验复制 <strong>{status.copiedFiles}</strong> 个备份文件
                （{formatBytes(status.copiedBytes, { empty: '0 B', decimals: 1 })}）
                {status.skippedExistingFiles > 0 ? `，另有 ${status.skippedExistingFiles} 个相同备份已存在` : ''}。
              </>
            ) : status.skippedExistingFiles > 0 ? (
              <>
                新备份目录已包含全部 <strong>{status.skippedExistingFiles}</strong> 个校验一致的备份文件，后续备份将直接写入新目录。
              </>
            ) : (
              <>
                已切换备份目录（旧目录中暂无已有 .zip 备份需要复制），后续手动与自动备份将直接写入新目录。
              </>
            )}
          </Alert>
          <Box sx={{ p: 1.5, borderRadius: 2, border: 1, borderColor: 'divider', bgcolor: 'action.hover' }}>
            <Stack spacing={0.75}>
              <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>
                <strong>新备份目录：</strong>{displayNewPath}
              </Typography>
              {displayOldPath && (
                <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>
                  <strong>旧备份目录：</strong>{displayOldPath}
                </Typography>
              )}
              {hasOldBackups && (
                <Typography variant="body2" color="warning.main" sx={{ fontWeight: 600 }}>
                  旧目录备份文件当前仍占用磁盘空间：{formatBytes(status.oldBackupBytes, { decimals: 1 })}
                </Typography>
              )}
            </Stack>
          </Box>
          {hasOldBackups && (
            <Alert severity="info">
              为防止误删，系统<strong>未自动删除</strong>旧目录中的原 .zip 备份。确认新目录备份正常后，可手动删除旧目录中的旧备份释放空间。
            </Alert>
          )}
        </Stack>
      </DialogContent>
      <DialogActions sx={{ px: 2.5, py: 1.5, flexWrap: 'wrap', gap: 1 }}>
        {capabilities.canOpenLocalFolder && primaryOldPath && (
          <Button variant="outlined" startIcon={<FolderOpenRoundedIcon fontSize="small" />} onClick={() => void handleOpenOldFolder()}>
            打开旧目录
          </Button>
        )}
        {displayOldPath && (
          <Button variant="outlined" startIcon={<ContentCopyRoundedIcon fontSize="small" />} onClick={() => void handleCopyOldPath()}>
            复制旧目录路径
          </Button>
        )}
        <Button variant="contained" onClick={handleClose}>
          知道了
        </Button>
      </DialogActions>
    </Dialog>
  )
}

import ContentCopyRoundedIcon from '@mui/icons-material/ContentCopyRounded'
import FolderOpenRoundedIcon from '@mui/icons-material/FolderOpenRounded'
import TaskAltRoundedIcon from '@mui/icons-material/TaskAltRounded'
import { Alert, Box, Button, Dialog, DialogActions, DialogContent, DialogTitle, Stack, Typography } from '@mui/material'
import { useEffect, useRef, useState } from 'react'
import { bridge, LMM_MEDIA_ROOT_MIGRATION_EVENT } from '@/services/bridge'
import { clientCapabilities } from '@/services/clientPlatform'
import { desktopPlatform } from '@/services/desktopPlatform'
import { showToast } from '@/services/toast'
import { formatVisiblePath } from '@/services/visiblePath'
import type { MediaStorageRootMigrationStatus } from '@/types/settings'
import { copyTextToClipboard } from '@/utils/clipboard'
import { formatBytes } from '@/utils/format'

export function MediaStorageMigrationDoneDialog({ bridgeOnline }: { bridgeOnline: boolean }) {
  const [status, setStatus] = useState<MediaStorageRootMigrationStatus>()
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
        const next = await bridge.mediaStorageMigrationStatus()
        if (disposed) return
        const wasActive = prevActiveRef.current
        prevActiveRef.current = next.active
        setStatus(next)
        if (wasActive !== next.active || next.active) {
          selfDispatching = true
          try {
            window.dispatchEvent(new CustomEvent(LMM_MEDIA_ROOT_MIGRATION_EVENT, { detail: next }))
          } finally {
            selfDispatching = false
          }
        }
        if (next.active) {
          schedulePoll(2000)
        }
      } catch {
        // Ignore transient offline errors
      }
    }

    const onEvent = (event: Event) => {
      if (selfDispatching) return
      const detail = (event as CustomEvent<Partial<MediaStorageRootMigrationStatus> | undefined>).detail
      if (detail?.active) {
        prevActiveRef.current = true
        schedulePoll(600)
      }
    }

    window.addEventListener(LMM_MEDIA_ROOT_MIGRATION_EVENT, onEvent)
    void refresh()
    return () => {
      disposed = true
      window.removeEventListener(LMM_MEDIA_ROOT_MIGRATION_EVENT, onEvent)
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
    && status.sourceRootPath
    && status.targetRootPath,
  )

  if (!open || !status) return null

  const capabilities = clientCapabilities()
  const remoteMode = capabilities.isWeb || capabilities.isRemoteServer
  const rawOldPath = status.sourceRootPath ?? ''
  const rawNewPath = status.targetRootPath ?? ''
  const displayOldPath = remoteMode ? (formatVisiblePath(rawOldPath) || rawOldPath) : rawOldPath
  const displayNewPath = remoteMode ? (formatVisiblePath(rawNewPath) || rawNewPath) : rawNewPath

  const handleClose = () => {
    setStatus(current => current ? { ...current, completionAcknowledged: true } : current)
    void bridge.acknowledgeMediaStorageMigration().catch(() => undefined)
  }

  const handleOpenOldFolder = async () => {
    try {
      await desktopPlatform.openDirectory(rawOldPath)
    } catch (reason) {
      showToast({ severity: 'error', message: reason instanceof Error ? reason.message : '无法打开旧目录，请手动前往查看。' })
    }
  }

  const handleCopyOldPath = async () => {
    const ok = await copyTextToClipboard(displayOldPath)
    showToast({
      severity: ok ? 'success' : 'warning',
      message: ok ? '已复制旧目录路径到剪贴板' : '复制失败，请手动选中上方路径复制',
    })
  }

  return (
    <Dialog open={open} onClose={handleClose} fullWidth maxWidth="sm">
      <DialogTitle sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
        <TaskAltRoundedIcon color="success" />
        <span>媒体资源根目录迁移已完成</span>
      </DialogTitle>
      <DialogContent dividers>
        <Stack spacing={1.5}>
          <Alert severity="success">
            已完成全部文件的流式 SHA-256 校验与目录切换：共校验复制 <strong>{status.copiedFiles}</strong> 个文件
            （{formatBytes(status.copiedBytes, { empty: '0 B', decimals: 1 })}）
            {status.skippedMissingFiles > 0 ? `，跳过 ${status.skippedMissingFiles} 条已失效记录` : ''}。
          </Alert>
          <Box sx={{ p: 1.5, borderRadius: 2, border: 1, borderColor: 'divider', bgcolor: 'action.hover' }}>
            <Stack spacing={0.75}>
              <Typography variant="body2">
                <strong>新目录：</strong>{displayNewPath}
              </Typography>
              <Typography variant="body2">
                <strong>旧目录：</strong>{displayOldPath}
              </Typography>
              {typeof status.oldDirectoryBytes === 'number' && status.oldDirectoryBytes > 0 && (
                <Typography variant="body2" color="warning.main" sx={{ fontWeight: 600 }}>
                  旧目录当前仍占用磁盘空间：{formatBytes(status.oldDirectoryBytes, { decimals: 1 })}
                </Typography>
              )}
            </Stack>
          </Box>
          <Alert severity="info">
            为防止丢图，系统<strong>未自动删除</strong>旧目录中的原文件。请先回到影片墙确认海报、剧照与字幕显示正常，确认无误后再手动删除旧目录释放空间。
          </Alert>
        </Stack>
      </DialogContent>
      <DialogActions sx={{ px: 2.5, py: 1.5, flexWrap: 'wrap', gap: 1 }}>
        {capabilities.canOpenLocalFolder && rawOldPath && (
          <Button variant="outlined" startIcon={<FolderOpenRoundedIcon fontSize="small" />} onClick={() => void handleOpenOldFolder()}>
            打开旧目录
          </Button>
        )}
        <Button variant="outlined" startIcon={<ContentCopyRoundedIcon fontSize="small" />} onClick={() => void handleCopyOldPath()}>
          复制旧目录路径
        </Button>
        <Button variant="contained" onClick={handleClose}>
          知道了
        </Button>
      </DialogActions>
    </Dialog>
  )
}

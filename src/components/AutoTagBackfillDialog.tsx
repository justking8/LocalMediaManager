import ArrowBackRoundedIcon from '@mui/icons-material/ArrowBackRounded'
import AutoAwesomeRoundedIcon from '@mui/icons-material/AutoAwesomeRounded'
import CloseRoundedIcon from '@mui/icons-material/CloseRounded'
import InfoOutlinedIcon from '@mui/icons-material/InfoOutlined'
import LocalOfferRoundedIcon from '@mui/icons-material/LocalOfferRounded'
import MenuBookOutlinedIcon from '@mui/icons-material/MenuBookOutlined'
import ShieldOutlinedIcon from '@mui/icons-material/ShieldOutlined'
import { Box, Button, Chip, CircularProgress, Dialog, DialogActions, DialogContent, IconButton, Stack, Typography } from '@mui/material'
import { alpha, type Theme } from '@mui/material/styles'
import { useEffect, useState } from 'react'
import {
  AUTO_TAG_DETAIL_SECTIONS,
  AUTO_TAG_DIALOG_SUBTITLE,
  AUTO_TAG_RULE_CARDS,
  type AutoTagRuleCardSpec,
} from '../data/autoTagRulesCopy'

interface AutoTagBackfillDialogProps {
  open: boolean
  running: boolean
  onClose: () => void
  onConfirm: () => void
}

function toneColor(theme: Theme, tone: AutoTagRuleCardSpec['tone']): string {
  return theme.palette[tone].main
}

export function AutoTagBackfillDialog({ open, running, onClose, onConfirm }: AutoTagBackfillDialogProps) {
  const [showDetails, setShowDetails] = useState(false)

  useEffect(() => {
    if (!open) setShowDetails(false)
  }, [open])

  const openGuideRules = () => {
    if (running) return
    onClose()
    window.location.hash = '#/guide?q=' + encodeURIComponent('后缀补全')
  }

  return (
    <Dialog
      open={open}
      onClose={() => { if (!running) onClose() }}
      fullWidth
      maxWidth="sm"
      slotProps={{
        paper: {
          sx: { borderRadius: 3, overflow: 'hidden' },
        },
      }}
    >
      <Box sx={{ px: 2.75, pt: 2.5, pb: 1.75, display: 'flex', alignItems: 'flex-start', gap: 1.5, borderBottom: 1, borderColor: 'divider' }}>
        <Box
          sx={(theme) => ({
            width: 40,
            height: 40,
            borderRadius: 2.5,
            display: 'grid',
            placeItems: 'center',
            flexShrink: 0,
            background: `linear-gradient(135deg, ${theme.palette.primary.main}, ${theme.palette.secondary.main})`,
            color: theme.palette.common.white,
            boxShadow: `0 6px 14px ${alpha(theme.palette.primary.main, 0.28)}`,
          })}
        >
          <LocalOfferRoundedIcon sx={{ fontSize: 20 }}/>
        </Box>
        <Box sx={{ flex: 1, minWidth: 0 }}>
          {showDetails
            ? <Typography variant="h6" sx={{ fontWeight: 800, lineHeight: 1.25 }}>自定义标签自动识别 · 详细规则</Typography>
            : <Typography variant="h6" sx={{ fontWeight: 800, lineHeight: 1.25 }}>补全自定义标签</Typography>}
          <Typography variant="body2" color="text.secondary" sx={{ mt: 0.45 }}>
            {showDetails
              ? '完整说明「有码 / 无码 / AI-破解 / 字幕」的判定条件、互斥优先级与用户手工覆盖保护。'
              : AUTO_TAG_DIALOG_SUBTITLE}
          </Typography>
        </Box>
        <IconButton size="small" aria-label="关闭弹窗" disabled={running} onClick={onClose} sx={{ mt: -0.5, mr: -0.5 }}>
          <CloseRoundedIcon fontSize="small"/>
        </IconButton>
      </Box>

      <DialogContent sx={{ px: 2.75, py: 2.25 }}>
        {showDetails ? (
          <Stack spacing={1.35}>
            {AUTO_TAG_DETAIL_SECTIONS.map((section) => (
              <Box
                key={section.id}
                sx={(theme) => ({
                  p: 1.4,
                  borderRadius: 2,
                  border: 1,
                  borderColor: alpha(toneColor(theme, section.tone), 0.28),
                  bgcolor: alpha(toneColor(theme, section.tone), theme.palette.mode === 'dark' ? 0.08 : 0.045),
                })}
              >
                <Typography
                  variant="subtitle2"
                  sx={(theme) => ({
                    fontWeight: 800,
                    mb: 0.75,
                    color: theme.palette.mode === 'dark' ? theme.palette[section.tone].light : theme.palette[section.tone].dark,
                  })}
                >
                  {section.title}
                </Typography>
                <Stack component="ul" spacing={0.55} sx={{ m: 0, pl: 2.1 }}>
                  {section.points.map((point) => (
                    <Typography key={point} component="li" variant="caption" color="text.secondary" sx={{ lineHeight: 1.55 }}>
                      {point}
                    </Typography>
                  ))}
                </Stack>
              </Box>
            ))}
          </Stack>
        ) : (
          <Stack spacing={1.75}>
            <Box sx={{ display: 'grid', gridTemplateColumns: { xs: '1fr', sm: 'repeat(2, minmax(0, 1fr))' }, gap: 1.25 }}>
              {AUTO_TAG_RULE_CARDS.map((rule) => (
                <Box
                  key={rule.title}
                  sx={(theme) => ({
                    p: 1.5,
                    borderRadius: 2,
                    border: 1,
                    borderColor: 'divider',
                    bgcolor: alpha(toneColor(theme, rule.tone), theme.palette.mode === 'dark' ? 0.08 : 0.045),
                    display: 'flex',
                    flexDirection: 'column',
                    gap: 0.85,
                  })}
                >
                  <Box sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 0.75 }}>
                    <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center', minWidth: 0 }}>
                      <Box
                        aria-hidden="true"
                        sx={(theme) => ({
                          width: 8,
                          height: 8,
                          borderRadius: '50%',
                          bgcolor: toneColor(theme, rule.tone),
                          flexShrink: 0,
                        })}
                      />
                      <Typography variant="subtitle2" sx={{ fontWeight: 800 }}>{rule.title}</Typography>
                      {rule.hasDetailAction && (
                        <Chip
                          size="small"
                          clickable
                          icon={<InfoOutlinedIcon sx={{ fontSize: '14px !important' }}/>}
                          label="说明"
                          onClick={() => setShowDetails(true)}
                          sx={(theme) => ({
                            height: 21,
                            fontSize: '0.7rem',
                            fontWeight: 700,
                            bgcolor: alpha(theme.palette.primary.main, theme.palette.mode === 'dark' ? 0.24 : 0.14),
                            color: theme.palette.mode === 'dark' ? theme.palette.primary.light : theme.palette.primary.dark,
                            border: 1,
                            borderColor: alpha(theme.palette.primary.main, 0.42),
                            '& .MuiChip-icon': { color: 'inherit', ml: 0.5 },
                            '& .MuiChip-label': { px: 0.65 },
                            '&:hover': {
                              bgcolor: alpha(theme.palette.primary.main, theme.palette.mode === 'dark' ? 0.34 : 0.22),
                            },
                          })}
                        />
                      )}
                    </Stack>
                    <Chip size="small" variant="outlined" label={`分类：${rule.category}`} sx={{ height: 21, fontSize: '0.7rem' }}/>
                  </Box>
                  <Box sx={{ display: 'flex', flexWrap: 'wrap', gap: 0.5 }}>
                    {rule.highlightedToken && (
                      <Box
                        component="span"
                        sx={(theme) => ({
                          px: 0.85,
                          py: 0.2,
                          borderRadius: 1,
                          fontFamily: 'ui-monospace, Consolas, monospace',
                          fontSize: '0.72rem',
                          fontWeight: 700,
                          bgcolor: alpha(toneColor(theme, rule.tone), theme.palette.mode === 'dark' ? 0.25 : 0.14),
                          color: theme.palette.mode === 'dark' ? theme.palette[rule.tone].light : theme.palette[rule.tone].dark,
                          border: 1,
                          borderColor: alpha(toneColor(theme, rule.tone), 0.35),
                        })}
                      >
                        {rule.highlightedToken}
                      </Box>
                    )}
                    {rule.tokens.map((token) => (
                      <Box
                        key={token}
                        component="span"
                        sx={{
                          px: 0.75,
                          py: 0.2,
                          borderRadius: 1,
                          fontFamily: token.startsWith('-') || /^[A-Z0-9._-]+$/.test(token) ? 'ui-monospace, Consolas, monospace' : 'inherit',
                          fontSize: '0.72rem',
                          fontWeight: 600,
                          bgcolor: 'action.hover',
                          color: 'text.primary',
                        }}
                      >
                        {token}
                      </Box>
                    ))}
                  </Box>
                  <Typography variant="caption" color="text.secondary" sx={{ lineHeight: 1.45 }}>
                    {rule.description}
                  </Typography>
                </Box>
              ))}
            </Box>

            <Box
              sx={(theme) => ({
                px: 1.5,
                py: 1.15,
                borderRadius: 2,
                border: 1,
                borderColor: alpha(theme.palette.primary.main, 0.28),
                bgcolor: alpha(theme.palette.primary.main, theme.palette.mode === 'dark' ? 0.12 : 0.06),
                display: 'flex',
                alignItems: 'flex-start',
                gap: 1,
              })}
            >
              <ShieldOutlinedIcon color="primary" sx={{ fontSize: 18, mt: '1px', flexShrink: 0 }}/>
              <Typography variant="caption" color="text.secondary" sx={{ lineHeight: 1.5 }}>
                <strong>安全保障：</strong>仅追加自定义标签，不改名或移动任何视频文件、不触碰星级评分；你曾手动删除过的标签会被纠错记忆跳过，不会重复打回。
              </Typography>
            </Box>
          </Stack>
        )}
      </DialogContent>

      <DialogActions sx={{ px: 2.75, py: 1.75, borderTop: 1, borderColor: 'divider', bgcolor: 'background.default', gap: 1, justifyContent: 'space-between' }}>
        <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.75 }}>
          {showDetails ? (
            <>
              <Button size="small" startIcon={<ArrowBackRoundedIcon/>} onClick={() => setShowDetails(false)}>
                返回概览
              </Button>
              <Button size="small" color="primary" startIcon={<MenuBookOutlinedIcon/>} disabled={running} onClick={openGuideRules}>
                前往内置指南
              </Button>
            </>
          ) : (
            <Button
              size="small"
              color="primary"
              startIcon={<InfoOutlinedIcon/>}
              onClick={() => setShowDetails(true)}
            >
              详细判定说明
            </Button>
          )}
        </Box>
        <Box sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
          <Button onClick={onClose} disabled={running}>取消</Button>
          <Button
            variant="contained"
            startIcon={running ? <CircularProgress size={16} color="inherit"/> : <AutoAwesomeRoundedIcon/>}
            disabled={running}
            onClick={onConfirm}
          >
            {running ? '正在识别补全…' : '开始自动识别'}
          </Button>
        </Box>
      </DialogActions>
    </Dialog>
  )
}

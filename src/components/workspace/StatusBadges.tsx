import { Chip, Tooltip } from '@mui/material'
import { formatTaskStatusLabel } from '@/utils/taskStatusLabel'

export type StatusTone = 'success' | 'warning' | 'error' | 'info' | 'neutral'

const color = (tone: StatusTone) => tone === 'neutral' ? 'default' : tone

export function StatusBadge({ label, tone = 'neutral', title }: { label: string; tone?: StatusTone; title?: string }) {
  const chip = <Chip size="small" variant="outlined" color={color(tone)} label={label}/>
  return title ? <Tooltip title={title}>{chip}</Tooltip> : chip
}

export function TaskStatusBadge({ status }: { status: string }) {
  const tone: StatusTone = status === 'Completed' ? 'success' : ['CompletedWithErrors', 'CompletedWithWarnings', 'NoResult', 'Blocked', 'Cancelling'].includes(status) ? 'warning' : status === 'Failed' ? 'error' : status === 'Cancelled' ? 'neutral' : 'info'
  return <StatusBadge label={formatTaskStatusLabel(status)} tone={tone}/>
}

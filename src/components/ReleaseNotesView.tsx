import ExpandMoreRoundedIcon from '@mui/icons-material/ExpandMoreRounded'
import {
  Accordion,
  AccordionDetails,
  AccordionSummary,
  Alert,
  Box,
  Divider,
  Link,
  Stack,
  Table,
  TableBody,
  TableCell,
  TableContainer,
  TableHead,
  TableRow,
  Typography,
} from '@mui/material'
import { alpha } from '@mui/material/styles'
import { Fragment, type ReactNode } from 'react'
import { openExternalUrl } from '@/services/updateCheck'

type AlertTone = 'info' | 'warning' | 'error' | 'success'

type MdBlock =
  | { kind: 'heading'; level: number; text: string }
  | { kind: 'alert'; tone: AlertTone; title: string; lines: string[] }
  | { kind: 'quote'; lines: string[] }
  | { kind: 'table'; headers: string[]; rows: string[][] }
  | { kind: 'list'; items: string[] }
  | { kind: 'details'; summary: string; body: string }
  | { kind: 'hr' }
  | { kind: 'paragraph'; text: string }

const ALERT_MAP: Record<string, { tone: AlertTone; title: string }> = {
  IMPORTANT: { tone: 'info', title: '重要提示' },
  NOTE: { tone: 'info', title: '说明' },
  TIP: { tone: 'success', title: '提示' },
  WARNING: { tone: 'warning', title: '注意' },
  CAUTION: { tone: 'error', title: '警告' },
}

function splitTableCells(line: string): string[] {
  const trimmed = line.trim().replace(/^\|/, '').replace(/\|$/, '')
  const cells: string[] = []
  let current = ''
  for (let i = 0; i < trimmed.length; i++) {
    const ch = trimmed[i]
    if (ch === '\\' && trimmed[i + 1] === '|') {
      current += '|'
      i++
      continue
    }
    if (ch === '|') {
      cells.push(current.trim())
      current = ''
    } else {
      current += ch
    }
  }
  cells.push(current.trim())
  return cells
}

function isTableSeparator(line: string): boolean {
  const trimmed = line.trim()
  if (!trimmed.includes('|') || !trimmed.includes('-')) return false
  const cells = splitTableCells(trimmed)
  return cells.length > 0 && cells.every(cell => /^:?-{2,}:?$/.test(cell))
}

export function parseReleaseMarkdown(markdown: string): MdBlock[] {
  const normalized = markdown.replace(/\r\n/g, '\n').trim()
  if (!normalized) return []
  const lines = normalized.split('\n')
  const blocks: MdBlock[] = []
  let i = 0

  while (i < lines.length) {
    const raw = lines[i]
    const trimmed = raw.trim()
    if (!trimmed) {
      i++
      continue
    }

    // Collapsible <details> block
    if (/^<details\b[^>]*>/i.test(trimmed)) {
      let summary = '查看详情'
      const bodyLines: string[] = []
      const inlineSummary = trimmed.match(/<summary[^>]*>([\s\S]*?)<\/summary>/i)
      if (inlineSummary) {
        summary = inlineSummary[1].replace(/<[^>]+>/g, '').trim() || summary
      }
      i++
      while (i < lines.length && !/^<\/details>/i.test(lines[i].trim())) {
        const cur = lines[i].trim()
        const sumMatch = cur.match(/^<summary[^>]*>([\s\S]*?)<\/summary>$/i)
        if (sumMatch) {
          summary = sumMatch[1].replace(/<[^>]+>/g, '').trim() || summary
        } else {
          bodyLines.push(lines[i])
        }
        i++
      }
      if (i < lines.length && /^<\/details>/i.test(lines[i].trim())) i++
      blocks.push({ kind: 'details', summary, body: bodyLines.join('\n').trim() })
      continue
    }

    // Horizontal rule
    if (/^(-{3,}|\*{3,}|_{3,})$/.test(trimmed)) {
      blocks.push({ kind: 'hr' })
      i++
      continue
    }

    // Headings
    const headingMatch = trimmed.match(/^(#{1,4})\s+(.+)$/)
    if (headingMatch) {
      blocks.push({ kind: 'heading', level: headingMatch[1].length, text: headingMatch[2].trim() })
      i++
      continue
    }

    // GitHub Alert / Blockquote
    if (trimmed.startsWith('>')) {
      const quoteLines: string[] = []
      while (i < lines.length && lines[i].trim().startsWith('>')) {
        quoteLines.push(lines[i].trim().replace(/^>\s?/, ''))
        i++
      }
      const alertHeader = quoteLines[0]?.match(/^\[!(IMPORTANT|NOTE|TIP|WARNING|CAUTION)\]$/i)
      if (alertHeader) {
        const meta = ALERT_MAP[alertHeader[1].toUpperCase()] ?? { tone: 'info' as AlertTone, title: '提示' }
        blocks.push({ kind: 'alert', tone: meta.tone, title: meta.title, lines: quoteLines.slice(1).filter(Boolean) })
      } else {
        blocks.push({ kind: 'quote', lines: quoteLines.filter(Boolean) })
      }
      continue
    }

    // Markdown table
    if (trimmed.includes('|') && i + 1 < lines.length && isTableSeparator(lines[i + 1])) {
      const headers = splitTableCells(trimmed)
      i += 2
      const rows: string[][] = []
      while (i < lines.length && lines[i].trim().includes('|') && !lines[i].trim().startsWith('#')) {
        rows.push(splitTableCells(lines[i]))
        i++
      }
      blocks.push({ kind: 'table', headers, rows })
      continue
    }

    // Unordered list
    if (/^[-*•]\s+/.test(trimmed)) {
      const items: string[] = []
      while (i < lines.length && /^[-*•]\s+/.test(lines[i].trim())) {
        items.push(lines[i].trim().replace(/^[-*•]\s+/, ''))
        i++
      }
      blocks.push({ kind: 'list', items })
      continue
    }

    // Paragraph (join contiguous non-special lines)
    const paraLines: string[] = [trimmed]
    i++
    while (i < lines.length) {
      const next = lines[i].trim()
      if (
        !next
        || /^(#{1,4})\s+/.test(next)
        || next.startsWith('>')
        || /^[-*•]\s+/.test(next)
        || /^<details\b/i.test(next)
        || /^(-{3,}|\*{3,}|_{3,})$/.test(next)
        || (next.includes('|') && i + 1 < lines.length && isTableSeparator(lines[i + 1]))
      ) {
        break
      }
      paraLines.push(next)
      i++
    }
    blocks.push({ kind: 'paragraph', text: paraLines.join(' ') })
  }

  return blocks
}

function isSafeHttpUrl(url: string): boolean {
  return /^https?:\/\//i.test(url.trim())
}

function renderInline(text: string, keyPrefix: string): ReactNode[] {
  // Handle <br> / <br/> splits first
  const segments = text.split(/<br\s*\/?>/gi)
  if (segments.length > 1) {
    const result: ReactNode[] = []
    segments.forEach((seg, idx) => {
      if (idx > 0) result.push(<br key={`${keyPrefix}-br-${idx}`}/>)
      result.push(...renderInlineTokens(seg, `${keyPrefix}-s${idx}`))
    })
    return result
  }
  return renderInlineTokens(text, keyPrefix)
}

function renderInlineTokens(text: string, keyPrefix: string): ReactNode[] {
  const pattern = /(\*\*[^*]+\*\*|`[^`]+`|<kbd>[^<]+<\/kbd>|\[[^\]]+\]\([^)]+\))/gi
  const nodes: ReactNode[] = []
  let lastIndex = 0
  let tokenIdx = 0
  let match: RegExpExecArray | null

  while ((match = pattern.exec(text)) !== null) {
    if (match.index > lastIndex) {
      nodes.push(text.slice(lastIndex, match.index))
    }
    const token = match[0]
    const key = `${keyPrefix}-${tokenIdx++}`

    if (token.startsWith('**') && token.endsWith('**')) {
      nodes.push(
        <Box component="strong" key={key} sx={{ fontWeight: 700, color: 'text.primary' }}>
          {renderInlineTokens(token.slice(2, -2), `${key}-b`)}
        </Box>,
      )
    } else if (token.startsWith('`') && token.endsWith('`')) {
      nodes.push(
        <Box
          component="code"
          key={key}
          sx={{
            px: 0.6,
            py: 0.1,
            mx: 0.2,
            borderRadius: 0.75,
            fontSize: '0.82em',
            fontFamily: 'ui-monospace, SFMono-Regular, Menlo, Consolas, monospace',
            bgcolor: theme => alpha(theme.palette.text.primary, theme.palette.mode === 'dark' ? 0.1 : 0.06),
            color: 'text.primary',
            wordBreak: 'break-all',
          }}
        >
          {token.slice(1, -1)}
        </Box>,
      )
    } else if (/^<kbd>/i.test(token)) {
      const inner = token.replace(/^<kbd>/i, '').replace(/<\/kbd>$/i, '')
      nodes.push(
        <Box
          component="kbd"
          key={key}
          sx={{
            display: 'inline-block',
            px: 0.7,
            py: 0.1,
            mx: 0.2,
            borderRadius: 0.85,
            border: 1,
            borderColor: 'divider',
            bgcolor: theme => alpha(theme.palette.text.primary, theme.palette.mode === 'dark' ? 0.09 : 0.045),
            boxShadow: theme => `inset 0 -1px 0 ${alpha(theme.palette.text.primary, 0.18)}`,
            fontSize: '0.8em',
            fontWeight: 600,
            lineHeight: 1.45,
            fontFamily: 'inherit',
            color: 'text.primary',
            verticalAlign: 'baseline',
          }}
        >
          {inner}
        </Box>,
      )
    } else {
      const linkMatch = token.match(/^\[([^\]]+)\]\(([^)]+)\)$/)
      if (linkMatch && isSafeHttpUrl(linkMatch[2])) {
        const [, label, href] = linkMatch
        nodes.push(
          <Link
            key={key}
            href={href}
            underline="hover"
            onClick={event => {
              event.preventDefault()
              void openExternalUrl(href)
            }}
            sx={{ fontWeight: 600, cursor: 'pointer' }}
          >
            {label}
          </Link>,
        )
      } else {
        nodes.push(token)
      }
    }
    lastIndex = match.index + token.length
  }

  if (lastIndex < text.length) {
    nodes.push(text.slice(lastIndex))
  }
  return nodes
}

function ReleaseNotesBlocks({ blocks, prefix }: { blocks: MdBlock[]; prefix: string }) {
  return (
    <Stack spacing={1.35}>
      {blocks.map((block, index) => {
        const key = `${prefix}-${index}`
        switch (block.kind) {
          case 'heading':
            return (
              <Typography
                key={key}
                variant={block.level <= 2 ? 'subtitle1' : 'subtitle2'}
                sx={{
                  fontWeight: 800,
                  pt: index > 0 ? 0.5 : 0,
                  color: 'text.primary',
                  letterSpacing: '-0.01em',
                }}
              >
                {renderInline(block.text, key)}
              </Typography>
            )
          case 'alert':
            return (
              <Alert key={key} severity={block.tone} variant="outlined" sx={{ py: 0.75, borderRadius: 1.75 }}>
                <Typography variant="caption" sx={{ fontWeight: 800, display: 'block', mb: 0.25 }}>
                  {block.title}
                </Typography>
                <Typography variant="body2" sx={{ lineHeight: 1.6 }}>
                  {block.lines.map((line, lIdx) => (
                    <Fragment key={`${key}-l-${lIdx}`}>
                      {lIdx > 0 && <br/>}
                      {renderInline(line, `${key}-l-${lIdx}`)}
                    </Fragment>
                  ))}
                </Typography>
              </Alert>
            )
          case 'quote':
            return (
              <Box
                key={key}
                sx={{
                  pl: 1.5,
                  py: 0.5,
                  borderLeft: 3,
                  borderColor: 'primary.main',
                  color: 'text.secondary',
                }}
              >
                <Typography variant="body2" sx={{ lineHeight: 1.65 }}>
                  {block.lines.map((line, lIdx) => (
                    <Fragment key={`${key}-q-${lIdx}`}>
                      {lIdx > 0 && <br/>}
                      {renderInline(line, `${key}-q-${lIdx}`)}
                    </Fragment>
                  ))}
                </Typography>
              </Box>
            )
          case 'table':
            return (
              <TableContainer
                key={key}
                sx={{
                  border: 1,
                  borderColor: 'divider',
                  borderRadius: 1.75,
                  overflowX: 'auto',
                }}
              >
                <Table size="small" sx={{ minWidth: 420 }}>
                  <TableHead>
                    <TableRow
                      sx={{
                        bgcolor: theme => alpha(theme.palette.text.primary, theme.palette.mode === 'dark' ? 0.06 : 0.035),
                      }}
                    >
                      {block.headers.map((header, hIdx) => (
                        <TableCell key={`${key}-h-${hIdx}`} sx={{ fontWeight: 700, fontSize: '0.78rem', py: 0.85, whiteSpace: 'nowrap' }}>
                          {renderInline(header, `${key}-h-${hIdx}`)}
                        </TableCell>
                      ))}
                    </TableRow>
                  </TableHead>
                  <TableBody>
                    {block.rows.map((row, rIdx) => (
                      <TableRow key={`${key}-r-${rIdx}`} sx={{ '&:last-child td': { borderBottom: 0 } }}>
                        {block.headers.map((_, cIdx) => (
                          <TableCell
                            key={`${key}-r-${rIdx}-c-${cIdx}`}
                            sx={{ fontSize: '0.8rem', lineHeight: 1.6, py: 0.85, verticalAlign: 'top' }}
                          >
                            {renderInline(row[cIdx] ?? '', `${key}-r-${rIdx}-c-${cIdx}`)}
                          </TableCell>
                        ))}
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </TableContainer>
            )
          case 'list':
            return (
              <Box component="ul" key={key} sx={{ m: 0, pl: 2.25, display: 'grid', gap: 0.65 }}>
                {block.items.map((item, iIdx) => (
                  <Box component="li" key={`${key}-i-${iIdx}`} sx={{ color: 'text.secondary', '&::marker': { color: 'primary.main' } }}>
                    <Typography variant="body2" component="span" sx={{ color: 'text.primary', lineHeight: 1.65 }}>
                      {renderInline(item, `${key}-i-${iIdx}`)}
                    </Typography>
                  </Box>
                ))}
              </Box>
            )
          case 'details':
            return (
              <Accordion
                key={key}
                disableGutters
                elevation={0}
                sx={{
                  border: 1,
                  borderColor: 'divider',
                  borderRadius: '10px !important',
                  bgcolor: 'transparent',
                  '&::before': { display: 'none' },
                }}
              >
                <AccordionSummary
                  expandIcon={<ExpandMoreRoundedIcon fontSize="small"/>}
                  sx={{ minHeight: 40, px: 1.5, '& .MuiAccordionSummary-content': { my: 0.75 } }}
                >
                  <Typography variant="body2" sx={{ fontWeight: 700 }}>
                    {block.summary}
                  </Typography>
                </AccordionSummary>
                <AccordionDetails sx={{ pt: 0, px: 1.5, pb: 1.5 }}>
                  <ReleaseNotesBlocks blocks={parseReleaseMarkdown(block.body)} prefix={`${key}-d`} />
                </AccordionDetails>
              </Accordion>
            )
          case 'hr':
            return <Divider key={key} sx={{ my: 0.5 }}/>
          case 'paragraph':
            return (
              <Typography key={key} variant="body2" sx={{ lineHeight: 1.7, color: 'text.primary' }}>
                {renderInline(block.text, key)}
              </Typography>
            )
        }
      })}
    </Stack>
  )
}

export function ReleaseNotesView({
  markdown,
  maxHeight = 420,
}: {
  markdown: string
  maxHeight?: number | string
}) {
  const blocks = parseReleaseMarkdown(markdown)
  if (!blocks.length) return null
  return (
    <Box
      sx={{
        p: { xs: 1.5, sm: 2 },
        borderRadius: 2,
        border: 1,
        borderColor: 'divider',
        bgcolor: theme => alpha(theme.palette.background.paper, theme.palette.mode === 'dark' ? 0.5 : 0.85),
        maxHeight,
        overflowY: 'auto',
      }}
    >
      <ReleaseNotesBlocks blocks={blocks} prefix="rn" />
    </Box>
  )
}

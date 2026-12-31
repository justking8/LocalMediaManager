import ChevronLeftRoundedIcon from '@mui/icons-material/ChevronLeftRounded'
import ChevronRightRoundedIcon from '@mui/icons-material/ChevronRightRounded'
import CloseRoundedIcon from '@mui/icons-material/CloseRounded'
import { Box, Button, Chip, Divider, IconButton, MenuItem, Stack, TextField, Tooltip, Typography } from '@mui/material'
import { alpha } from '@mui/material/styles'
import { useMemo, useRef, useState } from 'react'
import { HelpTip } from '@/components/HelpTip'
import { SurfaceSection } from '@/components/ProductComponents'
import { SegmentedControl, SettingRow, SettingSwitch } from '@/components/settings/SettingsPrimitives'
import {
  CODED_RENAME_TOKENS as codedRenameTokens,
  RENAME_SEPARATOR_CHOICES as renameSeparatorChoices,
  UNCODED_RENAME_TOKENS as uncodedRenameTokens,
  extractOrderedRenameTokens,
  moveRenameToken,
  renameTemplateDisplay,
  renameTemplateValue,
  renameTemplateWithImplicitSeparators,
  reorderRenameTokens,
  toggleRenameToken,
} from '@/utils/renameTemplate'
import type { RenameSettings } from '@/types/settings'

function renderRenamePreview(template: string, separator: string, sampleOverrides: Record<string, string>) {
  const hasRating = template.includes('{Rating}')
  const tokens: Record<string, string> = {
    '{VID}': 'CONAN-001',
    '{Rating}': '五星',
    '{Label}': hasRating
      ? `动画${separator}经典${separator}高清`
      : `五星${separator}动画${separator}经典`,
    '{ActorNames}': `柯南${separator}毛利兰`,
    '{Title}': '名侦探柯南-剧场版',
    '{Year}': '2026',
    '{Director}': '导演甲',
    '{Series}': '名侦探柯南系列',
    '{Category}': '动画',
    '{Publisher}': '发行商甲',
    '{ReleaseDate}': '2026-07-23',
    ...sampleOverrides,
  }
  let text = renameTemplateWithImplicitSeparators(template, separator)
  for (const [k, v] of Object.entries(tokens)) text = text.replaceAll(k, v)
  if (separator === '+') {
    text = text.replace(/\s*\+\s*/g, '+').replace(/\+{2,}/g, '+')
  } else {
    text = text.replace(/\s*\+\s*/g, separator).replace(/(?:\s+-\s+){2,}/g, separator)
  }
  return text.replace(/^[+\-\s]+|[+\-\s]+$/g, '').trim()
}

function RenameTemplateEditor({
  label,
  template,
  separator,
  tokens,
  inputRef,
  onChange,
  previewLabel,
  previewValue,
}: {
  label: string
  template: string
  separator: string
  tokens: ReadonlyArray<{ readonly token: string; readonly label: string }>
  inputRef: React.RefObject<HTMLInputElement | null>
  onChange: (nextTemplate: string) => void
  previewLabel: string
  previewValue: string
}) {
  const [dragIndex, setDragIndex] = useState<number | null>(null)
  const [dragOverIndex, setDragOverIndex] = useState<number | null>(null)
  const orderedTokens = useMemo(() => extractOrderedRenameTokens(template), [template])
  const tokenLabelMap = useMemo(() => new Map<string, string>(tokens.map((item) => [item.token, item.label])), [tokens])
  const separatorDisplay = separator === ' ' ? '空格' : separator.trim()

  const toggleToken = (token: string) => {
    const next = toggleRenameToken(template, token, separator)
    onChange(next)
    requestAnimationFrame(() => {
      inputRef.current?.focus()
      const end = renameTemplateDisplay(next, separator).length
      inputRef.current?.setSelectionRange(end, end)
    })
  }

  const labelForToken = (token: string) =>
    tokenLabelMap.get(token) ?? renameTemplateDisplay(token, separator)

  return (
    <Stack spacing={1.25}>
      <Box
        sx={{
          display: 'flex',
          flexWrap: 'wrap',
          alignItems: 'center',
          gap: 0.75,
          px: 1.25,
          py: 0.9,
          minHeight: 42,
          borderRadius: 1.5,
          border: 1,
          borderColor: 'divider',
          bgcolor: 'action.hover',
        }}
      >
        {orderedTokens.length === 0 ? (
          <Typography variant="caption" color="text.secondary">
            未选任何字段，请点击下方按钮按需要依次添加
          </Typography>
        ) : (
          orderedTokens.map((token, idx) => {
            const isOver = dragOverIndex === idx && dragIndex !== null && dragIndex !== idx
            return (
              <Stack key={`${token}-${idx}`} direction="row" spacing={0.5} sx={{ alignItems: 'center' }}>
                {idx > 0 && (
                  <Typography variant="caption" color="text.secondary" sx={{ fontWeight: 700, px: 0.25 }}>
                    {separatorDisplay}
                  </Typography>
                )}
                <Box
                  draggable
                  onDragStart={(event) => {
                    setDragIndex(idx)
                    event.dataTransfer.effectAllowed = 'move'
                  }}
                  onDragOver={(event) => {
                    if (dragIndex === null) return
                    event.preventDefault()
                    setDragOverIndex(idx)
                  }}
                  onDragLeave={() => {
                    if (dragOverIndex === idx) setDragOverIndex(null)
                  }}
                  onDrop={(event) => {
                    event.preventDefault()
                    if (dragIndex !== null && dragIndex !== idx) {
                      onChange(reorderRenameTokens(template, dragIndex, idx, separator))
                    }
                    setDragIndex(null)
                    setDragOverIndex(null)
                  }}
                  onDragEnd={() => {
                    setDragIndex(null)
                    setDragOverIndex(null)
                  }}
                  sx={(theme) => ({
                    display: 'inline-flex',
                    alignItems: 'center',
                    gap: 0.35,
                    px: 0.75,
                    py: 0.25,
                    borderRadius: 1.25,
                    cursor: 'grab',
                    userSelect: 'none',
                    border: `1px solid ${alpha(theme.palette.primary.main, isOver ? 0.9 : 0.38)}`,
                    bgcolor: alpha(theme.palette.primary.main, isOver ? 0.18 : 0.1),
                    color: 'primary.main',
                  })}
                >
                  <Box
                    component="span"
                    sx={{
                      width: 17,
                      height: 17,
                      borderRadius: '50%',
                      bgcolor: 'primary.main',
                      color: 'primary.contrastText',
                      fontSize: 11,
                      fontWeight: 700,
                      display: 'inline-grid',
                      placeItems: 'center',
                      lineHeight: 1,
                    }}
                  >
                    {idx + 1}
                  </Box>
                  <Tooltip title="左移">
                    <span>
                      <IconButton
                        size="small"
                        aria-label={`左移 ${labelForToken(token)}`}
                        disabled={idx === 0}
                        onClick={() => onChange(moveRenameToken(template, idx, -1, separator))}
                        sx={{ p: 0.15, color: 'inherit' }}
                      >
                        <ChevronLeftRoundedIcon sx={{ fontSize: 16 }} />
                      </IconButton>
                    </span>
                  </Tooltip>
                  <Typography variant="caption" sx={{ fontWeight: 700, color: 'text.primary' }}>
                    {labelForToken(token)}
                  </Typography>
                  <Tooltip title="右移">
                    <span>
                      <IconButton
                        size="small"
                        aria-label={`右移 ${labelForToken(token)}`}
                        disabled={idx === orderedTokens.length - 1}
                        onClick={() => onChange(moveRenameToken(template, idx, 1, separator))}
                        sx={{ p: 0.15, color: 'inherit' }}
                      >
                        <ChevronRightRoundedIcon sx={{ fontSize: 16 }} />
                      </IconButton>
                    </span>
                  </Tooltip>
                  <Tooltip title="移除">
                    <IconButton
                      size="small"
                      aria-label={`移除 ${labelForToken(token)}`}
                      onClick={() => onChange(toggleRenameToken(template, token, separator))}
                      sx={{ p: 0.15, color: 'text.secondary', '&:hover': { color: 'error.main' } }}
                    >
                      <CloseRoundedIcon sx={{ fontSize: 14 }} />
                    </IconButton>
                  </Tooltip>
                </Box>
              </Stack>
            )
          })
        )}
      </Box>

      <TextField
        label={label}
        value={renameTemplateDisplay(template, separator)}
        inputRef={inputRef}
        onChange={(event) => onChange(renameTemplateValue(event.target.value))}
      />

      <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap' }}>
        {tokens.map((item) => {
          const orderIndex = orderedTokens.indexOf(item.token)
          const selected = orderIndex >= 0
          return (
            <Button
              key={item.token}
              size="small"
              variant="outlined"
              color={selected ? 'primary' : 'inherit'}
              sx={selected ? { fontWeight: 800, borderWidth: 2, gap: 0.75 } : undefined}
              onClick={() => toggleToken(item.token)}
            >
              {selected && (
                <Box
                  component="span"
                  sx={{
                    width: 17,
                    height: 17,
                    borderRadius: '50%',
                    bgcolor: 'primary.main',
                    color: 'primary.contrastText',
                    fontSize: 11,
                    fontWeight: 700,
                    display: 'inline-grid',
                    placeItems: 'center',
                    lineHeight: 1,
                  }}
                >
                  {orderIndex + 1}
                </Box>
              )}
              <span>{item.label}</span>
            </Button>
          )
        })}
      </Stack>

      <TextField label={previewLabel} value={previewValue} slotProps={{ input: { readOnly: true } }} />
    </Stack>
  )
}

export function RenameSettingsSection({ value, setValue }: { value: RenameSettings; setValue: (value: RenameSettings) => void }) {
  const codedInputRef = useRef<HTMLInputElement>(null)
  const uncodedInputRef = useRef<HTMLInputElement>(null)
  const [newNoiseWord, setNewNoiseWord] = useState('')
  const [newAliasFrom, setNewAliasFrom] = useState('')
  const [newAliasTo, setNewAliasTo] = useState('')

  const uncodedTemplate = value.uncodedTemplate ?? '{Title}+{Label}'
  const customNoiseWords = value.customNoiseWords ?? []
  const customAliasRules = value.customAliasRules ?? []

  const addNoiseWord = () => {
    const word = newNoiseWord.trim()
    if (!word) return
    if (customNoiseWords.some(item => item.toLowerCase() === word.toLowerCase())) {
      setNewNoiseWord('')
      return
    }
    setValue({ ...value, customNoiseWords: [...customNoiseWords, word] })
    setNewNoiseWord('')
  }

  const addAliasRule = () => {
    const from = newAliasFrom.trim()
    const to = newAliasTo.trim()
    if (!from) return
    const next = customAliasRules.filter(r => r.from.toLowerCase() !== from.toLowerCase())
    next.push({ from, to })
    setValue({ ...value, customAliasRules: next })
    setNewAliasFrom('')
    setNewAliasTo('')
  }

  const sep = value.informationSeparator || '+'
  const preserveCodeSuffix = value.preserveCodeSuffix ?? true
  const sampleCodedVid = preserveCodeSuffix ? 'CONAN-001-C' : 'CONAN-001'
  const codedPreview = renderRenamePreview(value.template, sep, { '{VID}': sampleCodedVid })
  const uncodedHasRating = uncodedTemplate.includes('{Rating}')
  const uncodedPreview = renderRenamePreview(uncodedTemplate, sep, {
    '{VID}': '',
    '{Title}': '猫和老鼠-经典合集',
    '{Rating}': '四星',
    '{Label}': uncodedHasRating ? `动画${sep}经典` : `四星${sep}动画`,
    '{ActorNames}': '汤姆与杰瑞',
  })

  return <Stack spacing={2}>
    <SurfaceSection
      title="基础"
      titleExtra={<HelpTip heading="重命名保护规则" title="重命名继续使用预览检查、直接改名与确认执行；标题首尾空格清理、同步干净标题和关联自定义演员默认开启。" />}
      description="全局重命名触发条件与字段分隔符。"
    >
      <Stack spacing={1}>
        <SettingRow label="添加已收藏标签后自动重命名" description="收藏标签变化后按当前规则重命名。" control={<SettingSwitch checked={value.renameAfterFavorite} onChange={event => setValue({ ...value, renameAfterFavorite: event.target.checked })}/>}/>
        <SettingRow label="分隔符" description="统一用于字段与标签之间。" control={<Box sx={{ width: { xs: 'auto', sm: 220 }, minWidth: { xs: 156, sm: 220 } }}><SegmentedControl label="" value={renameSeparatorChoices.some(item => item.value === value.informationSeparator) ? value.informationSeparator : ' - '} options={renameSeparatorChoices.map(item => ({ value: item.value, label: item.label }))} onChange={separator => setValue({ ...value, informationSeparator: separator, listSeparator: separator })}/></Box>}/>
      </Stack>
    </SurfaceSection>

    <SurfaceSection
      title="有番号影片规则"
      titleExtra={<HelpTip heading="调整方式" title="点击下方按钮增删字段，可通过拖动芯片或点左右箭头自由调整顺序。" />}
      description="识别出标准番号的影片使用本模板。"
    >
      <Stack spacing={1.5}>
        <SettingRow
          label="重命名保留番号版本后缀"
          description="保留 -C / -UC / -U 等版本后缀；分集标记始终保留。"
          control={
            <SettingSwitch
              checked={preserveCodeSuffix}
              onChange={event => setValue({ ...value, preserveCodeSuffix: event.target.checked })}
            />
          }
        />
        <RenameTemplateEditor
          label="有番号重命名规则"
          template={value.template}
          separator={sep}
          tokens={codedRenameTokens}
          inputRef={codedInputRef}
          onChange={(template) => setValue({ ...value, template })}
          previewLabel="有番号改名预览"
          previewValue={`${codedPreview || sampleCodedVid}.mp4`}
        />
      </Stack>
    </SurfaceSection>

    <SurfaceSection
      title="无番号影片规则"
      titleExtra={<HelpTip heading="无番号与 NAS 限制" title="适用于国产、欧美及文件夹库无番号影片；支持清空重排与自由调整字段顺序，所有输出文件名均严格限制在 240 UTF-8 字节内以兼容 NAS 文件系统。" />}
      description="国产、欧美及文件夹库无番号影片使用本模板。"
    >
      <Stack spacing={1.5}>
        <SettingRow label="批量整理跳过无番号影片" helpHeading="跳过无番号说明" helpTip="开启后，批量重命名只处理有番号影片；单部详情页手动点击重命名仍允许改名。" control={<SettingSwitch checked={value.skipUncodedMovies ?? false} onChange={event => setValue({ ...value, skipUncodedMovies: event.target.checked })}/>}/>
        <RenameTemplateEditor
          label="无番号重命名规则"
          template={uncodedTemplate}
          separator={sep}
          tokens={uncodedRenameTokens}
          inputRef={uncodedInputRef}
          onChange={(next) => setValue({ ...value, uncodedTemplate: next })}
          previewLabel="无番号改名预览"
          previewValue={`${uncodedPreview || '猫和老鼠-经典合集'}.mp4`}
        />
        <Divider />
        <SettingRow label="自动清理片名杂质" description="剥离域名前缀、站点水印与无用符号" helpHeading="清理细节说明" helpTip="自动剥离域名前缀、好色 / XVIDEOS / Pornhub / Beeg 等站点水印与画质尾巴，并清除【】「」『』！，和 Emoji 等无用符号（保留欧美点号日期命名）。" control={<SettingSwitch checked={(value.cleanNoiseWords ?? true) || (value.stripMeaninglessSymbols ?? true)} onChange={event => setValue({ ...value, cleanNoiseWords: event.target.checked, stripMeaninglessSymbols: event.target.checked })}/>}/>
        <SettingRow label="文件夹库前置作者文件夹名" description="按作者/系列目录整理时自动加前缀" helpHeading="去重说明" helpTip="已含同名或已匹配自定义演员时会自动去重，避免重复拼接。" control={<SettingSwitch checked={value.prependFolderForFolderLibrary ?? true} onChange={event => setValue({ ...value, prependFolderForFolderLibrary: event.target.checked })}/>}/>
        <SettingRow
          label="标题主体柔和截断上限"
          description="超长无番号片名柔和截断并保留分集号，不改数据库原标题。"
          control={
            <TextField
              select
              size="small"
              value={value.maxTitleWidth ?? 40}
              onChange={event => setValue({ ...value, maxTitleWidth: Number(event.target.value) })}
              sx={{ width: 170 }}
            >
              <MenuItem value={0}>不限制</MenuItem>
              <MenuItem value={28}>约 14 汉字</MenuItem>
              <MenuItem value={32}>约 16 汉字</MenuItem>
              <MenuItem value={40}>约 20 汉字（推荐）</MenuItem>
              <MenuItem value={50}>约 25 汉字</MenuItem>
              <MenuItem value={60}>约 30 汉字</MenuItem>
            </TextField>
          }
        />
        <SettingRow label="纯乱码 / 短序号自动编号" description="将 UUID、哈希、随机串及 1–3 位纯数字序号自动编为统一序号，防止撞名。" control={<SettingSwitch checked={value.enableGibberishNumbering ?? true} onChange={event => setValue({ ...value, enableGibberishNumbering: event.target.checked })}/>}/>
        {(value.enableGibberishNumbering ?? true) && (
          <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1.25}>
            <TextField
              size="small"
              label="默认乱码前缀（无作者目录时）"
              value={value.gibberishPrefix ?? '短视频'}
              onChange={event => setValue({ ...value, gibberishPrefix: event.target.value })}
              sx={{ flex: 1 }}
            />
            <TextField
              select
              size="small"
              label="自动编号位数"
              value={value.gibberishDigits ?? 4}
              onChange={event => setValue({ ...value, gibberishDigits: Number(event.target.value) })}
              sx={{ width: { xs: '100%', sm: 170 } }}
            >
              <MenuItem value={3}>3 位（001）</MenuItem>
              <MenuItem value={4}>4 位（0001）</MenuItem>
              <MenuItem value={5}>5 位（00001）</MenuItem>
              <MenuItem value={6}>6 位（000001）</MenuItem>
            </TextField>
          </Stack>
        )}
      </Stack>
    </SurfaceSection>

    <SurfaceSection title="本地学习词表与简称替换" description="在重命名确认弹窗勾选记住的规则会自动保存在这里，也可随时手动增删。">
      <Stack spacing={1.5}>
        <Box>
          <Typography variant="subtitle2" sx={{ fontWeight: 800, mb: 0.75 }}>自动去掉的干扰词 / 套话</Typography>
          <Stack direction="row" spacing={1} sx={{ mb: 1 }}>
            <TextField
              size="small"
              fullWidth
              placeholder="输入想自动去掉的词或括号，例如：高清重制版"
              value={newNoiseWord}
              onChange={event => setNewNoiseWord(event.target.value)}
              onKeyDown={event => { if (event.key === 'Enter') { event.preventDefault(); addNoiseWord() } }}
            />
            <Button variant="outlined" onClick={addNoiseWord} disabled={!newNoiseWord.trim()} sx={{ flexShrink: 0 }}>添加清理词</Button>
          </Stack>
          <Box sx={{ display: 'flex', flexWrap: 'wrap', gap: 0.75 }}>
            {customNoiseWords.map(word => (
              <Chip
                key={word}
                size="small"
                label={word}
                onDelete={() => setValue({ ...value, customNoiseWords: customNoiseWords.filter(item => item !== word) })}
              />
            ))}
            {customNoiseWords.length === 0 && <Typography variant="caption" color="text.secondary">暂无自定义清理词</Typography>}
          </Box>
        </Box>
        <Divider />
        <Box>
          <Typography variant="subtitle2" sx={{ fontWeight: 800, mb: 0.75 }}>系列 / 主播简称替换表</Typography>
          <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1} sx={{ mb: 1 }}>
            <TextField size="small" label="原名称（例如：名侦探柯南剧场版）" value={newAliasFrom} onChange={event => setNewAliasFrom(event.target.value)} sx={{ flex: 1 }}/>
            <TextField size="small" label="替换为简称（例如：柯南剧场版）" value={newAliasTo} onChange={event => setNewAliasTo(event.target.value)} onKeyDown={event => { if (event.key === 'Enter') { event.preventDefault(); addAliasRule() } }} sx={{ flex: 1 }}/>
            <Button variant="outlined" onClick={addAliasRule} disabled={!newAliasFrom.trim()} sx={{ flexShrink: 0 }}>添加替换</Button>
          </Stack>
          <Box sx={{ display: 'flex', flexWrap: 'wrap', gap: 0.75 }}>
            {customAliasRules.map(rule => (
              <Chip
                key={rule.from}
                size="small"
                color="primary"
                variant="outlined"
                label={`${rule.from} → ${rule.to || '(删除)'}`}
                onDelete={() => setValue({ ...value, customAliasRules: customAliasRules.filter(item => item.from !== rule.from) })}
              />
            ))}
            {customAliasRules.length === 0 && <Typography variant="caption" color="text.secondary">暂无自定义简称替换规则</Typography>}
          </Box>
        </Box>
      </Stack>
    </SurfaceSection>
  </Stack>
}


import { Box, ButtonBase, Switch, Typography, type SwitchProps } from '@mui/material'
import type { ReactNode } from 'react'
import { HelpTip } from '@/components/HelpTip'

export const stable = (value: unknown) => JSON.stringify(value)

export function SegmentedControl<T extends string>({ label, value, options, onChange, disabled = false }: { label: string; value: T; options: { value: T; label: ReactNode }[]; onChange: (value: T) => void; disabled?: boolean }) {
  const selectedIndex = options.findIndex(option => option.value === value)
  return <Box sx={{ minWidth: 0 }}>
    {label && <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mb: .35 }}>{label}</Typography>}
    <Box sx={{ position: 'relative', display: 'grid', gridTemplateColumns: `repeat(${options.length}, minmax(0, 1fr))`, gap: .4, p: .35, minHeight: { xs: 28, md: 32 }, borderRadius: 999, bgcolor: theme => disabled ? theme.palette.action.disabledBackground : theme.palette.mode === 'dark' ? 'rgba(255,255,255,.08)' : 'rgba(0,0,0,.06)', opacity: disabled ? .6 : 1 }}>
      {selectedIndex >= 0 && <Box aria-hidden sx={{ position: 'absolute', zIndex: 0, top: 3, bottom: 3, left: 3, width: `calc((100% - 6px - ${(options.length - 1) * 4}px) / ${options.length})`, borderRadius: 999, bgcolor: 'primary.main', transform: `translateX(calc(${selectedIndex} * (100% + 4px)))`, transition: 'transform 180ms ease, background-color 180ms ease' }}/>}
      {options.map(option => <ButtonBase key={option.value} disabled={disabled} onClick={() => onChange(option.value)} sx={{ position: 'relative', zIndex: 1, minWidth: 0, minHeight: { xs: 22, md: 26 }, px: { xs: .65, md: .75 }, fontSize: { xs: '0.72rem', md: '0.78rem' }, borderRadius: 999, color: value === option.value ? 'primary.contrastText' : 'text.secondary', fontWeight: value === option.value ? 650 : 500, whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' }}>{option.label}</ButtonBase>)}
    </Box>
  </Box>
}

export const settingsSwitchSx: SwitchProps['sx'] = {
  width: 45,
  height: 27,
  p: 0.5,
  '& .MuiSwitch-switchBase': {
    p: 0.5,
    '&.Mui-checked': {
      transform: 'translateX(18px)',
      color: '#fff',
      '& + .MuiSwitch-track': { backgroundColor: 'primary.main', opacity: 1 },
    },
  },
  '& .MuiSwitch-thumb': { width: 19, height: 19, boxShadow: 1 },
  '& .MuiSwitch-track': { borderRadius: 13.5, backgroundColor: 'grey.400', opacity: 1 },
}

export function SettingSwitch(props: SwitchProps) {
  return <Switch {...props} sx={props.sx || settingsSwitchSx}/>
}

export function SettingRow({ label, description, helpTip, helpHeading, control, wideControl }: { label: string; description?: string; helpTip?: string; helpHeading?: string; control: ReactNode; wideControl?: boolean }) {
  return <Box sx={{
    display: { xs: 'flex', md: 'grid' },
    flexWrap: { xs: 'wrap', md: 'nowrap' },
    gridTemplateColumns: { md: wideControl ? 'minmax(110px, auto) minmax(0, 1fr)' : 'minmax(0,1fr) minmax(220px, 48%)' },
    columnGap: { xs: 1.25, md: 2 },
    rowGap: { xs: 0.65, md: 0 },
    alignItems: 'center',
    justifyContent: { xs: 'space-between', md: 'stretch' },
    py: { xs: 0.65, md: 0.5 },
    minWidth: 0,
  }}>
    <Box sx={{ flex: { xs: wideControl ? '1 1 100%' : '1 1 165px', md: 'initial' }, minWidth: 0 }}>
      <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.5, flexWrap: 'wrap' }}>
        <Typography variant="body2" sx={{ fontWeight: { xs: 600, md: 700 } }}>{label}</Typography>
        {helpTip && <HelpTip heading={helpHeading} title={helpTip}/>}
      </Box>
      {description && <Typography variant="caption" color="text.secondary" sx={{ display: 'block', lineHeight: 1.35 }}>{description}</Typography>}
    </Box>
    <Box sx={{
      flex: { xs: wideControl ? '1 1 100%' : '0 0 auto', md: 'initial' },
      maxWidth: '100%',
      justifySelf: { md: 'end' },
      width: { xs: wideControl ? '100%' : 'auto', md: '100%' },
      minWidth: 0,
      display: 'flex',
      alignItems: 'center',
      justifyContent: 'flex-end',
      '& > .MuiSwitch-root, & > .MuiFormControlLabel-root': { ml: 'auto' },
    }}>{control}</Box>
  </Box>
}

export function formatBytes(bytes?: number | null, options?: { empty?: string; decimals?: number }): string {
  if (!bytes || bytes <= 0) return options?.empty ?? '未知'
  const units = ['B', 'KB', 'MB', 'GB', 'TB']
  let value = bytes
  let index = 0
  while (value >= 1024 && index < units.length - 1) {
    value /= 1024
    index += 1
  }
  const decimals = index === 0 ? 0 : (options?.decimals ?? 2)
  return `${value.toFixed(decimals)} ${units[index]}`
}

export function pathBaseName(path?: string | null, fallback = ''): string {
  return path?.replace(/[\\/]+$/, '').split(/[\\/]/).filter(Boolean).at(-1) || fallback
}

export function formatMovieCodeTitle(code?: string | null, title?: string | null): string {
  const cleanCode = (code ?? '').trim()
  const cleanTitle = (title ?? '').trim()
  if (!cleanCode) return cleanTitle
  if (!cleanTitle) return cleanCode
  if (cleanTitle.toLowerCase().startsWith(cleanCode.toLowerCase())) return cleanTitle
  return `${cleanCode} ${cleanTitle}`
}

export function formatDurationClock(seconds?: number | null, empty = '未知'): string {
  if (!seconds || !Number.isFinite(seconds) || seconds <= 0) return empty
  const total = Math.round(seconds)
  const hrs = Math.floor(total / 3600)
  const mins = Math.floor((total % 3600) / 60)
  const secs = total % 60
  if (hrs > 0) return `${hrs}:${String(mins).padStart(2, '0')}:${String(secs).padStart(2, '0')}`
  return `${String(mins).padStart(2, '0')}:${String(secs).padStart(2, '0')}`
}

export function formatDurationMinutes(seconds?: number | null, empty = ''): string {
  if (!seconds || !Number.isFinite(seconds) || seconds <= 0) return empty
  return `${Math.max(1, Math.round(seconds / 60))} 分钟`
}

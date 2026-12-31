export const LMM_RELEASES_URL =
  'https://github.com/xiaoxuan19911030-commits/LocalMediaManager/releases/latest'

function parseSegments(raw?: string | null): number[] {
  const cleaned = (raw ?? '').trim().replace(/^[vV]+/, '').split(/[-+\s]/)[0]
  if (!cleaned) return []
  const parts = cleaned.split('.').map(part => Number.parseInt(part, 10))
  return parts.some(n => !Number.isFinite(n) || n < 0) ? [] : parts
}

export function compareDotVersions(a?: string | null, b?: string | null): number {
  const left = parseSegments(a)
  const right = parseSegments(b)
  if (left.length === 0 || right.length === 0) return 0
  const maxLen = Math.max(left.length, right.length)
  for (let i = 0; i < maxLen; i++) {
    const l = left[i] ?? 0
    const r = right[i] ?? 0
    if (l !== r) return l < r ? -1 : 1
  }
  return 0
}

export function isServerVersionNewer(extensionVersion?: string | null, serverVersion?: string | null): boolean {
  return compareDotVersions(extensionVersion, serverVersion) < 0
}

export function buildExtensionReleaseUrl(serverVersion?: string | null): string {
  const cleaned = (serverVersion ?? '').trim().replace(/^[vV]+/, '').split(/[-+\s]/)[0]
  if (/^\d+\.\d+\.\d+$/.test(cleaned)) {
    return `https://github.com/xiaoxuan19911030-commits/LocalMediaManager/releases/tag/v${cleaned}`
  }
  return LMM_RELEASES_URL
}

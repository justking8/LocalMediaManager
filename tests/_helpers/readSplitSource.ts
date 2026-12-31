import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'

const repoRoot = resolve(import.meta.dirname, '..', '..')

const SETTINGS_FILES = [
  'src/pages/SettingsPage.tsx',
  'src/components/settings/SettingsPrimitives.tsx',
  'src/components/settings/AutomationSection.tsx',
  'src/components/settings/PluginsSection.tsx',
  'src/components/settings/RenameSettingsSection.tsx',
  'src/components/settings/RuntimeLogsSection.tsx',
] as const

const MOVIE_DETAIL_FILES = [
  'src/pages/MovieDetailPage.tsx',
  'src/components/workspace/movieDetailHelpers.tsx',
  'src/components/workspace/MovieDetailRails.tsx',
] as const

export function readSettingsBundle(): string {
  return SETTINGS_FILES.map(rel => readFileSync(resolve(repoRoot, rel), 'utf8')).join('\n')
}

export function readMovieDetailBundle(): string {
  return MOVIE_DETAIL_FILES.map(rel => readFileSync(resolve(repoRoot, rel), 'utf8')).join('\n')
}

import { bridge, currentClientRuntime } from '@/services/bridge'
import { clearAccessToken, setAccessToken } from '@/services/accessTokenStore'
import { clearImageTicketCaches } from '@/services/imageResources'
import type { AccessLockResult, AccessLockStatus } from '@/types/accessLock'

export type { AccessLockResult, AccessLockStatus }

// Non-secret per-tab marker (DEC-027: stores only '1', never tokens/secrets).
// Survives same-tab F5 refresh; cleared automatically when the tab is closed or restored in a fresh tab.
const TAB_UNLOCKED_KEY = 'lmm.accessLock.tabUnlocked'

function hasTabUnlockedMarker(): boolean {
  try { return typeof window !== 'undefined' && window.sessionStorage.getItem(TAB_UNLOCKED_KEY) === '1' } catch { return false }
}

function markTabUnlocked(): void {
  try { if (typeof window !== 'undefined') window.sessionStorage.setItem(TAB_UNLOCKED_KEY, '1') } catch { /* ignore */ }
}

function clearTabUnlockedMarker(): void {
  try { if (typeof window !== 'undefined') window.sessionStorage.removeItem(TAB_UNLOCKED_KEY) } catch { /* ignore */ }
}

export const accessLock = {
  status: (transientRetries = 2) => bridge.accessLockStatus(transientRetries),
  hasTabUnlockedMarker,
  markTabUnlocked,
  clearTabUnlockedMarker,
  unlock: async (password: string, remember: boolean) => {
    const result = await bridge.accessLockUnlock(password, remember)
    if (result.success) {
      markTabUnlocked()
      setAccessToken(result.accessToken, remember)
      clearImageTicketCaches()
    }
    return result
  },
  reset: async (securityAnswer: string, newPassword: string, confirmPassword: string) => {
    const result = await bridge.accessLockReset(securityAnswer, newPassword, confirmPassword)
    if (result.success) {
      markTabUnlocked()
      setAccessToken(result.accessToken, false)
      clearImageTicketCaches()
    }
    return result
  },
  configure: async (password: string, confirmPassword: string, securityQuestion: string, securityAnswer: string, currentPassword?: string, mode?: 'both' | 'password' | 'security') => {
    const result = await bridge.accessLockConfigure(password, confirmPassword, securityQuestion, securityAnswer, currentPassword, mode)
    if (result.success && result.locked) {
      clearTabUnlockedMarker()
      clearAccessToken()
      clearImageTicketCaches()
    }
    return result
  },
  disable: async (currentPassword?: string) => {
    const result = await bridge.accessLockDisable(currentPassword)
    if (result.success) {
      clearTabUnlockedMarker()
      clearAccessToken()
      clearImageTicketCaches()
    }
    return result
  },
  setIdleAutoLock: (enabled: boolean) => bridge.accessLockSetIdleAutoLock(enabled),
  setCamouflage: (enabled: boolean) => bridge.accessLockSetCamouflage(enabled),
  lock: async () => {
    clearTabUnlockedMarker()
    const result = await bridge.accessLockLock()
    clearAccessToken()
    clearImageTicketCaches()
    return result
  },
  lockAll: async () => {
    clearTabUnlockedMarker()
    const result = await bridge.accessLockLockAll()
    clearAccessToken()
    clearImageTicketCaches()
    return result
  },
  currentRuntime: () => currentClientRuntime(),
  switchToLocalMode: () => bridge.saveClientRuntime({ serverMode: 'Local', serverUrl: 'http://127.0.0.1:47831' }),
}

export const ACCESS_LOCK_CHANGED_EVENT = 'lmm:access-lock-changed'

export interface AccessLockStatus {
  enabled: boolean
  locked: boolean
  securityQuestion?: string | null
  remainingAttempts?: number
  retryAfterSeconds?: number
  remembered?: boolean
  idleAutoLockEnabled?: boolean
  camouflageEnabled?: boolean
  failedAttemptsSinceLastUnlock?: number
  lastFailedAttemptUtc?: string | null
  hasPublicCinemaLibrary?: boolean
}

export interface AccessLockResult {
  success: boolean
  locked: boolean
  message: string
  remainingAttempts?: number
  retryAfterSeconds?: number
  accessToken?: string | null
  previousFailedAttempts?: number
  lastFailedAttemptUtc?: string | null
}

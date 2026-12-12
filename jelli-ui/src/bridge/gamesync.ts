import type { GameProfile, GameSyncState, RunningAppInfo, State } from './types'

export const DONT_CHANGE_BYTE = 255
export const RGB_EFFECT_NAMES = [
  'Static',
  'Breathing',
  'Neon',
  'Wave',
  'Shifting',
  'Zoom',
  'Meteor',
  'Twinkling',
  'Off',
] as const

export interface GameSyncCapabilities {
  powerModes: { value: number; label: string }[]
  supportsAutoFan: boolean
  supportsMaxFan: boolean
  supportsCustomFan: boolean
  cpuMin: number
  cpuMax: number
  gpuMin: number
  gpuMax: number
  maxRefreshHz: number
  supportsLcdOverdrive: boolean
  supportsBatteryControl: boolean
  supportsRgb: boolean
  zoneCount: number
  rgbEffects: number[]
  supportsRgbBrightness: boolean
  supportsRgbSpeed: boolean
  rgbProfiles: string[]
}

function clamp(value: number, min: number, max: number): number {
  if (!Number.isFinite(value)) return min
  return Math.min(max, Math.max(min, Math.round(value)))
}

function resultCanWrite(results: Record<string, { canWrite?: boolean; writable?: boolean; status?: string }> | undefined, ...keys: string[]): boolean | undefined {
  if (!results) return undefined
  for (const k of keys) {
    const entry = results[k]
    if (entry) return entry.canWrite ?? (entry.status === 'supported' && entry.writable === true)
  }
  return undefined
}

export function defaultDisplayName(executableName: string): string {
  const trimmed = executableName.trim()
  return trimmed.toLowerCase().endsWith('.exe') ? trimmed.slice(0, -4) : trimmed
}

export function createDefaultGameProfile(executableName: string, displayName?: string): GameProfile {
  const exe = executableName.trim()
  const name = displayName?.trim() || defaultDisplayName(exe)
  return {
    executableName: exe,
    displayName: name,
    powerMode: DONT_CHANGE_BYTE,
    fanMode: DONT_CHANGE_BYTE,
    cpuFanSpeed: -1,
    gpuFanSpeed: -1,
    refreshRate: -1,
    batteryLimit: -1,
    rgbMode: -1,
    rgbBrightness: -1,
    rgbSpeed: -1,
    rgbR: -1,
    rgbG: -1,
    rgbB: -1,
    rgbProfileName: '',
    lockWinKey: -1,
    lcdOverdrive: -1,
  }
}

export function extractGameSyncCapabilities(state: Partial<State> | null | undefined): GameSyncCapabilities {
  const compat = state?.compatibility
  const results = compat?.results
  const sections = state?.sections ?? []
  const fanControls = sections.find(s => s.id === 'fans')?.controls ?? []
  const displayControls = sections.find(s => s.id === 'display')?.controls ?? []
  const batteryControls = sections.find(s => s.id === 'battery')?.controls ?? []
  const gs = state?.gameSync

  const cpuMin = clamp(gs?.cpuMin ?? gs?.fanMin ?? 10, 0, 100)
  const cpuMax = Math.max(cpuMin, clamp(gs?.cpuMax ?? gs?.fanMax ?? 100, 0, 100))
  const gpuMin = clamp(gs?.gpuMin ?? gs?.fanMin ?? 10, 0, 100)
  const gpuMax = Math.max(gpuMin, clamp(gs?.gpuMax ?? gs?.fanMax ?? 100, 0, 100))

  const supportsAutoFan = compat?.cooling?.autoSupported
    ?? resultCanWrite(results, 'fanAuto', 'FanAuto')
    ?? fanControls.some(c => c.id === 'fans.auto' && c.enabled)
  const supportsMaxFan = compat?.cooling?.maxSupported
    ?? resultCanWrite(results, 'fanMax', 'FanMax')
    ?? fanControls.some(c => c.id === 'fans.max' && c.enabled)
  const supportsCustomFan = compat?.cooling?.manualSupported
    ?? resultCanWrite(results, 'fanManual', 'FanManual')
    ?? fanControls.some(c => c.id === 'fans.custom' && c.enabled)

  const supportsLcdOverdrive = compat?.supportsLcdOverdrive
    ?? resultCanWrite(results, 'lcdOverdrive', 'LcdOverdrive')
    ?? displayControls.some(c => c.id === 'display.overdrive')

  const supportsBatteryControl = compat?.supportsBatteryControl
    ?? resultCanWrite(results, 'batteryLimit', 'BatteryLimit')
    ?? batteryControls.some(c => c.id === 'battery.limit' && c.enabled)

  const kb = state?.keyboard
  const supportsRgb = kb?.supportsRgb === true
  const rawEffects = Array.isArray(kb?.effects) ? kb.effects.filter(e => Number.isInteger(e) && e >= 0 && e <= 8) : []

  return {
    powerModes: (compat?.powerModes ?? []).map(m => ({ value: m.value, label: m.label })),
    supportsAutoFan,
    supportsMaxFan,
    supportsCustomFan,
    cpuMin,
    cpuMax,
    gpuMin,
    gpuMax,
    maxRefreshHz: Math.max(60, Math.round(gs?.maxRefreshHz ?? 60)),
    supportsLcdOverdrive,
    supportsBatteryControl,
    supportsRgb,
    zoneCount: supportsRgb ? Math.max(0, kb?.zoneCount ?? 0) : 0,
    rgbEffects: rawEffects,
    supportsRgbBrightness: supportsRgb && kb?.supportsBrightness !== false,
    supportsRgbSpeed: supportsRgb && kb?.supportsEffectSpeed !== false,
    rgbProfiles: Array.isArray(gs?.rgbProfiles) ? gs.rgbProfiles : [],
  }
}

export function rgbEffectUsesColor(mode: number): boolean {
  return mode === 0 || mode === 1 || (mode >= 4 && mode <= 7)
}

export function rgbEffectUsesSpeed(mode: number): boolean {
  return mode >= 1 && mode <= 7
}

export function rgbEffectUsesBrightness(mode: number): boolean {
  return mode >= 0 && mode <= 7
}

export function rgbChannelsToHex(r: number, g: number, b: number): string {
  const cr = r >= 0 ? clamp(r, 0, 255) : 0
  const cg = g >= 0 ? clamp(g, 0, 255) : 200
  const cb = b >= 0 ? clamp(b, 0, 255) : 160
  return '#' + [cr, cg, cb].map(c => c.toString(16).padStart(2, '0')).join('')
}

export function hexToRgbChannels(hex: string): { r: number; g: number; b: number } | null {
  const m = /^#([0-9a-fA-F]{6})$/.exec(hex.trim())
  if (!m) return null
  const v = m[1]
  return {
    r: parseInt(v.slice(0, 2), 16),
    g: parseInt(v.slice(2, 4), 16),
    b: parseInt(v.slice(4, 6), 16),
  }
}

export function normalizeGameProfile(
  profile: Partial<GameProfile> & { executableName: string },
  caps?: Partial<GameSyncCapabilities>,
): GameProfile {
  const base = createDefaultGameProfile(profile.executableName, profile.displayName)
  const cpuMin = caps?.cpuMin ?? 10
  const cpuMax = Math.max(cpuMin, caps?.cpuMax ?? 100)
  const gpuMin = caps?.gpuMin ?? 10
  const gpuMax = Math.max(gpuMin, caps?.gpuMax ?? 100)

  const powerMode = typeof profile.powerMode === 'number' && Number.isFinite(profile.powerMode)
    ? clamp(profile.powerMode, 0, 255)
    : DONT_CHANGE_BYTE
  const fanMode = typeof profile.fanMode === 'number' && Number.isFinite(profile.fanMode)
    ? clamp(profile.fanMode, 0, 255)
    : DONT_CHANGE_BYTE

  const isCustomFan = fanMode === 3 && (caps?.supportsCustomFan ?? true)
  const defaultCpu = clamp(50, cpuMin, cpuMax)
  const defaultGpu = clamp(50, gpuMin, gpuMax)
  const cpuFanSpeed = isCustomFan
    ? clamp(typeof profile.cpuFanSpeed === 'number' && profile.cpuFanSpeed >= 0 ? profile.cpuFanSpeed : defaultCpu, cpuMin, cpuMax)
    : -1
  const gpuFanSpeed = isCustomFan
    ? clamp(typeof profile.gpuFanSpeed === 'number' && profile.gpuFanSpeed >= 0 ? profile.gpuFanSpeed : defaultGpu, gpuMin, gpuMax)
    : -1

  const refreshRate = typeof profile.refreshRate === 'number' && profile.refreshRate > 0
    ? Math.round(profile.refreshRate)
    : -1

  const batteryLimit = caps?.supportsBatteryControl === false
    ? (typeof profile.batteryLimit === 'number' && (profile.batteryLimit === 0 || profile.batteryLimit === 1) ? profile.batteryLimit : -1)
    : (profile.batteryLimit === 0 || profile.batteryLimit === 1 ? profile.batteryLimit : -1)

  const lcdOverdrive = caps?.supportsLcdOverdrive === false
    ? (typeof profile.lcdOverdrive === 'number' && (profile.lcdOverdrive === 0 || profile.lcdOverdrive === 1) ? profile.lcdOverdrive : -1)
    : (profile.lcdOverdrive === 0 || profile.lcdOverdrive === 1 ? profile.lcdOverdrive : -1)

  const lockWinKey = profile.lockWinKey === 0 || profile.lockWinKey === 1 ? profile.lockWinKey : -1

  const rgbMode = typeof profile.rgbMode === 'number' && profile.rgbMode >= 0 && profile.rgbMode <= 8
    ? Math.round(profile.rgbMode)
    : -1

  const rgbProfileName = rgbMode === 0 ? (profile.rgbProfileName ?? '').trim() : ''
  const useSavedProfile = rgbMode === 0 && rgbProfileName.length > 0

  const rgbBrightness = rgbEffectUsesBrightness(rgbMode) && caps?.supportsRgbBrightness !== false
    ? clamp(typeof profile.rgbBrightness === 'number' && profile.rgbBrightness >= 0 ? profile.rgbBrightness : 100, 0, 100)
    : -1

  const rgbSpeed = rgbEffectUsesSpeed(rgbMode) && caps?.supportsRgbSpeed !== false
    ? clamp(typeof profile.rgbSpeed === 'number' && profile.rgbSpeed >= 1 ? profile.rgbSpeed : 50, 1, 100)
    : -1

  const hasColor = rgbEffectUsesColor(rgbMode) && !useSavedProfile
  const rgbR = hasColor ? clamp(typeof profile.rgbR === 'number' && profile.rgbR >= 0 ? profile.rgbR : 0, 0, 255) : -1
  const rgbG = hasColor ? clamp(typeof profile.rgbG === 'number' && profile.rgbG >= 0 ? profile.rgbG : 200, 0, 255) : -1
  const rgbB = hasColor ? clamp(typeof profile.rgbB === 'number' && profile.rgbB >= 0 ? profile.rgbB : 160, 0, 255) : -1

  return {
    executableName: base.executableName,
    displayName: base.displayName,
    powerMode,
    fanMode,
    cpuFanSpeed,
    gpuFanSpeed,
    refreshRate,
    batteryLimit,
    rgbMode,
    rgbBrightness,
    rgbSpeed,
    rgbR,
    rgbG,
    rgbB,
    rgbProfileName,
    lockWinKey,
    lcdOverdrive,
  }
}

export function summarizeGameProfile(profile: GameProfile, caps: GameSyncCapabilities): string[] {
  const tags: string[] = []
  if (profile.powerMode !== DONT_CHANGE_BYTE) {
    const label = caps.powerModes.find(m => m.value === profile.powerMode)?.label ?? `Power ${profile.powerMode}`
    tags.push(label)
  }
  if (profile.fanMode !== DONT_CHANGE_BYTE) {
    if (profile.fanMode === 1) tags.push('Auto fan')
    else if (profile.fanMode === 2) tags.push('Max fan')
    else if (profile.fanMode === 3) {
      const cpu = profile.cpuFanSpeed >= 0 ? `${profile.cpuFanSpeed}%` : '—'
      const gpu = profile.gpuFanSpeed >= 0 ? `${profile.gpuFanSpeed}%` : '—'
      tags.push(`Custom ${cpu}/${gpu}`)
    } else {
      tags.push(`Fan ${profile.fanMode}`)
    }
  }
  if (profile.refreshRate > 0) tags.push(`${profile.refreshRate} Hz`)
  if (profile.rgbMode >= 0 && profile.rgbMode < RGB_EFFECT_NAMES.length) {
    if (profile.rgbMode === 0 && profile.rgbProfileName?.trim()) {
      tags.push(`RGB: ${profile.rgbProfileName.trim()}`)
    } else {
      tags.push(`RGB: ${RGB_EFFECT_NAMES[profile.rgbMode]}`)
    }
  }
  if (profile.lockWinKey === 1) tags.push('Win Lock')
  else if (profile.lockWinKey === 0) tags.push('Win Unlocked')
  if (profile.lcdOverdrive === 1) tags.push('LCD OD On')
  else if (profile.lcdOverdrive === 0) tags.push('LCD OD Off')
  if (profile.batteryLimit === 1) tags.push('80% Battery')
  else if (profile.batteryLimit === 0) tags.push('100% Battery')
  return tags.length > 0 ? tags : ["Don't change (inherit)"]
}

export function gameSyncStatusLabel(gameSync: GameSyncState | undefined, fallbackStatus?: string): string {
  if (!gameSync) {
    if (!fallbackStatus) return 'Disabled'
    return fallbackStatus.startsWith('Active') ? fallbackStatus.replace('Active \u2014 ', 'Active · ') : fallbackStatus
  }
  if (!gameSync.enabled) return 'Disabled'
  if (gameSync.activeExe) {
    const match = gameSync.profiles.find(
      p => p.executableName.toLowerCase() === gameSync.activeExe!.toLowerCase(),
    )
    const name = match?.displayName?.trim() || gameSync.activeExe
    return `Active · ${name}`
  }
  return 'Monitoring'
}

export function filterRunningApps(apps: RunningAppInfo[], query: string): RunningAppInfo[] {
  const q = query.trim().toLowerCase()
  if (!q) return apps
  return apps.filter(
    a => a.exeName.toLowerCase().includes(q) || a.title.toLowerCase().includes(q),
  )
}

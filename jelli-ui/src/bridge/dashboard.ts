export const tabs = ['Overview', 'Hardware', 'Keyboard', 'Games', 'Settings'] as const
export type DashboardTab = typeof tabs[number]

export function restoreTab(saved: string | null): DashboardTab {
  if (saved === 'System') return 'Overview'
  if (saved === 'Cooling') return 'Hardware'
  if (saved === 'Lighting') return 'Keyboard'
  return tabs.includes(saved as DashboardTab) ? saved as DashboardTab : 'Overview'
}

export function sectionTab(id: string): DashboardTab {
  if (['power', 'fans', 'hardware'].includes(id)) return 'Hardware'
  if (['rgb', 'keyboard', 'chassisLogo', 'lightbar', 'keyboardProfile'].includes(id)) return 'Keyboard'
  if (id === 'games') return 'Games'
  if (['app', 'compatibility'].includes(id)) return 'Settings'
  return 'Overview'
}

export function canShowChassisLogo(chassisLighting?: {supported?: boolean} | null): boolean {
  return chassisLighting?.supported === true
}

export function canShowLightbar(lightbar?: {supported?: boolean} | null): boolean {
  return lightbar?.supported === true
}

export function visibleSectionsForTab<T extends {id: string}>(
  tab: DashboardTab,
  sections: T[],
  capabilities?: { supportsRgb?: boolean; chassisLighting?: {supported?: boolean} | null; lightbar?: {supported?: boolean} | null }
): T[] {
  return sections
    .filter(s => sectionTab(s.id) === tab)
    .filter(s => s.id !== 'rgb' || capabilities?.supportsRgb === true)
    .filter(s => s.id !== 'chassisLogo' || canShowChassisLogo(capabilities?.chassisLighting))
    .filter(s => s.id !== 'lightbar' || canShowLightbar(capabilities?.lightbar))
}

export function formatCapabilityStatus(status?: string, evidence?: string | null, restrictionCode?: string | null): string {
  const powerPrefix = restrictionCode === 'battery-below-40'
    ? 'Restricted by power state: battery below 40% (connect AC power or charge above 40%)'
    : restrictionCode === 'usb-pd-partial-power'
      ? 'Restricted by power state: USB-C PD partial power (connect full-wattage AC adapter)'
      : restrictionCode === 'on-battery'
        ? 'Restricted by power state: unavailable on battery (connect AC power)'
        : 'Restricted by power state (connect AC power or change power mode)'
  const prefix = status === 'supported'
    ? 'Supported'
    : status === 'restrictedByPowerState'
      ? powerPrefix
      : status === 'restrictedByFirmware'
        ? 'Restricted by firmware / BIOS settings'
        : status === 'temporarilyUnavailable' || status === 'unavailable'
          ? 'Temporarily unavailable (required service or interface offline)'
          : status === 'notYetVerified'
            ? 'Not yet verified on this hardware'
            : status === 'unknown'
              ? 'Hardware capability unknown'
              : 'Not supported on this model'
  const code = restrictionCode?.trim() ? ` [${restrictionCode.trim()}]` : ''
  const detail = evidence?.trim() ? `: ${evidence.trim()}` : ''
  return `${prefix}${code}${detail}`
}

export function canPreviewZones(supportsRgb: boolean, controlIds: string[], zoneCount = 4): boolean {
  return supportsRgb && Number.isInteger(zoneCount) && zoneCount >= 1 && zoneCount <= 4 && Array.from({length: zoneCount}, (_, i) => i).every(i => controlIds.includes(`rgb.zone${i}`))
}

// Branding is supplied by the backend. Model strings cannot enable features or select a brand.
export function deviceBrand(chassisFamily?: string): string {
  return chassisFamily === 'nitro' ? 'NITRO' : chassisFamily === 'predator' ? 'PREDATOR' : 'ACER'
}

export interface PowerControlView {
  id: string
  label: string
  kind?: string
  enabled: boolean
  active?: boolean
  value?: string | number | boolean | null
}

export function powerProfileSummary(powerMode: string | undefined, controls: PowerControlView[] = []) {
  const buttons = controls.filter(c => !c.kind || c.kind === 'button')
  const active = buttons.find(c => c.value === true || c.active === true)
  const validPowerMode = powerMode && buttons.some(b => b.label === powerMode) ? powerMode : undefined
  return {
    activeLabel: active?.label ?? validPowerMode ?? 'N/A',
    enabledIds: buttons.filter(c => c.enabled).map(c => c.id),
    disabledIds: buttons.filter(c => !c.enabled).map(c => c.id),
  }
}

// Keep RGB selectors out of the color grid, retaining the backend control objects and IDs.
export function groupRgbControls<T extends {id: string}>(controls: T[], zoneCount: number) {
  const count = Number.isInteger(zoneCount) && zoneCount >= 1 && zoneCount <= 4 ? zoneCount : 0
  const zones = ['rgb.all', ...Array.from({length: count}, (_, i) => `rgb.zone${i}`)]
    .flatMap(id => count ? controls.filter(c => c.id === id) : [])
  return {
    mode: controls.filter(c => c.id === 'rgb.mode' || c.id === 'rgb.direction'),
    zones,
    presets: controls.filter(c => /^rgb\.preset\d+$/.test(c.id)),
    remaining: controls.filter(c => c.id !== 'rgb.mode' && c.id !== 'rgb.direction' && c.id !== 'rgb.all' && !/^rgb\.zone\d+$/.test(c.id) && !/^rgb\.preset\d+$/.test(c.id))
  }
}

export type KeyboardPreviewEffect =
  | 'rgb-fx-static'
  | 'rgb-fx-breathing'
  | 'rgb-fx-neon'
  | 'rgb-fx-wave'
  | 'rgb-fx-shifting'
  | 'rgb-fx-zoom'
  | 'rgb-fx-meteor'
  | 'rgb-fx-twinkling'
  | 'rgb-fx-off'

const EFFECT_CLASSES: Record<number, KeyboardPreviewEffect> = {
  0: 'rgb-fx-static',
  1: 'rgb-fx-breathing',
  2: 'rgb-fx-neon',
  3: 'rgb-fx-wave',
  4: 'rgb-fx-shifting',
  5: 'rgb-fx-zoom',
  6: 'rgb-fx-meteor',
  7: 'rgb-fx-twinkling',
  8: 'rgb-fx-off',
}

function validHexColor(raw: unknown, fallback = '#00e6b4'): string {
  return typeof raw === 'string' && /^#[0-9a-fA-F]{6}$/.test(raw.trim()) ? raw.trim() : fallback
}

export interface KeyboardPreviewModel {
  effectClass: KeyboardPreviewEffect
  rgbMode: number
  isOff: boolean
  brightnessRatio: number
  durationMs: number
  direction: 0 | 1
  activeColor: string
  allZonesSelected: boolean
  zones: { color: string; isSelected: boolean }[]
}

// Negative phase fraction for a column so CSS animations progress Left->Right (0) or Right->Left (1).
export function columnPhaseDelayRatio(col: number, totalCols: number, direction: 0 | 1): number {
  const safeTotal = Math.max(1, totalCols)
  const clampedCol = Math.max(0, Math.min(safeTotal - 1, col))
  const dirCol = direction === 1 ? clampedCol : (safeTotal - 1 - clampedCol)
  return -dirCol / safeTotal
}

export function computeKeyboardPreview(
  keyboard: {
    zoneCount?: number
    effects?: number[]
    rgbMode?: number
    zoneColors?: string[]
    activeColor?: string | null
    selectedZone?: number
    brightness?: number
    speed?: number
    direction?: number
  } | undefined,
  controls: { id: string; value?: unknown; accent?: string | null }[] = []
): KeyboardPreviewModel {
  const count = Number.isInteger(keyboard?.zoneCount) && (keyboard?.zoneCount ?? 0) >= 1 && (keyboard?.zoneCount ?? 0) <= 4
    ? (keyboard!.zoneCount as number)
    : 4

  let rgbMode = typeof keyboard?.rgbMode === 'number' && keyboard.rgbMode >= 0 && keyboard.rgbMode <= 8
    ? keyboard.rgbMode
    : -1
  if (rgbMode < 0) {
    const modeCtrl = controls.find(c => c.id === 'rgb.mode')
    const idx = typeof modeCtrl?.value === 'number' ? modeCtrl.value : 0
    const effects = keyboard?.effects
    rgbMode = effects && idx >= 0 && idx < effects.length ? effects[idx] : (idx >= 0 && idx <= 8 ? idx : 0)
  }

  const brightnessCtrl = controls.find(c => c.id === 'rgb.brightness')
  const rawBrightness = typeof keyboard?.brightness === 'number'
    ? keyboard.brightness
    : typeof brightnessCtrl?.value === 'number' ? brightnessCtrl.value : 100
  const brightness = Math.max(0, Math.min(100, Math.round(rawBrightness)))

  const speedCtrl = controls.find(c => c.id === 'rgb.speed')
  const rawSpeed = typeof keyboard?.speed === 'number'
    ? keyboard.speed
    : typeof speedCtrl?.value === 'number' ? speedCtrl.value : 50
  const speed = Math.max(1, Math.min(100, Math.round(rawSpeed)))

  const dirCtrl = controls.find(c => c.id === 'rgb.direction')
  const rawDir = typeof keyboard?.direction === 'number' ? keyboard.direction : dirCtrl?.value
  const direction: 0 | 1 = rawDir === 1 ? 1 : 0

  const zoneColors: string[] = []
  for (let i = 0; i < count; i++) {
    const ctrl = controls.find(c => c.id === `rgb.zone${i}`)
    zoneColors.push(validHexColor(keyboard?.zoneColors?.[i] ?? ctrl?.accent, '#00e6b4'))
  }

  const colorCtrl = controls.find(c => c.id === 'rgb.color')
  const activeColor = validHexColor(keyboard?.activeColor ?? colorCtrl?.value ?? zoneColors[0], '#00e6b4')

  let selectedZone = typeof keyboard?.selectedZone === 'number' ? keyboard.selectedZone : -2
  if (selectedZone < -1 || selectedZone >= count) {
    const activeBtn = Array.from({ length: count }, (_, i) => i).find(i => controls.find(c => c.id === `rgb.zone${i}`)?.value === true)
    selectedZone = activeBtn !== undefined ? activeBtn : -1
  }

  const allCtrl = controls.find(c => c.id === 'rgb.all')
  const allZonesSelected = rgbMode === 0 && (selectedZone === -1 || allCtrl?.value === true)

  const isOff = rgbMode === 8 || brightness === 0
  const effectClass: KeyboardPreviewEffect = isOff ? 'rgb-fx-off' : (EFFECT_CLASSES[rgbMode] ?? 'rgb-fx-static')

  const durationMs = (rgbMode === 6 || rgbMode === 7)
    ? Math.round(2800 - ((speed - 1) / 99) * 1900)
    : Math.round(4200 - ((speed - 1) / 99) * 3100)

  const zones = zoneColors.map((zColor, i) => ({
    color: rgbMode === 0 ? zColor : activeColor,
    isSelected: rgbMode === 0 && (selectedZone === i),
  }))

  return {
    effectClass,
    rgbMode,
    isOff,
    brightnessRatio: rgbMode === 8 ? 0 : brightness / 100,
    durationMs,
    direction,
    activeColor,
    allZonesSelected,
    zones,
  }
}

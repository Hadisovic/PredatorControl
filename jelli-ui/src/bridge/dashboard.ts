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
    mode: controls.filter(c => c.id === 'rgb.mode'),
    zones,
    presets: controls.filter(c => /^rgb\.preset\d+$/.test(c.id)),
    remaining: controls.filter(c => c.id !== 'rgb.mode' && c.id !== 'rgb.all' && !/^rgb\.zone\d+$/.test(c.id) && !/^rgb\.preset\d+$/.test(c.id))
  }
}

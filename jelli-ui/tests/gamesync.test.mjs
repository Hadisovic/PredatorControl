import { test } from 'node:test'
import assert from 'node:assert/strict'
import {
  DONT_CHANGE_BYTE,
  createDefaultGameProfile,
  extractGameSyncCapabilities,
  filterRunningApps,
  gameSyncStatusLabel,
  normalizeGameProfile,
  rgbChannelsToHex,
  hexToRgbChannels,
  rgbEffectUsesBrightness,
  rgbEffectUsesColor,
  rgbEffectUsesSpeed,
  summarizeGameProfile,
} from '../src/bridge/gamesync.ts'

test('default GameProfile uses 255 for PowerMode and FanMode and -1 for optional overrides', () => {
  const p = createDefaultGameProfile('Cyberpunk2077.exe')
  assert.equal(p.executableName, 'Cyberpunk2077.exe')
  assert.equal(p.displayName, 'Cyberpunk2077')
  assert.equal(p.powerMode, DONT_CHANGE_BYTE)
  assert.equal(p.fanMode, DONT_CHANGE_BYTE)
  assert.equal(p.cpuFanSpeed, -1)
  assert.equal(p.gpuFanSpeed, -1)
  assert.equal(p.refreshRate, -1)
  assert.equal(p.batteryLimit, -1)
  assert.equal(p.rgbMode, -1)
  assert.equal(p.rgbProfileName, '')
  assert.equal(p.lockWinKey, -1)
  assert.equal(p.lcdOverdrive, -1)
})

test('normalizeGameProfile clamps custom fan speeds and clears unused fields', () => {
  const caps = {
    supportsCustomFan: true,
    cpuMin: 25,
    cpuMax: 90,
    gpuMin: 30,
    gpuMax: 95,
    supportsBatteryControl: true,
    supportsLcdOverdrive: true,
    supportsRgbBrightness: true,
    supportsRgbSpeed: true,
  }

  const customFan = normalizeGameProfile({
    executableName: 'eldenring.exe',
    displayName: 'Elden Ring',
    powerMode: 5,
    fanMode: 3,
    cpuFanSpeed: 5,
    gpuFanSpeed: 120,
    rgbMode: 0,
    rgbProfileName: 'Cyberpunk',
    rgbR: 255,
    rgbG: 0,
    rgbB: 0,
    rgbBrightness: 140,
    rgbSpeed: 80,
  }, caps)

  assert.equal(customFan.cpuFanSpeed, 25)
  assert.equal(customFan.gpuFanSpeed, 95)
  assert.equal(customFan.rgbProfileName, 'Cyberpunk')
  assert.equal(customFan.rgbBrightness, 100)
  // Static uses no speed and saved 4-zone profile suppresses single-color RGB channels.
  assert.equal(customFan.rgbSpeed, -1)
  assert.equal(customFan.rgbR, -1)
  assert.equal(customFan.rgbG, -1)
  assert.equal(customFan.rgbB, -1)

  const autoFan = normalizeGameProfile({
    executableName: 'eldenring.exe',
    fanMode: 1,
    cpuFanSpeed: 70,
    gpuFanSpeed: 75,
    rgbMode: 2,
    rgbProfileName: 'Cyberpunk',
    rgbR: 12,
    rgbSpeed: 65,
  }, caps)
  assert.equal(autoFan.cpuFanSpeed, -1)
  assert.equal(autoFan.gpuFanSpeed, -1)
  assert.equal(autoFan.rgbProfileName, '')
  assert.equal(autoFan.rgbR, -1)
  assert.equal(autoFan.rgbSpeed, 65)
})

test('extractGameSyncCapabilities gates controls by live compatibility and keyboard data', () => {
  const caps = extractGameSyncCapabilities({
    compatibility: {
      identity: {
        manufacturer: 'Acer', model: 'PHN16-71', normalizedModel: 'PHN16-71',
        family: 'PredatorHeliosNeo', sku: '', biosVersion: '', biosReleaseDate: '',
        boardProduct: '', boardVersion: '',
      },
      chassisFamily: 'predator',
      profileId: 'phn16-71',
      explanation: 'ok',
      results: {},
      powerModes: [
        { value: 0, label: 'Quiet', onAc: true, onBattery: true },
        { value: 1, label: 'Balanced', onAc: true, onBattery: true },
        { value: 5, label: 'Turbo', onAc: true, onBattery: false },
      ],
      gpuModeMask: 3,
      cooling: {
        fanCount: 2,
        autoSupported: true,
        maxSupported: true,
        manualSupported: false,
        fanCurveSupported: false,
        coolBoostSupported: true,
      },
      supportsLcdOverdrive: false,
      supportsBatteryControl: true,
    },
    keyboard: {
      kind: 'rgb',
      supportsRgb: true,
      zoneCount: 4,
      effects: [0, 1, 2, 8],
      supportsBrightness: true,
      supportsEffectSpeed: true,
      evidence: '',
      notice: '',
    },
    gameSync: {
      enabled: true,
      activeExe: null,
      profiles: [],
      rgbProfiles: ['Teal (Default)', 'Cyberpunk'],
      maxRefreshHz: 165,
      cpuMin: 20,
      cpuMax: 100,
      gpuMin: 25,
      gpuMax: 100,
    },
  })

  assert.equal(caps.powerModes.length, 3)
  assert.equal(caps.supportsAutoFan, true)
  assert.equal(caps.supportsMaxFan, true)
  assert.equal(caps.supportsCustomFan, false)
  assert.equal(caps.supportsLcdOverdrive, false)
  assert.equal(caps.supportsBatteryControl, true)
  assert.equal(caps.supportsRgb, true)
  assert.equal(caps.zoneCount, 4)
  assert.deepEqual(caps.rgbEffects, [0, 1, 2, 8])
  assert.equal(caps.maxRefreshHz, 165)
  assert.equal(caps.cpuMin, 20)
  assert.equal(caps.gpuMin, 25)
  assert.deepEqual(caps.rgbProfiles, ['Teal (Default)', 'Cyberpunk'])
})

test('status pill, summary tags, RGB helpers, and running apps search filter work consistently', () => {
  const prof = createDefaultGameProfile('valorant.exe', 'VALORANT')
  prof.powerMode = 5
  prof.fanMode = 2
  prof.refreshRate = 165

  const caps = extractGameSyncCapabilities({
    compatibility: {
      identity: {
        manufacturer: 'Acer', model: '', normalizedModel: '', family: '', sku: '',
        biosVersion: '', biosReleaseDate: '', boardProduct: '', boardVersion: '',
      },
      chassisFamily: 'predator',
      profileId: 'test',
      explanation: '',
      results: {},
      powerModes: [{ value: 5, label: 'Turbo', onAc: true, onBattery: false }],
      gpuModeMask: 0,
    },
  })

  assert.deepEqual(summarizeGameProfile(prof, caps), ['Turbo', 'Max fan', '165 Hz'])
  assert.deepEqual(summarizeGameProfile(createDefaultGameProfile('idle.exe'), caps), ["Don't change (inherit)"])

  assert.equal(gameSyncStatusLabel({ enabled: false, activeExe: null, profiles: [prof], rgbProfiles: [], maxRefreshHz: 60 }), 'Disabled')
  assert.equal(gameSyncStatusLabel({ enabled: true, activeExe: null, profiles: [prof], rgbProfiles: [], maxRefreshHz: 60 }), 'Monitoring')
  assert.equal(gameSyncStatusLabel({ enabled: true, activeExe: 'VALORANT.EXE', profiles: [prof], rgbProfiles: [], maxRefreshHz: 60 }), 'Active · VALORANT')

  assert.equal(rgbEffectUsesColor(0), true)
  assert.equal(rgbEffectUsesColor(2), false)
  assert.equal(rgbEffectUsesColor(8), false)
  assert.equal(rgbEffectUsesSpeed(0), false)
  assert.equal(rgbEffectUsesSpeed(1), true)
  assert.equal(rgbEffectUsesBrightness(8), false)

  assert.equal(rgbChannelsToHex(0, 200, 160), '#00c8a0')
  assert.deepEqual(hexToRgbChannels('#ff1744'), { r: 255, g: 23, b: 68 })

  const apps = [
    { exeName: 'Cyberpunk2077.exe', title: 'Cyberpunk 2077' },
    { exeName: 'Code.exe', title: 'Visual Studio Code' },
  ]
  assert.deepEqual(filterRunningApps(apps, 'cyber').map(a => a.exeName), ['Cyberpunk2077.exe'])
  assert.deepEqual(filterRunningApps(apps, 'studio').map(a => a.exeName), ['Code.exe'])
  assert.equal(filterRunningApps(apps, '').length, 2)
})

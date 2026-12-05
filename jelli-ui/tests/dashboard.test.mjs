import {test} from 'node:test'
import assert from 'node:assert/strict'
import {tabs, restoreTab, sectionTab, visibleSectionsForTab, canPreviewZones, canShowChassisLogo, canShowLightbar, formatCapabilityStatus, deviceBrand, powerProfileSummary, groupRgbControls} from '../src/bridge/dashboard.ts'

test('old tab preferences migrate without dropping keyboard navigation', () => {
  assert.equal(restoreTab('System'), 'Overview')
  assert.equal(restoreTab('Cooling'), 'Hardware')
  assert.equal(restoreTab('Lighting'), 'Keyboard')
  assert.equal(restoreTab('unrecognised'), 'Overview')
  tabs.forEach(tab => assert.equal(restoreTab(tab), tab))
})
test('every backend section has a deliberate dashboard home', () => {
  for (const id of ['power', 'fans', 'hardware']) assert.equal(sectionTab(id), 'Hardware')
  for (const id of ['keyboard', 'rgb', 'chassisLogo', 'lightbar', 'keyboardProfile']) assert.equal(sectionTab(id), 'Keyboard')
  for (const id of ['battery', 'display', 'gpu']) assert.equal(sectionTab(id), 'Overview')
  for (const id of ['app', 'compatibility']) assert.equal(sectionTab(id), 'Settings')
  assert.equal(sectionTab('games'), 'Games')
})
test('binary and unknown keyboards cannot show fake RGB zones', () => {
  const ids = ['rgb.zone0', 'rgb.zone1', 'rgb.zone2', 'rgb.zone3']
  assert.equal(canPreviewZones(false, ids), false)
  assert.equal(canPreviewZones(true, ids.slice(0, 3)), false)
  assert.equal(canPreviewZones(true, ids), true)
})

test('branding uses authoritative backend family, including unknown and non-Acer fallback', () => {
  assert.equal(deviceBrand('nitro'), 'NITRO')
  assert.equal(deviceBrand('predator'), 'PREDATOR')
  assert.equal(deviceBrand('unsupported'), 'ACER')
  assert.equal(deviceBrand('genericAcer'), 'ACER')
  assert.equal(deviceBrand(undefined), 'ACER')
  assert.equal(deviceBrand('Nitro AN515-58'), 'ACER')
})
test('RGB previews require actual supported zone controls and explicit zone count', () => {
  assert.equal(canPreviewZones(true, ['rgb.zone0', 'rgb.zone1'], 2), true)
  assert.equal(canPreviewZones(true, ['rgb.zone0'], 2), false)
  assert.equal(canPreviewZones(false, ['rgb.zone0', 'rgb.zone1'], 2), false)
  assert.equal(canPreviewZones(true, ['rgb.zone0'], 0), false)
  assert.equal(sectionTab('compatibility'), 'Settings')
})
test('Nitro performance selector tracks active profile and disabled AC-only modes', () => {
  const onAc = powerProfileSummary('Performance', [
    {id: 'power.quiet', label: 'Quiet', kind: 'button', enabled: true, active: false},
    {id: 'power.balanced', label: 'Default', kind: 'button', enabled: true, active: false},
    {id: 'power.performance', label: 'Performance', kind: 'button', enabled: true, active: true},
    {id: 'power.ac', label: 'When plugged in', kind: 'select', enabled: true},
  ])
  assert.equal(onAc.activeLabel, 'Performance')
  assert.deepEqual(onAc.enabledIds, ['power.quiet', 'power.balanced', 'power.performance'])
  assert.deepEqual(onAc.disabledIds, [])

  const onBattery = powerProfileSummary('Default', [
    {id: 'power.quiet', label: 'Quiet', kind: 'button', enabled: false, active: false},
    {id: 'power.balanced', label: 'Default', kind: 'button', enabled: true, active: true},
    {id: 'power.performance', label: 'Performance', kind: 'button', enabled: false, active: false},
  ])
  assert.equal(onBattery.activeLabel, 'Default')
  assert.deepEqual(onBattery.enabledIds, ['power.balanced'])
  assert.deepEqual(onBattery.disabledIds, ['power.quiet', 'power.performance'])
})

test('RGB zones have a dedicated ordered row and presets retain backend identity', () => {
  const controls = ['rgb.preset0','rgb.zone3','rgb.mode','rgb.zone1','rgb.all','rgb.zone0','rgb.zone2','rgb.preset1','rgb.color','rgb.profile','rgb.profile.save'].map(id => ({id, enabled: id !== 'rgb.zone1', value: id === 'rgb.all'}))
  const groups = groupRgbControls(controls, 4)
  assert.deepEqual(groups.zones.map(c => c.id), ['rgb.all','rgb.zone0','rgb.zone1','rgb.zone2','rgb.zone3'])
  assert.deepEqual(groups.presets.map(c => c.id), ['rgb.preset0','rgb.preset1'])
  assert.equal(groups.zones[2], controls.find(c => c.id === 'rgb.zone1'))
  assert.equal(groups.zones[0].value, true)
  assert.deepEqual(groups.remaining.map(c => c.id), ['rgb.color','rgb.profile','rgb.profile.save'])
  assert.deepEqual(groupRgbControls(controls, 2).zones.map(c => c.id), ['rgb.all','rgb.zone0','rgb.zone1'])
  assert.deepEqual(groupRgbControls(controls, 0).zones, [])
  assert.deepEqual(groupRgbControls(controls, 5).zones, [])
})

test('single, three and four-zone keyboards use only the controls supplied by the backend', () => {
  for (const count of [1, 3, 4]) {
    const ids = ['rgb.all', ...Array.from({length: count}, (_, i) => `rgb.zone${i}`)]
    const controls = ids.map(id => ({id, enabled: true}))
    assert.deepEqual(groupRgbControls(controls, count).zones.map(c => c.id), ids)
    assert.equal(canPreviewZones(true, ids, count), true)
    assert.equal(canPreviewZones(false, ids, count), false)
  }
  assert.equal(canPreviewZones(true, ['rgb.zone0'], 128), false)
  assert.equal(canPreviewZones(true, ['rgb.zone0'], 1.5), false)
})

test('unreadable active performance mode is displayed as unavailable', () => {
  assert.equal(powerProfileSummary(undefined, []).activeLabel, 'N/A')
  assert.equal(powerProfileSummary('Turbo', [
    {id: 'power.balanced', label: 'Default', kind: 'button', enabled: true},
  ]).activeLabel, 'N/A')
})

test('chassis logo controls are gated by backend support and capability statuses format clearly', () => {
  assert.equal(canShowChassisLogo(undefined), false)
  assert.equal(canShowChassisLogo({supported: false}), false)
  assert.equal(canShowChassisLogo({supported: true}), true)
  assert.match(formatCapabilityStatus('restrictedByPowerState', 'AC required', 'ac-only'), /Restricted by power state.*\[ac-only\]: AC required/)
  assert.match(formatCapabilityStatus('restrictedByPowerState', 'Charge >= 40%', 'battery-below-40'), /battery below 40%/)
  assert.match(formatCapabilityStatus('restrictedByPowerState', 'Use 330W AC', 'usb-pd-partial-power'), /USB-C PD partial power/)
  assert.match(formatCapabilityStatus('restrictedByFirmware'), /Restricted by firmware/)
  assert.match(formatCapabilityStatus('temporarilyUnavailable'), /Temporarily unavailable/)
  assert.match(formatCapabilityStatus('notYetVerified'), /Not yet verified/)
})

test('dynamic Keyboard tab filtering hides unsupported rgb/chassisLogo/lightbar without mutating inputs', () => {
  const sections = [
    {id: 'rgb'},
    {id: 'chassisLogo'},
    {id: 'lightbar'},
    {id: 'keyboardProfile'},
    {id: 'power'},
  ]
  const snapshot = JSON.stringify(sections)
  assert.equal(canShowLightbar({supported: false}), false)
  assert.equal(canShowLightbar({supported: true}), true)
  assert.deepEqual(
    visibleSectionsForTab('Keyboard', sections, {supportsRgb: true, chassisLighting: {supported: true}, lightbar: {supported: false}}).map(s => s.id),
    ['rgb', 'chassisLogo', 'keyboardProfile']
  )
  assert.deepEqual(
    visibleSectionsForTab('Keyboard', sections, {supportsRgb: false, chassisLighting: {supported: false}, lightbar: {supported: true}}).map(s => s.id),
    ['lightbar', 'keyboardProfile']
  )
  assert.equal(JSON.stringify(sections), snapshot)
})

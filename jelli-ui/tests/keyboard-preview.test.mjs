import { test } from 'node:test'
import assert from 'node:assert/strict'
import { computeKeyboardPreview } from '../src/bridge/dashboard.ts'

test('static preview maps per-zone colors, brightness, and selected zone highlight', () => {
  const model = computeKeyboardPreview({
    zoneCount: 4,
    rgbMode: 0,
    zoneColors: ['#ffffff', '#ff0000', '#00e6b4', '#aa00ff'],
    selectedZone: 1,
    brightness: 60,
    speed: 50,
  })
  assert.equal(model.effectClass, 'rgb-fx-static')
  assert.equal(model.isOff, false)
  assert.equal(model.brightnessRatio, 0.6)
  assert.deepEqual(model.zones, [
    { color: '#ffffff', isSelected: false },
    { color: '#ff0000', isSelected: true },
    { color: '#00e6b4', isSelected: false },
    { color: '#aa00ff', isSelected: false },
  ])
})

test('animated and rainbow effects resolve effect classes, speed duration, and off state', () => {
  const neon = computeKeyboardPreview({ zoneCount: 4, rgbMode: 2, brightness: 100, speed: 100 })
  assert.equal(neon.effectClass, 'rgb-fx-neon')
  assert.equal(neon.durationMs, 1100)

  const wave = computeKeyboardPreview({ zoneCount: 4, rgbMode: 3, brightness: 80, speed: 1 })
  assert.equal(wave.effectClass, 'rgb-fx-wave')
  assert.equal(wave.durationMs, 4200)

  const breathe = computeKeyboardPreview({ zoneCount: 4, rgbMode: 1, activeColor: '#ff7800', brightness: 90, speed: 50 })
  assert.equal(breathe.effectClass, 'rgb-fx-breathing')
  assert.ok(breathe.zones.every(z => z.color === '#ff7800' && z.isSelected === false))

  const off = computeKeyboardPreview({ zoneCount: 4, rgbMode: 8, brightness: 100, speed: 50 })
  assert.equal(off.effectClass, 'rgb-fx-off')
  assert.equal(off.isOff, true)
  assert.equal(off.brightnessRatio, 0)

  const zeroBright = computeKeyboardPreview({ zoneCount: 4, rgbMode: 0, brightness: 0 })
  assert.equal(zeroBright.effectClass, 'rgb-fx-off')
  assert.equal(zeroBright.isOff, true)
})

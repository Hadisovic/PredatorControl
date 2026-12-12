import { useMemo, type CSSProperties } from 'react'
import { send } from '../../bridge/client'
import { columnPhaseDelayRatio, computeKeyboardPreview } from '../../bridge/dashboard'
import type { Control, State } from '../../bridge/types'

export function KeyboardPreview({
  keyboard,
  controls,
}: {
  keyboard: State['keyboard']
  controls: Control[]
}) {
  const preview = useMemo(() => computeKeyboardPreview(keyboard, controls), [keyboard, controls])
  const count = preview.zones.length
  const totalCols = count * 4
  const centerCol = (totalCols - 1) / 2

  return (
    <div
      className={`keyboard-preview ${preview.effectClass} ${preview.direction === 1 ? 'dir-rtl' : 'dir-ltr'}${preview.isOff ? ' is-off' : ''}`}
      style={{
        '--kb-duration': `${preview.durationMs}ms`,
        '--kb-brightness': String(preview.brightnessRatio),
        '--kb-active-color': preview.activeColor,
      } as CSSProperties}
      aria-label="Keyboard lighting zones"
    >
      {preview.zones.map((zone, z) => (
        <button
          key={z}
          type="button"
          className={zone.isSelected ? 'zone-selected' : undefined}
          style={{
            '--zone-color': zone.color,
            '--zone-idx': String(z),
          } as CSSProperties}
          aria-label={`Select zone ${z + 1}`}
          onClick={() => send('control', { id: `rgb.zone${z}`, value: null })}
        >
          {Array.from({ length: 12 }, (_, i) => {
            const col = z * 4 + (i % 4)
            const centerDist = Math.abs(col - centerCol)
            const twinkleSlot = ((z * 12 + i) * 7) % 12
            const colPhase = columnPhaseDelayRatio(col, totalCols, preview.direction)
            return (
              <i
                key={i}
                style={{
                  '--col-idx': String(col),
                  '--col-phase': String(colPhase),
                  '--center-dist': String(centerDist),
                  '--twinkle-slot': String(twinkleSlot),
                } as CSSProperties}
              />
            )
          })}
        </button>
      ))}
    </div>
  )
}

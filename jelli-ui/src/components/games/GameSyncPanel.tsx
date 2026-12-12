import { useEffect, useMemo, useRef, useState, type KeyboardEvent as ReactKeyboardEvent } from 'react'
import { reportError, request } from '../../bridge/client'
import {
  DONT_CHANGE_BYTE,
  RGB_EFFECT_NAMES,
  createDefaultGameProfile,
  defaultDisplayName,
  extractGameSyncCapabilities,
  filterRunningApps,
  gameSyncStatusLabel,
  hexToRgbChannels,
  normalizeGameProfile,
  rgbChannelsToHex,
  rgbEffectUsesBrightness,
  rgbEffectUsesColor,
  rgbEffectUsesSpeed,
  summarizeGameProfile,
} from '../../bridge/gamesync'
import type { GameProfile, RunningAppInfo, State } from '../../bridge/types'

export function GameSyncPanel({ state }: { state: State }) {
  const gs = state.gameSync
  const caps = useMemo(() => extractGameSyncCapabilities(state), [state])
  const profiles = useMemo(() => gs?.profiles ?? [], [gs?.profiles])
  const enabled = gs?.enabled ?? false
  const activeExe = gs?.activeExe ?? null

  const [toggling, setToggling] = useState(false)
  const [browsing, setBrowsing] = useState(false)
  const [pickerOpen, setPickerOpen] = useState(false)
  const [loadingApps, setLoadingApps] = useState(false)
  const [runningApps, setRunningApps] = useState<RunningAppInfo[]>([])
  const [searchQuery, setSearchQuery] = useState('')
  const [draft, setDraft] = useState<GameProfile | null>(null)
  const [saving, setSaving] = useState(false)
  const [savedBanner, setSavedBanner] = useState(false)
  const [confirmRemoveExe, setConfirmRemoveExe] = useState<string | null>(null)
  const [removingExe, setRemovingExe] = useState<string | null>(null)
  const [localError, setLocalError] = useState('')

  const savedTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null)
  const prevProfileExesRef = useRef<Set<string>>(new Set(profiles.map(p => p.executableName.toLowerCase())))
  const awaitingBrowseAddRef = useRef(false)

  useEffect(() => () => {
    if (savedTimerRef.current) clearTimeout(savedTimerRef.current)
  }, [])

  // Auto-open newly added profile after Browse .exe completes
  useEffect(() => {
    const currentSet = new Set(profiles.map(p => p.executableName.toLowerCase()))
    if (awaitingBrowseAddRef.current) {
      const added = profiles.find(p => !prevProfileExesRef.current.has(p.executableName.toLowerCase()))
      if (added) {
        awaitingBrowseAddRef.current = false
        setDraft(normalizeGameProfile(added, caps))
        setSavedBanner(false)
        setConfirmRemoveExe(null)
      }
    }
    prevProfileExesRef.current = currentSet
  }, [profiles, caps])

  // Keep Escape closing inline picker first, then editor, without collapsing Jelli.
  useEffect(() => {
    if (!pickerOpen && !draft) return
    const onWindowKeyDown = (e: globalThis.KeyboardEvent) => {
      if (e.key !== 'Escape') return
      e.stopImmediatePropagation()
      e.preventDefault()
      if (pickerOpen) {
        setPickerOpen(false)
      } else if (draft) {
        setDraft(null)
        setConfirmRemoveExe(null)
        setSavedBanner(false)
      }
    }
    window.addEventListener('keydown', onWindowKeyDown, { capture: true })
    return () => window.removeEventListener('keydown', onWindowKeyDown, { capture: true })
  }, [pickerOpen, draft])

  const handleEscape = (e: ReactKeyboardEvent, close: () => void) => {
    if (e.key === 'Escape') {
      e.stopPropagation()
      e.preventDefault()
      close()
    }
  }

  const toggleEnabled = async () => {
    if (toggling) return
    setToggling(true)
    setLocalError('')
    try {
      await request('control', { id: 'games.enabled', value: !enabled })
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e)
      setLocalError(msg)
      reportError(e)
    } finally {
      setToggling(false)
    }
  }

  const handleBrowse = async () => {
    if (browsing) return
    setBrowsing(true)
    setLocalError('')
    awaitingBrowseAddRef.current = true
    try {
      await request('control', { id: 'games.browse', value: null })
    } catch (e) {
      awaitingBrowseAddRef.current = false
      const msg = e instanceof Error ? e.message : String(e)
      setLocalError(msg)
      reportError(e)
    } finally {
      setBrowsing(false)
    }
  }

  const loadRunningApps = async () => {
    setLoadingApps(true)
    setLocalError('')
    try {
      const result = await request('control', { id: 'games.processes', value: null }) as unknown as RunningAppInfo[] | null
      setRunningApps(Array.isArray(result) ? result : [])
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e)
      setLocalError(msg)
      reportError(e)
    } finally {
      setLoadingApps(false)
    }
  }

  const togglePicker = () => {
    if (pickerOpen) {
      setPickerOpen(false)
      return
    }
    setSearchQuery('')
    setPickerOpen(true)
    void loadRunningApps()
  }

  const openEditor = (profile: GameProfile) => {
    setPickerOpen(false)
    setConfirmRemoveExe(null)
    setSavedBanner(false)
    setLocalError('')
    setDraft(normalizeGameProfile(profile, caps))
  }

  const handlePickApp = async (app: RunningAppInfo) => {
    const existing = profiles.find(p => p.executableName.toLowerCase() === app.exeName.toLowerCase())
    if (existing) {
      openEditor(existing)
      return
    }
    const fresh = createDefaultGameProfile(app.exeName, app.title || defaultDisplayName(app.exeName))
    setPickerOpen(false)
    setDraft(normalizeGameProfile(fresh, caps))
    setSavedBanner(false)
    setLocalError('')
    try {
      await request('control', { id: 'games.save', value: fresh })
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e)
      setLocalError(msg)
      reportError(e)
    }
  }

  const handleSave = async () => {
    if (!draft || saving) return
    setSaving(true)
    setLocalError('')
    const normalized = normalizeGameProfile(draft, caps)
    try {
      await request('control', { id: 'games.save', value: normalized })
      setDraft(normalized)
      setSavedBanner(true)
      if (savedTimerRef.current) clearTimeout(savedTimerRef.current)
      savedTimerRef.current = setTimeout(() => setSavedBanner(false), 1500)
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e)
      setLocalError(msg)
      reportError(e)
    } finally {
      setSaving(false)
    }
  }

  const handleRemove = async (exeName: string) => {
    if (removingExe) return
    setRemovingExe(exeName)
    setLocalError('')
    try {
      await request('control', { id: 'games.remove', value: exeName })
      setConfirmRemoveExe(null)
      if (draft && draft.executableName.toLowerCase() === exeName.toLowerCase()) {
        setDraft(null)
        setSavedBanner(false)
      }
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e)
      setLocalError(msg)
      reportError(e)
    } finally {
      setRemovingExe(null)
    }
  }

  const statusText = gameSyncStatusLabel(gs, state.gameSyncStatus)
  const isActiveGame = Boolean(enabled && activeExe)
  const filteredApps = useMemo(() => filterRunningApps(runningApps, searchQuery), [runningApps, searchQuery])

  const patchDraft = (patch: Partial<GameProfile>) => {
    setSavedBanner(false)
    setDraft(prev => (prev ? { ...prev, ...patch } : prev))
  }

  const refreshChoices = useMemo(() => {
    const opts = [
      { value: -1, label: "Don't Change" },
      { value: 60, label: '60 Hz' },
    ]
    if (caps.maxRefreshHz > 60) {
      opts.push({ value: caps.maxRefreshHz, label: `${caps.maxRefreshHz} Hz (Max)` })
    }
    if (draft && draft.refreshRate > 0 && !opts.some(o => o.value === draft.refreshRate)) {
      opts.push({ value: draft.refreshRate, label: `${draft.refreshRate} Hz` })
    }
    return opts
  }, [caps.maxRefreshHz, draft])

  const fanChoices = useMemo(() => {
    const opts: { value: number; label: string }[] = [{ value: DONT_CHANGE_BYTE, label: "Don't Change" }]
    if (caps.supportsAutoFan) opts.push({ value: 1, label: 'Auto' })
    if (caps.supportsMaxFan) opts.push({ value: 2, label: 'Max' })
    if (caps.supportsCustomFan) opts.push({ value: 3, label: 'Custom' })
    if (draft && draft.fanMode !== DONT_CHANGE_BYTE && !opts.some(o => o.value === draft.fanMode)) {
      opts.push({ value: draft.fanMode, label: `Saved (${draft.fanMode})` })
    }
    return opts
  }, [caps.supportsAutoFan, caps.supportsMaxFan, caps.supportsCustomFan, draft])

  const powerChoices = useMemo(() => {
    const opts: { value: number; label: string }[] = [{ value: DONT_CHANGE_BYTE, label: "Don't Change" }]
    for (const m of caps.powerModes) {
      opts.push({ value: m.value, label: m.label })
    }
    if (draft && draft.powerMode !== DONT_CHANGE_BYTE && !opts.some(o => o.value === draft.powerMode)) {
      opts.push({ value: draft.powerMode, label: `Saved (${draft.powerMode})` })
    }
    return opts
  }, [caps.powerModes, draft])

  const rgbChoices = useMemo(() => {
    const opts: { value: number; label: string }[] = [{ value: -1, label: "Don't Change" }]
    for (const eff of caps.rgbEffects) {
      if (eff >= 0 && eff < RGB_EFFECT_NAMES.length) {
        opts.push({ value: eff, label: RGB_EFFECT_NAMES[eff] })
      }
    }
    if (draft && draft.rgbMode >= 0 && draft.rgbMode < RGB_EFFECT_NAMES.length && !opts.some(o => o.value === draft.rgbMode)) {
      opts.push({ value: draft.rgbMode, label: RGB_EFFECT_NAMES[draft.rgbMode] })
    }
    return opts
  }, [caps.rgbEffects, draft])

  const cpuSliderVal = draft
    ? Math.min(caps.cpuMax, Math.max(caps.cpuMin, draft.cpuFanSpeed >= 0 ? draft.cpuFanSpeed : Math.min(caps.cpuMax, Math.max(caps.cpuMin, 50))))
    : caps.cpuMin
  const gpuSliderVal = draft
    ? Math.min(caps.gpuMax, Math.max(caps.gpuMin, draft.gpuFanSpeed >= 0 ? draft.gpuFanSpeed : Math.min(caps.gpuMax, Math.max(caps.gpuMin, 50))))
    : caps.gpuMin

  const showRgbProfileSelector = draft !== null && draft.rgbMode === 0 && caps.zoneCount > 1 && caps.rgbProfiles.length > 0
  const selectedRgbProfile = draft?.rgbProfileName?.trim() ?? ''
  const showRgbColorPicker = draft !== null && rgbEffectUsesColor(draft.rgbMode) && !(draft.rgbMode === 0 && selectedRgbProfile.length > 0)
  const showRgbBrightness = draft !== null && rgbEffectUsesBrightness(draft.rgbMode) && caps.supportsRgbBrightness
  const showRgbSpeed = draft !== null && rgbEffectUsesSpeed(draft.rgbMode) && caps.supportsRgbSpeed

  return (
    <section className="hardware-card card-games">
      <div className="card-heading">
        <h2>Game Sync</h2>
        <span className={`status-pill ${isActiveGame ? 'active-game-pill' : ''}`}>{statusText}</span>
      </div>

      <button
        type="button"
        className="toggle-row"
        role="switch"
        aria-checked={enabled}
        disabled={toggling}
        onClick={() => void toggleEnabled()}
      >
        <span>Apply profiles when games launch</span>
        <span className={`switch ${enabled ? 'on' : ''}`}><i /></span>
      </button>

      <div className="games-toolbar">
        <button type="button" className="mode" disabled={browsing} onClick={() => void handleBrowse()}>
          {browsing ? 'Opening…' : '+ Browse .exe'}
        </button>
        <button
          type="button"
          className={`mode ${pickerOpen ? 'selected' : ''}`}
          aria-expanded={pickerOpen}
          onClick={togglePicker}
        >
          ⚡ Pick Running App
        </button>
      </div>

      {localError && (
        <p role="alert" className="operation-feedback failed">{localError}</p>
      )}

      {pickerOpen && (
        <div
          className="games-picker"
          role="region"
          aria-label="Running applications"
          onKeyDown={e => handleEscape(e, () => setPickerOpen(false))}
        >
          <div className="games-picker-bar">
            <input
              autoFocus
              type="text"
              className="games-search-input"
              placeholder="Search running apps or .exe…"
              aria-label="Search running applications"
              value={searchQuery}
              onChange={e => setSearchQuery(e.target.value)}
              onKeyDown={e => handleEscape(e, () => setPickerOpen(false))}
            />
            <button
              type="button"
              className="games-icon-btn"
              title="Refresh running apps"
              aria-label="Refresh running apps"
              disabled={loadingApps}
              onClick={() => void loadRunningApps()}
            >
              ↻
            </button>
            <button
              type="button"
              className="games-icon-btn"
              title="Close picker"
              aria-label="Close running apps picker"
              onClick={() => setPickerOpen(false)}
            >
              ×
            </button>
          </div>
          {loadingApps ? (
            <p className="footnote">Scanning running applications…</p>
          ) : filteredApps.length === 0 ? (
            <p className="footnote">
              {runningApps.length === 0 ? 'No windowed applications found.' : 'No matching applications.'}
            </p>
          ) : (
            <div className="games-picker-list">
              {filteredApps.map(app => {
                const isAdded = profiles.some(p => p.executableName.toLowerCase() === app.exeName.toLowerCase())
                return (
                  <button
                    key={`${app.exeName}-${app.title}`}
                    type="button"
                    className="games-picker-item"
                    onClick={() => void handlePickApp(app)}
                  >
                    <span className="games-picker-title">{app.title || defaultDisplayName(app.exeName)}</span>
                    <span className="games-picker-exe">
                      {app.exeName}{isAdded ? ' · Configured' : ''}
                    </span>
                  </button>
                )
              })}
            </div>
          )}
        </div>
      )}

      {draft === null ? (
        <>
          {profiles.length === 0 ? (
            <p className="muted games-empty">
              No game profiles configured yet. Browse for an .exe or pick a running app to switch power, fans, display, and RGB automatically.
            </p>
          ) : (
            <div className="games-list" role="list" aria-label="Configured game profiles">
              {profiles.map(p => {
                const isRunning = Boolean(activeExe && p.executableName.toLowerCase() === activeExe.toLowerCase())
                const tags = summarizeGameProfile(p, caps)
                const confirming = confirmRemoveExe?.toLowerCase() === p.executableName.toLowerCase()
                return (
                  <div
                    key={p.executableName}
                    role="listitem"
                    className={`games-profile-row ${isRunning ? 'is-running' : ''}`}
                  >
                    <button
                      type="button"
                      className="games-profile-main"
                      onClick={() => openEditor(p)}
                    >
                      <div className="games-profile-top">
                        <strong className="games-profile-name">{p.displayName || p.executableName}</strong>
                        {isRunning && <span className="game-active-badge">Active</span>}
                      </div>
                      <span className="games-profile-exe">{p.executableName}</span>
                      <span className="games-profile-tags">{tags.join(' · ')}</span>
                    </button>
                    <div className="games-profile-actions">
                      {confirming ? (
                        <>
                          <button
                            type="button"
                            className="games-danger-btn"
                            disabled={removingExe === p.executableName}
                            onClick={() => void handleRemove(p.executableName)}
                          >
                            {removingExe === p.executableName ? '…' : 'Confirm'}
                          </button>
                          <button
                            type="button"
                            className="games-subtle-btn"
                            onClick={() => setConfirmRemoveExe(null)}
                          >
                            Cancel
                          </button>
                        </>
                      ) : (
                        <button
                          type="button"
                          className="games-subtle-btn"
                          aria-label={`Remove ${p.displayName || p.executableName}`}
                          onClick={() => setConfirmRemoveExe(p.executableName)}
                        >
                          Remove
                        </button>
                      )}
                    </div>
                  </div>
                )
              })}
            </div>
          )}
        </>
      ) : (
        <div
          className="games-editor"
          role="region"
          aria-label={`Edit profile ${draft.displayName || draft.executableName}`}
          onKeyDown={e => handleEscape(e, () => {
            setDraft(null)
            setConfirmRemoveExe(null)
            setSavedBanner(false)
          })}
        >
          <div className="games-editor-header">
            <button
              type="button"
              className="games-subtle-btn"
              onClick={() => { setDraft(null); setConfirmRemoveExe(null); setSavedBanner(false) }}
            >
              ← Profiles
            </button>
            <span className="games-editor-exe" title={draft.executableName}>{draft.executableName}</span>
          </div>

          <label className="field">
            <span>Display Name</span>
            <input
              type="text"
              className="games-text-input"
              value={draft.displayName}
              maxLength={80}
              onChange={e => patchDraft({ displayName: e.target.value })}
              onKeyDown={e => handleEscape(e, () => setDraft(null))}
            />
          </label>

          <label className="field">
            <span>Power Mode</span>
            <select
              value={draft.powerMode}
              onChange={e => patchDraft({ powerMode: Number(e.target.value) })}
              onKeyDown={e => handleEscape(e, () => setDraft(null))}
            >
              {powerChoices.map(opt => (
                <option key={opt.value} value={opt.value}>{opt.label}</option>
              ))}
            </select>
          </label>

          <label className="field">
            <span>Fan Mode</span>
            <select
              value={draft.fanMode}
              onChange={e => {
                const mode = Number(e.target.value)
                patchDraft({
                  fanMode: mode,
                  cpuFanSpeed: mode === 3 ? cpuSliderVal : -1,
                  gpuFanSpeed: mode === 3 ? gpuSliderVal : -1,
                })
              }}
              onKeyDown={e => handleEscape(e, () => setDraft(null))}
            >
              {fanChoices.map(opt => (
                <option key={opt.value} value={opt.value}>{opt.label}</option>
              ))}
            </select>
          </label>

          {draft.fanMode === 3 && caps.supportsCustomFan && (
            <div className="games-fan-sliders">
              <label className="games-range-field">
                <span>CPU Fan ({cpuSliderVal}%)</span>
                <input
                  type="range"
                  min={caps.cpuMin}
                  max={caps.cpuMax}
                  value={cpuSliderVal}
                  onChange={e => patchDraft({ cpuFanSpeed: Number(e.target.value) })}
                />
              </label>
              <label className="games-range-field">
                <span>GPU Fan ({gpuSliderVal}%)</span>
                <input
                  type="range"
                  min={caps.gpuMin}
                  max={caps.gpuMax}
                  value={gpuSliderVal}
                  onChange={e => patchDraft({ gpuFanSpeed: Number(e.target.value) })}
                />
              </label>
            </div>
          )}

          <label className="field">
            <span>Refresh Rate</span>
            <select
              value={draft.refreshRate}
              onChange={e => patchDraft({ refreshRate: Number(e.target.value) })}
              onKeyDown={e => handleEscape(e, () => setDraft(null))}
            >
              {refreshChoices.map(opt => (
                <option key={opt.value} value={opt.value}>{opt.label}</option>
              ))}
            </select>
          </label>

          {caps.supportsLcdOverdrive && (
            <label className="field">
              <span>LCD Overdrive</span>
              <select
                value={draft.lcdOverdrive}
                onChange={e => patchDraft({ lcdOverdrive: Number(e.target.value) })}
                onKeyDown={e => handleEscape(e, () => setDraft(null))}
              >
                <option value={-1}>Don't Change</option>
                <option value={1}>Enable</option>
                <option value={0}>Disable</option>
              </select>
            </label>
          )}

          <label className="field">
            <span>Win Key Lock</span>
            <select
              value={draft.lockWinKey}
              onChange={e => patchDraft({ lockWinKey: Number(e.target.value) })}
              onKeyDown={e => handleEscape(e, () => setDraft(null))}
            >
              <option value={-1}>Don't Change</option>
              <option value={1}>Lock During Game</option>
              <option value={0}>Keep Unlocked</option>
            </select>
          </label>

          {caps.supportsBatteryControl && (
            <label className="field">
              <span>Battery Limit</span>
              <select
                value={draft.batteryLimit}
                onChange={e => patchDraft({ batteryLimit: Number(e.target.value) })}
                onKeyDown={e => handleEscape(e, () => setDraft(null))}
              >
                <option value={-1}>Don't Change</option>
                <option value={0}>Full (100%)</option>
                <option value={1}>80% Health Limit</option>
              </select>
            </label>
          )}

          {caps.supportsRgb && (
            <div className="games-rgb-group">
              <label className="field">
                <span>Keyboard RGB</span>
                <select
                  value={draft.rgbMode}
                  onChange={e => {
                    const nextMode = Number(e.target.value)
                    patchDraft({
                      rgbMode: nextMode,
                      rgbProfileName: nextMode === 0 ? (draft.rgbProfileName ?? '') : '',
                      rgbBrightness: rgbEffectUsesBrightness(nextMode) && draft.rgbBrightness < 0 ? 100 : draft.rgbBrightness,
                      rgbSpeed: rgbEffectUsesSpeed(nextMode) && draft.rgbSpeed < 1 ? 50 : draft.rgbSpeed,
                    })
                  }}
                  onKeyDown={e => handleEscape(e, () => setDraft(null))}
                >
                  {rgbChoices.map(opt => (
                    <option key={opt.value} value={opt.value}>{opt.label}</option>
                  ))}
                </select>
              </label>

              {showRgbProfileSelector && (
                <label className="field">
                  <span>4-Zone Profile</span>
                  <select
                    value={selectedRgbProfile}
                    onChange={e => patchDraft({ rgbProfileName: e.target.value })}
                    onKeyDown={e => handleEscape(e, () => setDraft(null))}
                  >
                    <option value="">Custom single color</option>
                    {caps.rgbProfiles.map(name => (
                      <option key={name} value={name}>{name}</option>
                    ))}
                  </select>
                </label>
              )}

              {showRgbColorPicker && (
                <label className="field">
                  <span>RGB Color</span>
                  <input
                    type="color"
                    value={rgbChannelsToHex(draft.rgbR, draft.rgbG, draft.rgbB)}
                    onChange={e => {
                      const c = hexToRgbChannels(e.target.value)
                      if (c) patchDraft({ rgbR: c.r, rgbG: c.g, rgbB: c.b })
                    }}
                  />
                </label>
              )}

              {showRgbBrightness && (
                <label className="games-range-field">
                  <span>Brightness ({draft.rgbBrightness >= 0 ? draft.rgbBrightness : 100}%)</span>
                  <input
                    type="range"
                    min={0}
                    max={100}
                    value={draft.rgbBrightness >= 0 ? draft.rgbBrightness : 100}
                    onChange={e => patchDraft({ rgbBrightness: Number(e.target.value) })}
                  />
                </label>
              )}

              {showRgbSpeed && (
                <label className="games-range-field">
                  <span>Effect Speed ({draft.rgbSpeed >= 1 ? draft.rgbSpeed : 50}%)</span>
                  <input
                    type="range"
                    min={1}
                    max={100}
                    value={draft.rgbSpeed >= 1 ? draft.rgbSpeed : 50}
                    onChange={e => patchDraft({ rgbSpeed: Number(e.target.value) })}
                  />
                </label>
              )}
            </div>
          )}

          <div className="games-editor-footer">
            <button
              type="button"
              className="games-save-btn"
              disabled={saving}
              onClick={() => void handleSave()}
            >
              {saving ? 'Saving…' : savedBanner ? 'Saved ✓' : 'Save'}
            </button>
            <button
              type="button"
              className="mode"
              onClick={() => { setDraft(null); setConfirmRemoveExe(null); setSavedBanner(false) }}
            >
              Cancel
            </button>
            {confirmRemoveExe?.toLowerCase() === draft.executableName.toLowerCase() ? (
              <button
                type="button"
                className="games-danger-btn"
                disabled={removingExe === draft.executableName}
                onClick={() => void handleRemove(draft.executableName)}
              >
                {removingExe === draft.executableName ? 'Removing…' : 'Confirm Remove'}
              </button>
            ) : (
              <button
                type="button"
                className="games-subtle-btn"
                onClick={() => setConfirmRemoveExe(draft.executableName)}
              >
                Remove
              </button>
            )}
          </div>
        </div>
      )}

      <div className="games-card-footer">
        <button
          type="button"
          className="games-classic-link"
          onClick={() => void request('control', { id: 'games.configure', value: null }).catch(reportError)}
        >
          Classic Editor ↗
        </button>
      </div>
    </section>
  )
}

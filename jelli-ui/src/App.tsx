import { RgbControls } from './components/controls/RgbControls'
import { useEffect, useRef, useState } from 'react'
import { connect, send, subscribe, reportError } from './bridge/client'
import type { Layout, State } from './bridge/types'
import { BlobCanvas } from './components/jelli/BlobCanvas'
import { Metric, valueFor } from './components/metrics'
import { HardwareControl } from './components/controls/HardwareControl'
import { QuickMenu } from './components/context-menu/QuickMenu'
import { ClickArbiter } from './bridge/clicks'
import { Settings, GamingHud } from './components/gaming-settings/Settings'
import { GameSyncPanel } from './components/games/GameSyncPanel'

import { tabs, restoreTab, visibleSectionsForTab, canPreviewZones, canShowChassisLogo, formatCapabilityStatus, deviceBrand, powerProfileSummary } from './bridge/dashboard'
export function App() {
  const [state, setState] = useState<State | null>(null)
  const [layout, setLayout] = useState<Layout>({surface: 'compact', creatureX: 20, creatureY: 0, flyout: false, panelLeft: 180})
  const [tab, setTab] = useState<typeof tabs[number]>(() => {
    try { return restoreTab(localStorage.getItem('jelli-active-tab')) }
    catch { return 'Overview' }
  })
  const contentRef = useRef<HTMLDivElement>(null)
  const tabScrollMap = useRef<Record<string, number>>({})

  const switchTab = (t: typeof tabs[number]) => {
    setTab(t)
    try { localStorage.setItem('jelli-active-tab', t) } catch { /* Navigation works without local storage. */ }
  }

  const onContentScroll = () => {
    if (contentRef.current) {
      tabScrollMap.current[tab] = contentRef.current.scrollTop
    }
  }

  useEffect(() => {
    if (contentRef.current) {
      const targetY = tabScrollMap.current[tab] ?? 0
      contentRef.current.scrollTop = targetY
    }
  }, [tab])
  const [error, setError] = useState('')
  const [connected, setConnected] = useState(false)
  const [suspended, setSuspended] = useState(false)
  const suspendedRef = useRef(false)
  const [closing, setClosing] = useState(false)
  const clicks = useRef(new ClickArbiter())
  const lastState = useRef(Date.now())
  const retry = () => { void connect().then(s => {setState(s); setConnected(true); setError(''); lastState.current = Date.now()}).catch(e => {setConnected(false); reportError(e)}) }
  useEffect(() => {
    retry()
    const unsub = subscribe(m => {
      if (m.type === 'state') {setState(m.data as State); setConnected(true); lastState.current = Date.now()}
      if (m.type === 'telemetry') {
        const t = m.data as Partial<State>
        setState(prev => prev ? {...prev, ...t} : prev)
        setConnected(true)
        lastState.current = Date.now()
      }
      if (m.type === 'layout') { setLayout(m.data as Layout); setClosing(false) }
      if (m.type === 'suspend') { const isSusp = !!m.data; suspendedRef.current = isSusp; setSuspended(isSusp) }
      if (m.type === 'error') setError(m.error ?? 'Backend error')
    })
    const onError = (e: Event) => setError((e as CustomEvent<string>).detail)
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Tab') document.body.classList.add('keyboard-navigation'); if (e.key === 'Escape') send('surface', 'compact') }
    const onPointer = () => document.body.classList.remove('keyboard-navigation')
    const onContext = (e: MouseEvent) => e.preventDefault()
    window.addEventListener('pointerdown', onPointer); window.addEventListener('jelli-error', onError); window.addEventListener('keydown', onKey); window.addEventListener('contextmenu', onContext)
    const watchdog = setInterval(() => {if (!document.hidden && !suspendedRef.current && Date.now() - lastState.current > 6000) retry()}, 5000)
    return () => { unsub(); clearInterval(watchdog); clicks.current.cancel(); window.removeEventListener('pointerdown', onPointer); window.removeEventListener('jelli-error', onError); window.removeEventListener('keydown', onKey); window.removeEventListener('contextmenu', onContext) }
  }, [])
  useEffect(() => {
    if (!closing) return
    const delay = matchMedia('(prefers-reduced-motion: reduce)').matches ? 0 : 150
    const timer = setTimeout(() => send('surface', 'compact'), delay)
    return () => clearTimeout(timer)
  }, [closing])
  const activate = () => clicks.current.click(state?.doubleClickMs ?? 500,
    () => send('surface', layout.surface === 'summary' ? 'compact' : 'summary'),
    () => send('surface', 'dashboard'))
  const context = () => { clicks.current.cancel(); send('surface', 'menu') }
  const sections = visibleSectionsForTab(tab, state?.sections ?? [], {
    supportsRgb: state?.keyboard?.supportsRgb,
    chassisLighting: state?.chassisLighting,
    lightbar: state?.lightbar,
  })
  const brand = deviceBrand(state?.compatibility?.chassisFamily)
  const versionLabel = state ? `${state.version}${state.revision ? ` rev ${state.revision}` : ''}` : '1.4.2'
  return <main className={`theme-teal ${layout.surface} ${layout.flyout ? 'flyout' : ''} ${suspended ? 'suspended' : ''}`} onPointerDown={e => { if (e.target === e.currentTarget) send('surface', 'compact') }}>
    <div className="creature" style={{left: layout.creatureX, top: layout.creatureY}}>
      <BlobCanvas onActivate={activate} onContext={context} onDrag={() => clicks.current.cancel()}/>
      <button className="creature-keyboard" aria-label="Open laptop dashboard" onClick={() => send('surface', 'dashboard')} onContextMenu={context}>Open controls</button>
      {(layout.surface === 'compact' || layout.flyout) && (
        <div className="floating-metrics">
          {state?.settings.metric1 && state.settings.metric1 !== 'off' && state.settings.metric1 !== 'none' && (
            <Metric state={state} name={state.settings.metric1} />
          )}
          {state?.settings.metric2 && state.settings.metric2 !== 'off' && state.settings.metric2 !== 'none' && (
            <Metric state={state} name={state.settings.metric2} />
          )}
        </div>
      )}
    </div>
    {layout.surface === 'compact' && !connected && <button className="reconnect-compact" onClick={retry}>Reconnect</button>}
    {layout.surface === 'compact' && connected && error && <button className="reconnect-compact" title={error} onClick={() => send('surface', 'summary')}>View error</button>}
    {layout.surface !== 'compact' && <div key={layout.surface} className={`glass ${closing ? 'closing' : ''}`} style={layout.flyout ? {left: layout.panelLeft, width: 'min(430px, calc(100vw - 180px))', top: 0, height: '100vh'} : undefined}>
      <header><div><span className="eyebrow"><i aria-hidden="true"/>{brand} CONTROL <span className="brand-divider">/</span> JELLI</span><h1>{layout.surface === 'summary' ? 'At a glance' : layout.surface === 'menu' ? 'Quick controls' : tab}</h1><p className="panel-subtitle">{state?.device && state.device !== 'Unknown' ? state.device : 'Your desktop companion'} <span className="version-label">v{versionLabel}</span></p></div><button className="close" aria-label="Collapse to Jelli" onClick={() => setClosing(true)}>×</button></header>
      {(!connected || error) && <div role="alert" className="error"><span>{error || 'Backend unavailable'}</span><button onClick={retry}>Reconnect</button>{connected && <button aria-label="Dismiss error" onClick={() => setError('')}>×</button>}</div>}
      {state?.lastOperation?.status === 'failed' && <p className="footnote" role="alert">{state.lastOperation.message}</p>}
      {layout.surface === 'menu' && <QuickMenu items={state?.menu ?? []}/>}
      {layout.surface === 'summary' && <div className="summary-content"><div className="metric-grid">{['cpuTemp','gpuTemp','cpuFanRpm','gpuFanRpm','gpuPowerW','batteryPercent','fps'].filter(k => ['cpuTemp','gpuTemp'].includes(k) || valueFor(state,k) !== null).map(k => <Metric key={k} state={state} name={k}/>)}</div><dl><dt>Performance</dt><dd>{state?.powerMode ?? '—'}</dd><dt>Cooling</dt><dd>{state?.fanMode ?? '—'}</dd><dt>GPU</dt><dd>{state?.gpuMode ?? '—'}</dd><dt>Power</dt><dd>{state?.telemetry?.powerLine === 'online' || state?.telemetry?.powerLine === 1 ? 'AC connected' : 'Battery'}{state?.telemetry?.isCharging ? ' · charging' : ''}</dd></dl><button className="launch" onClick={() => send('surface', 'dashboard')}>Open full dashboard →</button></div>}
      {layout.surface === 'dashboard' && <>
        <nav aria-label="Dashboard sections">{tabs.map((t, i) => <button key={t} className={tab === t ? 'active' : ''} aria-current={tab === t ? 'page' : undefined} onClick={() => switchTab(t)}><span className="tab-number" aria-hidden="true">0{i + 1}</span>{t}</button>)}</nav>
        <div ref={contentRef} onScroll={onContentScroll} className="dashboard-content" id="dashboard-panel" aria-label={tab}>
          {tab === 'Overview' && <>
            <div className="overview-heading"><span className="eyebrow">LIVE READINGS</span><span className="status-pill">{state?.powerMode || 'Connecting'}</span></div>
            <div className="telemetry-cards">{['cpuTemp', 'gpuTemp', 'cpuFanRpm', 'gpuFanRpm', 'batteryPercent', 'gpuPowerW'].map(k => <Metric key={k} state={state} name={k}/>)}</div>
            <div className="quick-actions"><button onClick={() => switchTab('Hardware')}><span>Hardware</span><strong>{state?.fanMode || 'Unavailable'}</strong><small aria-hidden="true">↗</small></button><button onClick={() => switchTab('Keyboard')}><span>Keyboard</span><strong>{state?.keyboard?.kind === 'binary' ? 'On/off backlight' : state?.keyboard?.supportsRgb ? 'RGB lighting' : 'Check compatibility'}</strong><small aria-hidden="true">↗</small></button></div>
          </>}
          {tab === 'Hardware' && <div className="section-intro"><span className="cooling-state">{state?.fanMode || 'Unavailable'}</span><div className="inline-metrics"><Metric state={state} name="cpuTemp"/><Metric state={state} name="gpuTemp"/></div></div>}
          {tab === 'Keyboard' && <div className="keyboard-intro"><span className="eyebrow">{state?.keyboard?.supportsRgb ? 'RGB KEYBOARD' : state?.keyboard?.kind === 'binary' ? (state.keyboard.fixedColor ? 'FIXED BACKLIGHT' : 'ON / OFF BACKLIGHT') : 'KEYBOARD UNVERIFIED'}</span><span className="compact-hint">{state?.keyboard?.kind === 'binary' ? 'No brightness adjustment' : 'Hardware controls'}</span></div>}
          {tab === 'Keyboard' && state?.windowsDynamicLighting && <p className="footnote" role="status">Windows Dynamic Lighting is enabled and may override app RGB effects.</p>}
          <div className="section-grid">{sections.map(s => s.id === 'keyboardProfile'
            ? <section className="hardware-card card-keyboardProfile" key={s.id}><details><summary>Keyboard compatibility</summary><p className="footnote">{state?.keyboard?.evidence}</p><p className="footnote" role="status">{state?.keyboard?.notice}</p>{state?.chassisLighting && !canShowChassisLogo(state.chassisLighting) && <p className="footnote" role="status">Rear Logo / Chassis Lighting: {state.chassisLighting.statusExplanation || formatCapabilityStatus(state.chassisLighting.status, state.chassisLighting.evidence)}</p>}<div className="controls">{s.controls.map(c => <HardwareControl key={c.id} control={c}/>)}</div>{state?.keyboard?.kind === 'binary' && state.keyboard.supportsIdleTimeout && <p className="footnote">With idle sleep enabled, typing wakes the backlight. Its enabled preference stays on.</p>}</details></section>
            : s.id === 'games' && state
              ? <GameSyncPanel key={s.id} state={state} />
              : <section className={`hardware-card card-${s.id}`} key={s.id}><div className="card-heading"><h2>{s.label}</h2>{s.id === 'power' ? <span className="status-pill">{powerProfileSummary(state?.powerMode, s.controls).activeLabel}</span> : s.id === 'fans' && state?.fanMode ? <span className="status-pill">{state.fanMode}</span> : s.id === 'chassisLogo' && state?.chassisLighting?.state ? <span className="status-pill">{state.chassisLighting.state.enabled ? `${state.chassisLighting.state.mode} · ${state.chassisLighting.state.brightness}%` : 'Off'}</span> : <span aria-hidden="true" className="card-indicator"/>}</div>
            {s.id === 'rgb' && canPreviewZones(state?.keyboard?.supportsRgb ?? false, s.controls.map(c => c.id), state?.keyboard?.zoneCount ?? 0) && <div className="keyboard-preview" aria-label="Keyboard lighting zones">{Array.from({length: state?.keyboard?.zoneCount ?? 0}, (_, i) => i).map(z => <button aria-label={`Select zone ${z+1}`} key={z} onClick={() => send('control',{id: `rgb.zone${z}`,value:null})}>{Array.from({length:12},(_,i)=><i key={i}/>)}</button>)}</div>}
            {s.id === 'keyboard' && state?.keyboard?.fixedColor && <div className="single-color-keyboard" style={{color: state.keyboard.fixedColor}} aria-label="Fixed-color keyboard backlight"><div>{Array.from({length:42},(_,i) => <i key={i}/>)}</div><span>RED · SINGLE COLOR</span></div>}
            <>{s.id === 'rgb' ? <RgbControls controls={s.controls} zoneCount={state?.keyboard?.zoneCount ?? 0}/> : <div className="controls">{s.controls.map(c => <HardwareControl key={c.id} control={c}/>)}</div>}</>
            {s.id === 'chassisLogo' && state?.chassisLighting && <p className="footnote">{state.chassisLighting.canVerify ? 'Hardware readback verified.' : 'Firmware readback unverified; showing last applied state.'} {state.chassisLighting.evidence}</p>}
            {s.id === 'power' && (state?.powerNotice || state?.powerPlanNotice) && <p className="footnote">{state.powerNotice || state.powerPlanNotice}</p>}
            {s.id === 'power' && state?.throttleReasons && state.throttleReasons !== 'None' && <p className="footnote">GPU throttle reasons: {state.throttleReasons}</p>}
            {s.id === 'fans' && state?.coolBoost?.supported && <p className="footnote">CoolBoost requires Fan Mode = Auto.</p>}
            {s.id === 'gpu' && <p className="footnote">{state?.muxPendingReboot?.rebootRequired ? `Pending restart: GPU mode ${state.muxPendingReboot.pendingMode} will be active on next boot.` : state?.gpuNotice}</p>}{s.id === 'battery' && state?.batteryNotice && <details className="card-details"><summary>Battery health</summary><p className="footnote">{state.batteryNotice}</p></details>}
            {s.id === 'keyboard' && s.controls.length === 0 && <p className="muted">No verified control interface. See keyboard compatibility below.</p>}
          </section>)}</div>
          {tab === 'Games' && state && <GamingHud state={state}/>}
          {tab === 'Settings' && state && <Settings state={state}/>}
        </div>
        <footer><span className={`connection ${connected ? 'online' : ''}`}/>{connected ? 'Connected to your laptop' : 'Disconnected'}<span>JELLI · {versionLabel}</span></footer>
      </>}

    </div>}
  </main>
}

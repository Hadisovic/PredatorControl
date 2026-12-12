export type Surface = 'compact' | 'summary' | 'dashboard' | 'menu'
export interface Preferences {
  presentation: 'expand' | 'flyout'; metric1: string; metric2: string; overlayCorner: string;
  overlayMonitor: string; overlayMode?: 'light' | 'default' | 'full' | 'complete'; overlayScale?: number;
  overlayGraphs: boolean; overlayPower: boolean; overlayUsage: boolean; syncRgb: boolean; jelliEnabled?: boolean; x: number; y: number
}
export interface Control {
  id: string; label: string; kind: 'button' | 'toggle' | 'range' | 'select' | 'color'; value: string | number | boolean | null;
  enabled: boolean; choices: { label: string; value: number; enabled: boolean }[] | null; min: number; max: number; accent?: string | null
}
export interface MenuItem { id: string; label: string; enabled: boolean; checked: boolean; children: MenuItem[] }
export interface OperationResult {status: 'confirmed' | 'failed' | 'unverified'; message: string}
export type CapabilityStatus =
  | 'supported'
  | 'unsupported'
  | 'unknown'
  | 'unavailable'
  | 'temporarilyUnavailable'
  | 'restrictedByPowerState'
  | 'restrictedByFirmware'
  | 'notYetVerified'

export interface CapabilityEvidence {
  status: CapabilityStatus; backend: string; evidence: string;
  requiredService: string | null; writable: boolean; canVerify: boolean; canWrite: boolean;
  restrictionCode?: string | null;
}

export interface ChassisLogoState {
  enabled: boolean; mode: 'static' | 'breathing' | 'neon' | 'off';
  red: number; green: number; blue: number; brightness: number; speed: number;
}

export interface FeatureDescriptor {
  id: string;
  feature: string | null;
  label: string;
  category: string;
  controlKind: string;
  status: CapabilityStatus;
  confidence: string;
  backend: string;
  writable: boolean;
  canVerify: boolean;
  restrictionCode?: string | null;
  explanation: string;
}

export interface ChassisLighting {
  supported: boolean;
  status: CapabilityStatus;
  statusExplanation: string;
  kind: 'none' | 'ecLogo' | 'lightbar' | 'hidLogo';
  supportedModes: ('static' | 'breathing' | 'neon' | 'off')[];
  supportsColor: boolean;
  supportsBrightness: boolean;
  supportsSpeed: boolean;
  canVerify: boolean;
  evidence: string;
  state: ChassisLogoState | null;
}
export interface DeviceIdentity {
  manufacturer: string; model: string; normalizedModel: string; family: string; sku: string;
  biosVersion: string; biosReleaseDate: string; boardProduct: string; boardVersion: string
}
export interface GameProfile {
  executableName: string;
  displayName: string;
  powerMode: number;
  fanMode: number;
  cpuFanSpeed: number;
  gpuFanSpeed: number;
  refreshRate: number;
  batteryLimit: number;
  rgbMode: number;
  rgbBrightness: number;
  rgbSpeed: number;
  rgbR: number;
  rgbG: number;
  rgbB: number;
  rgbProfileName?: string;
  lockWinKey: number;
  lcdOverdrive: number;
}
export interface RunningAppInfo {
  exeName: string;
  title: string;
}
export interface GameSyncState {
  enabled: boolean;
  activeExe?: string | null;
  profiles: GameProfile[];
  rgbProfiles: string[];
  maxRefreshHz: number;
  cpuMin?: number;
  cpuMax?: number;
  gpuMin?: number;
  gpuMax?: number;
  fanMin?: number;
  fanMax?: number;
}
export interface CoolingCapabilities {
  fanCount: number;
  autoSupported: boolean;
  maxSupported: boolean;
  manualSupported: boolean;
  fanCurveSupported: boolean;
  coolBoostSupported: boolean;
}
export interface Compatibility {
  identity: DeviceIdentity; chassisFamily: 'predator' | 'nitro' | 'genericAcer' | 'unsupported';
  profileId: string; explanation: string; results: Record<string, CapabilityEvidence>;
  powerModes: {value: number; label: string; onAc: boolean; onBattery: boolean; windowsScheme?: string | null}[]; gpuModeMask: number;
  cooling?: CoolingCapabilities;
  supportsLcdOverdrive?: boolean;
  supportsBatteryControl?: boolean;
  supportsRgbLighting?: boolean;
}
export interface State {
  identity?: DeviceIdentity; compatibility?: Compatibility; lastOperation?: OperationResult | null;
  device?: string; theme?: 'PredatorTeal' | 'NitroCrimson' | 'OledBlack';
  keyboard?: {
    kind: 'unknown' | 'binary' | 'rgb' | 'none'; supportsRgb: boolean; zoneCount?: number; effects?: number[]; fixedColor?: string | null;
    supportsBrightness: boolean; supportsEffectSpeed?: boolean; supportsPower?: boolean; supportsIdleTimeout?: boolean;
    evidence: string; notice: string;
    rgbMode?: number; zoneColors?: string[]; activeColor?: string | null; selectedZone?: number; brightness?: number; speed?: number; direction?: number;
  };
  chassisLighting?: ChassisLighting;
  featureRegistry?: FeatureDescriptor[];
  windowsDynamicLighting?: boolean;
  lightbar?: { supported: boolean; status: CapabilityStatus; evidence: string };
  auxFan?: { supported: boolean; rpm: number | null };
  coolBoost?: { supported: boolean; requiresAutoFan: boolean };
  muxPendingReboot?: { rebootRequired: boolean; pendingMode: number | null };
  usbChargingCutoff?: number | null;
  stickyKey?: boolean | null;
  throttleReasons?: string;
  telemetry: Record<string, string | number | boolean | null> | null; powerMode: string; fanMode: string; gpuMode: string;
  gpuNotice: string; fps: number | null; overlay: boolean; overlayMode?: 'light' | 'default' | 'full' | 'complete'; overlayScale?: number;
  powerPlanNotice?: string | null; powerNotice?: string | null;
  sections: {id: string; label: string; controls: Control[]}[];
  menu: MenuItem[]; settings: Preferences; monitors: {id: string; label: string}[]; version: string; revision?: number; doubleClickMs: number; gameSyncStatus: string; gameSync?: GameSyncState; batteryNotice?: string;
}
export interface Layout {surface: Surface; creatureX: number; creatureY: number; flyout: boolean; panelLeft: number}

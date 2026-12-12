// ====================================================================================================
// PREDATOR CONTROL · TELEMETRY LOOP, THERMAL FAN CURVES, POWER RULES & GAME SYNC
// File: src/Form1.Telemetry.cs
// ====================================================================================================

using System.Runtime.Versioning;
using Microsoft.Win32;

namespace PredatorControlApp
{
    [SupportedOSPlatform("windows")]
    public partial class Form1
    {
        #region Game Sync Handlers

        private DashboardSnapshot CaptureCurrentState(bool trackTouchedOnly = false)
        {
            bool touch = !trackTouchedOnly;
            return new DashboardSnapshot
            {
                PowerMode = GetCurrentPowerByte(),
                FanMode = GetCurrentFanByte(),
                CpuFanSpeed = _cpuFanSlider.Value,
                GpuFanSpeed = _gpuFanSlider.Value,
                FanCurveWasEnabled = _fanCurveEnabled,
                RefreshRate = DisplayCcdController.GetCurrentRefreshRate(_internalDisplayGdiName),
                BatteryLimit = _switchBatteryLimit.Checked ? 1 : 0,
                RgbMode = SelectedRgbMode,
                RgbBrightness = _brightnessSlider.Value,
                RgbSpeed = _speedSlider.Value,
                RgbR = _wmi.LastR,
                RgbG = _wmi.LastG,
                RgbB = _wmi.LastB,
                ZoneColors = (Color[])_currentZoneColors.Clone(),
                WasWinKeyLocked = _switchWinKeyLock?.Checked ?? false,
                WasLcdOverdriveEnabled = _switchLcdOverdrive?.Checked ?? true,
                TouchPower = touch,
                TouchFan = touch,
                TouchRefreshRate = touch,
                TouchBatteryLimit = touch,
                TouchRgb = touch,
                TouchWinKey = touch,
                TouchLcdOverdrive = touch
            };
        }

        internal static bool ShouldApplyGamePowerMode(HardwareCapabilities capabilities, byte powerMode, bool isOnAc) =>
            powerMode != GameProfile.DontChangeMode &&
            capabilities.PowerModes.Any(m => m.Value == powerMode) &&
            capabilities.AllowsPower(powerMode, isOnAc);

        internal static bool ShouldApplyGameBatteryLimit(int profileBatteryLimit, bool currentLimitChecked) =>
            profileBatteryLimit >= 0 && (profileBatteryLimit == 1) != currentLimitChecked;

        internal static Color[]? ResolveGameRgbProfileColors(GameProfile profile, IReadOnlyList<RgbProfile> rgbProfiles)
        {
            if (profile.RgbMode != 0 || string.IsNullOrWhiteSpace(profile.RgbProfileName))
                return null;
            var match = rgbProfiles.FirstOrDefault(p =>
                string.Equals(p.Name, profile.RgbProfileName.Trim(), StringComparison.OrdinalIgnoreCase));
            return match != null ? RgbProfileManager.ParseZoneColors(match.Zones) : null;
        }

        private byte GetCurrentPowerByte()
        {
            return PowerControls().Where(c => c.Button != null && c.Button == _activePowerBtn).Select(c => c.Mode).FirstOrDefault(UsesWindowsPowerPlans ? (byte)255 : (byte)1);
        }

        private byte GetCurrentFanByte()
        {
            if (_activeFanBtn == _btnMaxFan) return 0x02;
            if (_activeFanBtn == _btnCustomFan) return 0x03;
            return 0x01;
        }

        private PredatorButton PowerByteToBtn(byte mode) => mode switch
        {
            0x00 => _btnQuiet,
            0x04 => _btnPerform,
            0x05 => _btnTurbo,
            0x06 => _btnEco,
            0x02 => _btnEco,
            _ => _btnBalanced
        };

        private PredatorButton FanByteToBtn(byte mode) => mode switch
        {
            0x02 => _btnMaxFan,
            0x03 => _btnCustomFan,
            _ => _btnAutoFan
        };

        private readonly SemaphoreSlim _gameSyncTransitionLock = new(1, 1);
        private PowerLineStatus _lastObservedPowerLineStatus = SystemInformation.PowerStatus.PowerLineStatus;

        private void OnGameDetected(GameProfile profile)
        {
            if (_isClosing || IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) { BeginInvoke(new Action(() => OnGameDetected(profile))); return; }
            _ = HandleGameDetectedAsync(profile);
        }

        private async Task HandleGameDetectedAsync(GameProfile profile)
        {
            if (_isClosing || IsDisposed) return;
            await _gameSyncTransitionLock.WaitAsync();
            try
            {
                if (_isClosing || IsDisposed) return;
                _jelli?.PauseColorSync();
                _isGameSyncOverriding = true;
                await ApplyGameProfile(profile);
            }
            catch (Exception ex) { if (!IsDisposed) Program.Report(ex, false); }
            finally
            {
                _isGameSyncOverriding = false;
                if (!IsDisposed && !_isClosing)
                {
                    ApplyCapabilityUi();
                    _jelli?.PublishState();
                }
                _gameSyncTransitionLock.Release();
            }
        }

        private async Task ApplyGameProfile(GameProfile profile)
        {
            string displayLabel = string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.ExecutableName : profile.DisplayName;
            _lblGameSyncStatus.Text = $"Active \u2014 {displayLabel}";

            var snap = _gameSync.PreGameSnapshot;
            if (snap == null)
            {
                snap = CaptureCurrentState(trackTouchedOnly: true);
                _gameSync.SetPreGameSnapshot(snap);
            }

            bool isOnAc = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
            if (ShouldApplyGamePowerMode(_wmi.Capabilities, profile.PowerMode, isOnAc))
            {
                snap.TouchPower = true;
                ApplyPowerMode(profile.PowerMode, PowerByteToBtn(profile.PowerMode), persistPreference: false);
            }

            if (profile.FanMode != GameProfile.DontChangeMode)
            {
                if (profile.FanMode == 0x03 && _wmi.Capabilities.CanWrite(HardwareFeature.FanManual))
                {
                    snap.TouchFan = true;
                    _fanCurveEnabled = false;
                    HighlightBtn(_btnFixedSpeed, ref _activeCustomSubBtn);
                    _cpuFanSlider.Enabled = true;
                    _gpuFanSlider.Enabled = true;

                    int cpuSpeed = profile.CpuFanSpeed >= 0
                        ? Math.Clamp(profile.CpuFanSpeed, _cpuFanSlider.Minimum, _cpuFanSlider.Maximum)
                        : _cpuFanSlider.Value;
                    int gpuSpeed = profile.GpuFanSpeed >= 0
                        ? Math.Clamp(profile.GpuFanSpeed, _gpuFanSlider.Minimum, _gpuFanSlider.Maximum)
                        : _gpuFanSlider.Value;
                    if (profile.CpuFanSpeed >= 0)
                    {
                        _cpuFanSlider.Value = cpuSpeed;
                        _lblCpuFanSpeedHdr.Text = $"CPU FAN: {cpuSpeed}%";
                    }
                    if (profile.GpuFanSpeed >= 0)
                    {
                        _gpuFanSlider.Value = gpuSpeed;
                        _lblGpuFanSpeedHdr.Text = $"GPU FAN: {gpuSpeed}%";
                    }
                    ApplyFanMode(profile.FanMode, FanByteToBtn(profile.FanMode), persistPreference: false,
                        afterBehavior: () => _wmi.SetFanSpeed((byte)cpuSpeed, (byte)gpuSpeed));
                }
                else
                {
                    HardwareFeature fanFeature = profile.FanMode == 0x02 ? HardwareFeature.FanMax : HardwareFeature.FanAuto;
                    if (_wmi.Capabilities.CanWrite(fanFeature))
                    {
                        snap.TouchFan = true;
                        ApplyFanMode(profile.FanMode, FanByteToBtn(profile.FanMode), persistPreference: false);
                    }
                }
            }

            if (profile.RefreshRate > 0)
            {
                snap.TouchRefreshRate = true;
                ApplyDisplayMode(profile.RefreshRate, (profile.RefreshRate <= 60 || _btnMaxHz == null) ? _btn60Hz : _btnMaxHz, persistPreference: false);
            }

            if (ShouldApplyGameBatteryLimit(profile.BatteryLimit, _switchBatteryLimit.Checked))
            {
                snap.TouchBatteryLimit = true;
                await ApplyBatteryLimitAsync(profile.BatteryLimit == 1, persistPreference: false);
            }

            if (profile.LockWinKey >= 0)
            {
                snap.TouchWinKey = true;
                bool lockKeys = profile.LockWinKey == 1;
                _changingHardwareToggle = true;
                try
                {
                    if (_switchWinKeyLock != null) _switchWinKeyLock.Checked = lockKeys;
                    if (_trayWinKey != null) _trayWinKey.Checked = lockKeys;
                }
                finally { _changingHardwareToggle = false; }
                PredatorKeyHook.SetWinKeyLocked(lockKeys);
                if (_wmi.Capabilities.SupportsWinKey)
                    _ = Task.Run(() => { try { _wmi.SetWinKeyLock(lockKeys); } catch { } });
            }

            if (profile.LcdOverdrive >= 0 && _wmi.Capabilities.SupportsLcdOverdrive)
            {
                snap.TouchLcdOverdrive = true;
                bool enableLcd = profile.LcdOverdrive == 1;
                _changingHardwareToggle = true;
                try { if (_switchLcdOverdrive != null) _switchLcdOverdrive.Checked = enableLcd; }
                finally { _changingHardwareToggle = false; }
                _ = Task.Run(() => { try { _wmi.SetLcdOverdrive(enableLcd); } catch { } });
            }

            if (_wmi.Keyboard.SupportsRgb && _rgbModeValues.Contains(profile.RgbMode))
            {
                await Task.Delay(500);
                if (IsDisposed) return;

                snap.TouchRgb = true;
                int mode = Math.Clamp(profile.RgbMode, 0, 8);
                int brightVal = profile.RgbBrightness >= 0
                    ? Math.Clamp(profile.RgbBrightness, _brightnessSlider.Minimum, _brightnessSlider.Maximum)
                    : _brightnessSlider.Value;
                int speedVal = profile.RgbSpeed >= 0
                    ? Math.Clamp(profile.RgbSpeed, _speedSlider.Minimum, _speedSlider.Maximum)
                    : _speedSlider.Value;
                byte bright = (byte)Math.Clamp(brightVal, 0, 100);
                byte speed = profile.RgbSpeed >= 0
                    ? (byte)Math.Clamp(Math.Round(speedVal * 9.0 / 100.0), 1, 9)
                    : GetMappedSpeed();

                var zoneProfileColors = mode == 0 && !string.IsNullOrWhiteSpace(profile.RgbProfileName)
                    ? ResolveGameRgbProfileColors(profile, RgbProfileManager.LoadProfiles())
                    : null;

                if (zoneProfileColors != null)
                {
                    var keyboardUi = KeyboardControlProjection.From(_wmi.Capabilities);
                    for (int i = 0; i < Math.Min(_currentZoneColors.Length, zoneProfileColors.Length); i++)
                    {
                        _currentZoneColors[i] = zoneProfileColors[i];
                        if (_btnZones[i] != null) _btnZones[i].ColorIndicator = zoneProfileColors[i];
                    }
                    if (_btnAllZones != null) _btnAllZones.ColorIndicator = _currentZoneColors[0];
                    var zoneColors = _currentZoneColors.Take(Math.Max(1, keyboardUi.ZoneCount)).ToArray();
                    await Task.Run(() => _wmi.Set4ZoneColors(zoneColors, 0, bright, speed));
                }
                else
                {
                    byte r = profile.RgbR >= 0 ? (byte)Math.Clamp(profile.RgbR, 0, 255) : _wmi.LastR;
                    byte g = profile.RgbG >= 0 ? (byte)Math.Clamp(profile.RgbG, 0, 255) : _wmi.LastG;
                    byte b = profile.RgbB >= 0 ? (byte)Math.Clamp(profile.RgbB, 0, 255) : _wmi.LastB;
                    byte dir = (byte)Math.Clamp(_rgbDirection, 0, 1);
                    await Task.Run(() => _wmi.SetRgbMode(mode, r, g, b, bright, speed, dir));
                }

                if (IsDisposed) return;
                if (SelectedRgbMode != mode)
                    SelectRgbMode(mode);
                _brightnessSlider.Value = Math.Clamp(brightVal, _brightnessSlider.Minimum, _brightnessSlider.Maximum);
                _speedSlider.Value = Math.Clamp(speedVal, _speedSlider.Minimum, _speedSlider.Maximum);
                CheckRgbTrayFromMode(mode);
                UpdateRgbControlsState(mode);
            }
        }

        private void OnGameSyncProfilesChanged()
        {
            if (_isClosing || IsDisposed) return;
            SafeInvoke(() => _jelli?.PublishState());
        }

        private void OnGameExited(DashboardSnapshot snap)
        {
            if (_isClosing || IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) { BeginInvoke(new Action(() => OnGameExited(snap))); return; }
            _ = HandleGameExitedAsync(snap);
        }

        private async Task HandleGameExitedAsync(DashboardSnapshot snap)
        {
            if (_isClosing || IsDisposed) return;
            await _gameSyncTransitionLock.WaitAsync();
            try
            {
                if (_isClosing || IsDisposed) return;
                _lblGameSyncStatus.Text = _gameSync.IsEnabled ? "Active \u2014 Monitoring" : "Disabled";
                _isGameSyncOverriding = true;
                await RestoreSnapshot(snap);
            }
            catch (Exception ex) { if (!IsDisposed) Program.Report(ex, false); }
            finally
            {
                _isGameSyncOverriding = false;
                if (!IsDisposed && !_isClosing)
                {
                    ApplyCapabilityUi();
                    _jelli?.PublishState();
                }
                _gameSyncTransitionLock.Release();
            }
        }

        private async Task RestoreSnapshot(DashboardSnapshot snap)
        {
            if (snap.TouchPower && snap.PowerMode != GameProfile.DontChangeMode)
            {
                bool isOnAc = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                if (_wmi.Capabilities.AllowsPower(snap.PowerMode, isOnAc))
                    ApplyPowerMode(snap.PowerMode, PowerByteToBtn(snap.PowerMode), persistPreference: false);
                else if (_wmi.Capabilities.AllowsPower(0x01, isOnAc))
                    ApplyPowerMode(0x01, PowerByteToBtn(0x01), persistPreference: false);
            }

            if (snap.TouchFan && snap.FanMode != GameProfile.DontChangeMode)
            {
                if (snap.FanMode == 0x03 && _wmi.Capabilities.CanWrite(HardwareFeature.FanManual))
                {
                    if (snap.FanCurveWasEnabled)
                    {
                        _fanCurveEnabled = true;
                        HighlightBtn(_btnFanCurve, ref _activeCustomSubBtn);
                        _cpuFanSlider.Enabled = false;
                        _gpuFanSlider.Enabled = false;
                        ApplyFanMode(snap.FanMode, FanByteToBtn(snap.FanMode), persistPreference: false);
                    }
                    else
                    {
                        _fanCurveEnabled = false;
                        HighlightBtn(_btnFixedSpeed, ref _activeCustomSubBtn);
                        _cpuFanSlider.Enabled = true;
                        _gpuFanSlider.Enabled = true;
                        int cpuSpeed = Math.Clamp(snap.CpuFanSpeed, _cpuFanSlider.Minimum, _cpuFanSlider.Maximum);
                        int gpuSpeed = Math.Clamp(snap.GpuFanSpeed, _gpuFanSlider.Minimum, _gpuFanSlider.Maximum);
                        _cpuFanSlider.Value = cpuSpeed;
                        _gpuFanSlider.Value = gpuSpeed;
                        _lblCpuFanSpeedHdr.Text = $"CPU FAN: {cpuSpeed}%";
                        _lblGpuFanSpeedHdr.Text = $"GPU FAN: {gpuSpeed}%";
                        ApplyFanMode(snap.FanMode, FanByteToBtn(snap.FanMode), persistPreference: false,
                            afterBehavior: () => _wmi.SetFanSpeed((byte)cpuSpeed, (byte)gpuSpeed));
                    }
                }
                else
                {
                    ApplyFanMode(snap.FanMode, FanByteToBtn(snap.FanMode), persistPreference: false);
                }
            }

            if (snap.TouchRefreshRate && snap.RefreshRate > 0)
                ApplyDisplayMode(snap.RefreshRate, (snap.RefreshRate <= 60 || _btnMaxHz == null) ? _btn60Hz : _btnMaxHz, persistPreference: false);

            if (snap.TouchBatteryLimit && snap.BatteryLimit >= 0)
                await ApplyBatteryLimitAsync(snap.BatteryLimit == 1, persistPreference: false);

            if (snap.TouchWinKey && _switchWinKeyLock != null)
            {
                _changingHardwareToggle = true;
                try
                {
                    _switchWinKeyLock.Checked = snap.WasWinKeyLocked;
                    if (_trayWinKey != null) _trayWinKey.Checked = snap.WasWinKeyLocked;
                }
                finally { _changingHardwareToggle = false; }
                PredatorKeyHook.SetWinKeyLocked(snap.WasWinKeyLocked);
                if (_wmi.Capabilities.SupportsWinKey)
                    _ = Task.Run(() => { try { _wmi.SetWinKeyLock(snap.WasWinKeyLocked); } catch { } });
            }

            if (snap.TouchLcdOverdrive && _switchLcdOverdrive != null && _wmi.Capabilities.SupportsLcdOverdrive)
            {
                _changingHardwareToggle = true;
                try { _switchLcdOverdrive.Checked = snap.WasLcdOverdriveEnabled; }
                finally { _changingHardwareToggle = false; }
                _ = Task.Run(() => { try { _wmi.SetLcdOverdrive(snap.WasLcdOverdriveEnabled); } catch { } });
            }

            if (!snap.TouchRgb || !_wmi.Keyboard.SupportsRgb || !_rgbModeValues.Contains(snap.RgbMode)) return;

            await Task.Delay(500);
            if (IsDisposed) return;

            var keyboardUiRestore = KeyboardControlProjection.From(_wmi.Capabilities);
            int rgbMode = Math.Clamp(snap.RgbMode, 0, 8);
            int bright = Math.Clamp(snap.RgbBrightness, _brightnessSlider.Minimum, _brightnessSlider.Maximum);
            int speed = Math.Clamp(snap.RgbSpeed, _speedSlider.Minimum, _speedSlider.Maximum);
            byte mappedSpeed = (byte)Math.Clamp(Math.Round(speed * 9.0 / 100.0), 1, 9);

            if (rgbMode == 0)
            {
                if (snap.ZoneColors != null && snap.ZoneColors.Length >= 4)
                {
                    for (int i = 0; i < Math.Min(_currentZoneColors.Length, snap.ZoneColors.Length); i++)
                    {
                        _currentZoneColors[i] = snap.ZoneColors[i];
                        if (_btnZones[i] != null) _btnZones[i].ColorIndicator = snap.ZoneColors[i];
                    }
                    if (_btnAllZones != null) _btnAllZones.ColorIndicator = _currentZoneColors[0];
                }
                var zoneColors = _currentZoneColors.Take(Math.Max(1, keyboardUiRestore.ZoneCount)).ToArray();
                await Task.Run(() => _wmi.Set4ZoneColors(zoneColors, 0, (byte)Math.Clamp(bright, 0, 100), mappedSpeed));
            }
            else
            {
                byte r = (byte)Math.Clamp(snap.RgbR, 0, 255);
                byte g = (byte)Math.Clamp(snap.RgbG, 0, 255);
                byte b = (byte)Math.Clamp(snap.RgbB, 0, 255);
                await Task.Run(() => _wmi.SetRgbMode(rgbMode, r, g, b, (byte)Math.Clamp(bright, 0, 100), mappedSpeed, 0));
            }
            if (IsDisposed) return;
            if (SelectedRgbMode != rgbMode)
                SelectRgbMode(rgbMode);
            _brightnessSlider.Value = bright;
            _speedSlider.Value = speed;
            CheckRgbTrayFromMode(rgbMode);
            UpdateRgbControlsState(rgbMode);
        }

        #endregion

        #region Telemetry & Power Rules

        private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
        {
            if (_isClosing || IsDisposed || !IsHandleCreated) return;
            if (e.Mode == PowerModes.Suspend)
            {
                _wmi.PrepareForSuspend();
                _wmi.InvalidateCompatibility();
                return;
            }
            if (e.Mode == PowerModes.StatusChange)
            {
                var currentPowerLine = SystemInformation.PowerStatus.PowerLineStatus;
                if (currentPowerLine != _lastObservedPowerLineStatus)
                {
                    _lastObservedPowerLineStatus = currentPowerLine;
                    _wmi.RequestCompatibilityRefresh();
                }
                return;
            }
            if (e.Mode != PowerModes.Resume) return;
            _wmi.InvalidateCompatibility();

            try { BeginInvoke(new Action(async () => await ResyncAfterResume())); }
            catch { }
        }

        private async Task ResyncAfterResume()
        {
            if (_isResyncing) return;
            _isResyncing = true;

            try
            {
                _isPluggedIn = null;
                _lastCurveCpuSpeed = -1;
                _lastCurveGpuSpeed = -1;

                var snap = CaptureCurrentState();
                snap.RefreshRate = _activeDisplayBtn == _btn60Hz ? 60 : _maxHz;

                // Re-identify interfaces before replaying any supported application state.
                await _wmi.RefreshCompatibilityAsync();
                _wmi.RecoverAfterResume();
                await Task.Delay(2000);
                if (_isClosing || IsDisposed) return;

                _isGameSyncOverriding = true;
                try { await RestoreSnapshot(snap); }
                finally { _isGameSyncOverriding = false; }
            }
            catch (Exception ex) { Program.Report(ex, false); }
            finally
            {
                _pendingPluggedIn = null;
                _powerLineStableTicks = 0;
                _isResyncing = false;
            }
        }

        internal static bool? DebouncePowerLine(PowerLineStatus line, bool? current, ref bool? pending, ref int ticks)
        {
            if (line == PowerLineStatus.Unknown)
            {
                pending = null;
                ticks = 0;
                return current;
            }

            bool pluggedIn = line == PowerLineStatus.Online;

            if (pending != pluggedIn)
            {
                pending = pluggedIn;
                ticks = 1;
            }
            else if (ticks < 2)
            {
                ticks++;
            }

            return ticks >= 2 ? pluggedIn : current;
        }

        // ============================================================================================
        // SECTION 4: 1Hz ZERO-ALLOCATION TELEMETRY LOOP & SENSOR GAUGE UPDATES
        // ============================================================================================

        private void OnTelemetryReceived(TelemetrySnapshot snap)
        {
            _lastTelemetryTick = Environment.TickCount64;
            _jelliTelemetry = snap;
            bool? confirmed = DebouncePowerLine(snap.PowerLine, _isPluggedIn, ref _pendingPluggedIn, ref _powerLineStableTicks);

            if (confirmed != _isPluggedIn && !_isResyncing)
            {
                try { ApplyPowerRules(confirmed == true); }
                catch (Exception ex) { Program.Report(ex, false); }
                finally { _isPluggedIn = confirmed; }
            }

            _cpuTemp = snap.CpuTemp;
            _gpuTemp = snap.GpuTemp;
            _cpuFanRpm = snap.CpuFanRpm;
            _gpuFanRpm = snap.GpuFanRpm;
            _auxFanRpm = snap.AuxFanRpm;

            // Zero-allocation cached debounced telemetry updates (no GC allocations on idle)
            bool tempsChanged = false;
            if (_prevCpuTemp != _cpuTemp)
            {
                _lblCpuTemp.Text = FormatTemp(_cpuTemp);
                _lblCpuTemp.ForeColor = TempColor(_cpuTemp ?? 0);
                _prevCpuTemp = _cpuTemp;
                tempsChanged = true;
            }
            if (_prevGpuTemp != _gpuTemp)
            {
                _lblGpuTemp.Text = FormatTemp(_gpuTemp);
                _lblGpuTemp.ForeColor = TempColor(_gpuTemp ?? 0);
                _prevGpuTemp = _gpuTemp;
                tempsChanged = true;
            }

            if (_prevCpuFanRpm != _cpuFanRpm)
            {
                _lblCpuRpm.Text = _cpuFanRpm.HasValue ? $"{_cpuFanRpm.Value} RPM" : "N/A";
                _prevCpuFanRpm = _cpuFanRpm;
            }
            if (_prevGpuFanRpm != _gpuFanRpm)
            {
                _lblGpuRpm.Text = _gpuFanRpm.HasValue ? $"{_gpuFanRpm.Value} RPM" : "N/A";
                _prevGpuFanRpm = _gpuFanRpm;
            }
            if (_lblAuxRpm != null && _prevAuxFanRpm != _auxFanRpm)
            {
                _lblAuxRpm.Text = _auxFanRpm.HasValue ? $"{_auxFanRpm.Value} RPM" : "N/A";
                _prevAuxFanRpm = _auxFanRpm;
            }

            if (tempsChanged)
                _trayIcon.Text = $"Predator Control\nCPU: {FormatTemp(_cpuTemp)}  GPU: {FormatTemp(_gpuTemp)}";

            if (_fanCurveForm != null && !_fanCurveForm.IsDisposed)
                _fanCurveForm.UpdateTemps(_cpuTemp ?? 0, _gpuTemp ?? 0);

            if (_overlayForm != null && !_overlayForm.IsDisposed && _overlayForm.Visible)
                _overlayForm.UpdateSnapshot(snap);

            _telemetryTickCount++;
            if (_telemetryTickCount % 30 == 0)
            {
                UpdateBatteryHealthUI(forceRefresh: false);
                _ = Task.Run(() =>
                {
                    var before = _wmi.Capabilities;
                    _wmi.RefreshServiceAvailability();
                    if (!ReferenceEquals(before, _wmi.Capabilities))
                        SafeInvoke(ApplyCapabilityUi);
                });
            }

            ApplyFanCurve();
            EnforceManualThermalFloor();
        }

        private (int Cpu, int Gpu)? _manualFloorApplied;
        private int _fanCurveWriteInFlight;

        // Manual fan speeds have no temperature feedback of their own: raise them while hot, restore the slider values after.
        private void EnforceManualThermalFloor()
        {
            if (_fanCurveEnabled || GetCurrentFanByte() != 0x03 || !_wmi.Capabilities.CanWrite(HardwareFeature.FanManual))
            {
                _manualFloorApplied = null;
                return;
            }
            if (FanCurveSafety.MustRecover(_cpuTemp, _gpuTemp, Environment.TickCount64 - _lastTelemetryTick))
            {
                _manualFloorApplied = null;
                if (Interlocked.CompareExchange(ref _fanCurveWriteInFlight, 1, 0) == 0)
                {
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            _wmi.RecoverAutomaticFans();
                            if (_wmi.LastOperation?.Accepted == true)
                                SafeInvoke(() =>
                                {
                                    HighlightBtn(_btnAutoFan, ref _activeFanBtn);
                                    if (_lblFanStatus != null) _lblFanStatus.Text = "Sensor unavailable · firmware Auto";
                                });
                        }
                        finally { Interlocked.Exchange(ref _fanCurveWriteInFlight, 0); }
                    });
                }
                return;
            }

            int floor = FanCurveSafety.FloorSpeed(_cpuTemp, _gpuTemp);
            int cpu = _cpuFanSlider.Value, gpu = _gpuFanSlider.Value;
            var desired = floor > 0 ? (Cpu: Math.Max(cpu, floor), Gpu: Math.Max(gpu, floor)) : (Cpu: cpu, Gpu: gpu);
            bool engaged = floor > 0 && (desired.Cpu != cpu || desired.Gpu != gpu);
            if ((engaged || _manualFloorApplied.HasValue) && _manualFloorApplied != desired)
            {
                if (Interlocked.CompareExchange(ref _fanCurveWriteInFlight, 1, 0) != 0) return;
                _ = Task.Run(() =>
                {
                    try
                    {
                        if (_wmi.SetFanSpeed((byte)desired.Cpu, (byte)desired.Gpu))
                            _manualFloorApplied = engaged ? desired : null;
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _fanCurveWriteInFlight, 0);
                    }
                });
            }
        }

        private void ApplyFanCurve()
        {
            if (!_fanCurveEnabled || !_wmi.Capabilities.CanWrite(HardwareFeature.FanCurve)) return;
            if (GetCurrentFanByte() != 0x03 && !_curveAwaitingSensors) return;
            if (FanCurveSafety.MustRecover(_cpuTemp, _gpuTemp, Environment.TickCount64 - _lastTelemetryTick))
            {
                _curveAwaitingSensors = true;
                _cpuTempHistory.Clear(); _gpuTempHistory.Clear();
                if (Interlocked.CompareExchange(ref _fanCurveWriteInFlight, 1, 0) == 0)
                {
                    _ = Task.Run(() =>
                    {
                        try { _wmi.RecoverAutomaticFans(); }
                        catch { }
                        finally { Interlocked.Exchange(ref _fanCurveWriteInFlight, 0); }
                    });
                }
                _lastCurveCpuSpeed = _lastCurveGpuSpeed = _lastCurveAuxSpeed = -1;
                _lblFanStatus.Text = "Sensor unavailable · requested firmware Auto";
                return;
            }

            if (_curveAwaitingSensors)
            {
                if (Interlocked.CompareExchange(ref _fanCurveWriteInFlight, 1, 0) != 0) return;
                _ = Task.Run(() =>
                {
                    try
                    {
                        var recovered = _wmi.SetFanBehavior(3);
                        if (recovered.Accepted)
                        {
                            SafeInvoke(() =>
                            {
                                _curveAwaitingSensors = false;
                                HighlightBtn(_btnCustomFan, ref _activeFanBtn);
                            });
                        }
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _fanCurveWriteInFlight, 0);
                    }
                });
                return;
            }

            // Rolling 3-sample average for temperature inputs to avoid micro-spikes
            if (_cpuTemp.HasValue && _cpuTemp.Value > 0)
            {
                _cpuTempHistory.Enqueue(_cpuTemp.GetValueOrDefault());
                if (_cpuTempHistory.Count > 3) _cpuTempHistory.Dequeue();
            }
            if (_gpuTemp.HasValue && _gpuTemp.Value > 0)
            {
                _gpuTempHistory.Enqueue(_gpuTemp.GetValueOrDefault());
                if (_gpuTempHistory.Count > 3) _gpuTempHistory.Dequeue();
            }

            int avgCpuTemp = _cpuTempHistory.Count > 0 ? (int)Math.Round(_cpuTempHistory.Average()) : (_cpuTemp ?? 0);
            int avgGpuTemp = _gpuTempHistory.Count > 0 ? (int)Math.Round(_gpuTempHistory.Average()) : (_gpuTemp ?? 0);

            int thermalFloor = FanCurveSafety.FloorSpeed(_cpuTemp, _gpuTemp);
            int cpuMin = _cpuFanSlider?.Minimum ?? 10;
            int cpuMax = _cpuFanSlider?.Maximum ?? 100;
            int gpuMin = _gpuFanSlider?.Minimum ?? 10;
            int gpuMax = _gpuFanSlider?.Maximum ?? 100;
            int targetCpuSpeed = Math.Clamp(Math.Max(InterpolateCurve(_cpuCurvePoints, Math.Max(avgCpuTemp, _cpuTemp.GetValueOrDefault())), thermalFloor), cpuMin, cpuMax);
            int targetGpuSpeed = Math.Clamp(Math.Max(InterpolateCurve(_gpuCurvePoints, Math.Max(avgGpuTemp, _gpuTemp.GetValueOrDefault())), thermalFloor), gpuMin, gpuMax);

            long now = Environment.TickCount64;

            // CPU Fan Hysteresis: instant ramp-up when hot, 3s hold time before stepping down
            int cpuSpeed = targetCpuSpeed;
            if (targetCpuSpeed < _lastCurveCpuSpeed)
            {
                if (now - _lastCpuDownstepTick < 3000)
                {
                    cpuSpeed = _lastCurveCpuSpeed;
                }
                else
                {
                    _lastCpuDownstepTick = now;
                }
            }
            else
            {
                _lastCpuDownstepTick = now;
            }

            // GPU Fan Hysteresis: instant ramp-up when hot, 3s hold time before stepping down
            int gpuSpeed = targetGpuSpeed;
            if (targetGpuSpeed < _lastCurveGpuSpeed)
            {
                if (now - _lastGpuDownstepTick < 3000)
                {
                    gpuSpeed = _lastCurveGpuSpeed;
                }
                else
                {
                    _lastGpuDownstepTick = now;
                }
            }
            else
            {
                _lastGpuDownstepTick = now;
            }

            bool cpuOrGpuChanged = cpuSpeed != _lastCurveCpuSpeed || gpuSpeed != _lastCurveGpuSpeed;
            if (cpuOrGpuChanged)
            {
                if (_cpuFanSlider != null) _cpuFanSlider.Value = cpuSpeed;
                if (_lblCpuFanSpeedHdr != null) _lblCpuFanSpeedHdr.Text = $"CPU FAN: {cpuSpeed}%";
                if (_gpuFanSlider != null) _gpuFanSlider.Value = gpuSpeed;
                if (_lblGpuFanSpeedHdr != null) _lblGpuFanSpeedHdr.Text = $"GPU FAN: {gpuSpeed}%";
            }

            int? newAuxSpeed = null;
            if (_wmi.HasAuxFan)
            {
                int auxMin = _auxFanSlider?.Minimum ?? gpuMin;
                int auxMax = _auxFanSlider?.Maximum ?? gpuMax;
                int maxTemp = Math.Max(Math.Max(avgCpuTemp, avgGpuTemp), Math.Max(_cpuTemp.GetValueOrDefault(), _gpuTemp.GetValueOrDefault()));
                int targetAuxSpeed = Math.Clamp(Math.Max(InterpolateCurve(_gpuCurvePoints, maxTemp), thermalFloor), auxMin, auxMax);
                int auxSpeed = targetAuxSpeed;

                if (targetAuxSpeed < _lastCurveAuxSpeed)
                {
                    if (now - _lastAuxDownstepTick < 3000)
                    {
                        auxSpeed = _lastCurveAuxSpeed;
                    }
                    else
                    {
                        _lastAuxDownstepTick = now;
                    }
                }
                else
                {
                    _lastAuxDownstepTick = now;
                }

                if (auxSpeed != _lastCurveAuxSpeed)
                {
                    newAuxSpeed = auxSpeed;
                    if (_auxFanSlider != null)
                    {
                        _auxFanSlider.Value = auxSpeed;
                        if (_lblAuxFanSpeedHdr != null)
                            _lblAuxFanSpeedHdr.Text = $"AUX FAN: {auxSpeed}%";
                    }
                }
            }

            if ((cpuOrGpuChanged || newAuxSpeed.HasValue) && Interlocked.CompareExchange(ref _fanCurveWriteInFlight, 1, 0) == 0)
            {
                int dispatchCpu = cpuSpeed, dispatchGpu = gpuSpeed;
                int? dispatchAux = newAuxSpeed;
                int fanSeq = Volatile.Read(ref _fanRequestSeq);
                _ = Task.Run(() =>
                {
                    try
                    {
                        if (Volatile.Read(ref _fanRequestSeq) != fanSeq) return;
                        bool cpuGpuOk = cpuOrGpuChanged && _wmi.SetFanSpeed((byte)dispatchCpu, (byte)dispatchGpu);
                        bool auxOk = dispatchAux.HasValue && Volatile.Read(ref _fanRequestSeq) == fanSeq && _wmi.SetAuxFanSpeed((byte)dispatchAux.Value);
                        SafeInvoke(() =>
                        {
                            if (Volatile.Read(ref _fanRequestSeq) != fanSeq || !_fanCurveEnabled) return;
                            if (cpuGpuOk)
                            {
                                _lastCurveCpuSpeed = dispatchCpu;
                                _lastCurveGpuSpeed = dispatchGpu;
                            }
                            if (auxOk && dispatchAux.HasValue)
                            {
                                _lastCurveAuxSpeed = dispatchAux.Value;
                            }
                        });
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _fanCurveWriteInFlight, 0);
                    }
                });
            }
        }

        private static int InterpolateCurve(List<Point> curve, int temp)
        {
            if (curve.Count == 0) return 50;
            if (temp <= curve[0].X) return curve[0].Y;
            if (temp >= curve[^1].X) return curve[^1].Y;

            for (int i = 0; i < curve.Count - 1; i++)
            {
                if (temp >= curve[i].X && temp <= curve[i + 1].X)
                {
                    float span = curve[i + 1].X - curve[i].X;
                    if (span == 0) return curve[i].Y;
                    float t = (temp - curve[i].X) / span;
                    return (int)Math.Round(curve[i].Y + t * (curve[i + 1].Y - curve[i].Y));
                }
            }
            return curve[^1].Y;
        }

        private void ApplyPowerRules(bool pluggedIn, bool applyPreference = true)
        {
            foreach (var c in PowerControls())
            {
                bool allowed = _wmi.Capabilities.AllowsPower(c.Mode, pluggedIn);
                c.Button.Enabled = allowed;
                if (c.Tray != null) c.Tray.Enabled = allowed;
            }
            if (_loadingPreferences || !applyPreference)
            {
                _jelli?.PublishState();
                return;
            }
            var values = pluggedIn ? _acModeValues : _batteryModeValues;
            int index = pluggedIn ? _cboAcProfile.SelectedIndex : _cboBatteryProfile.SelectedIndex;
            if (index > 0 && index < values.Length && _wmi.Capabilities.AllowsPower(values[index], pluggedIn))
            {
                ApplyPowerMode(values[index], PowerByteToBtn(values[index]));
                return;
            }
            byte currentMode = GetCurrentPowerByte();
            if (!_wmi.Capabilities.AllowsPower(currentMode, pluggedIn) && _wmi.Capabilities.AllowsPower(1, pluggedIn))
            {
                ApplyPowerMode(1, PowerByteToBtn(1), persistPreference: false);
                return;
            }
            _jelli?.PublishState();
        }

        private static Color TempColor(int temp) => temp switch
        {
            <= 0 => Color.FromArgb(107, 114, 128),
            < 55 => Color.FromArgb(0, 200, 160),
            < 72 => Color.FromArgb(255, 220, 50),
            < 87 => Color.FromArgb(255, 140, 0),
            _ => Color.FromArgb(255, 60, 60)
        };

        #endregion
    }
}

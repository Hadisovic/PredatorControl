using Microsoft.Win32;

namespace PredatorControlApp;

public partial class Form1
{
    private PredatorToggle? _switchKeyboardPower;
    private Label? _lblKeyboardPower;
    private PredatorToggle? _switchChassisLogo;
    private PredatorDropDown? _cboChassisLogoMode;
    private PredatorButton? _btnChassisLogoColor;
    private PredatorSlider? _chassisLogoBrightnessSlider;
    private PredatorSlider? _chassisLogoSpeedSlider;
    private Label? _lblChassisLogoToggle;
    private Label? _lblChassisLogoMode;
    private Label? _lblChassisLogoBrightness;
    private Label? _lblChassisLogoSpeed;
    private Label? _lblChassisLogoStatus;
    private Label? _lblDynamicLightingWarning;
    private PredatorDropDown? _cboLightbarMode;
    private PredatorButton? _btnLightbarColor;
    private PredatorSlider? _lightbarBrightnessSlider;
    private PredatorSlider? _lightbarSpeedSlider;
    private Label? _lblLightbarMode;
    private Label? _lblLightbarBrightness;
    private Label? _lblLightbarSpeed;
    private Label? _lblLightbarStatus;
    private Color _lightbarColor = Color.FromArgb(0, 229, 255);
    private bool _lightbarBusy;
    private ChassisLogoMode[] _chassisLogoModeValues = [ChassisLogoMode.Static];
    private Color _chassisLogoColor = Color.FromArgb(0, 229, 255);
    private bool _updatingChassisLogo;
    private bool _chassisLogoBusy;
    private int _chassisLogoPollInFlight;
    private bool _restoringLighting = true;
    private bool _updatingKeyboard;
    private bool _keyboardBusy;
    private int _idleTimeoutReadInFlight;
    private string? _keyboardNotice;
    private string? _keyboardUiSignature;
    private Label? _lblKeyboardEvidence;

    private static string KeyboardUiSignature(KeyboardControlProjection projection, HardwareCapabilities capabilities)
    {
        var logoStatus = capabilities.Results.GetValueOrDefault(HardwareFeature.ChassisLogo)?.Status ?? CapabilityStatus.Unsupported;
        var lightbarStatus = capabilities.Results.GetValueOrDefault(HardwareFeature.Lightbar)?.Status ?? CapabilityStatus.Unsupported;
        var logoModes = string.Join(',', capabilities.ChassisLighting.SupportedModes.Select(m => (int)m));
        return $"{projection.Rgb}|{projection.ZoneCount}|{string.Join(',', projection.Effects)}|{projection.Power}|{projection.Brightness}|{projection.EffectSpeed}|{projection.IdleTimeout}|{projection.FixedColor}|{capabilities.SupportsChassisLogo}|{capabilities.ChassisLighting.Kind}|{logoModes}|{logoStatus}|{capabilities.WindowsDynamicLightingEnabled}|{capabilities.SupportsLightbar}|{lightbarStatus}";
    }

    private void RefreshKeyboardCapabilityUi(HardwareCapabilities capabilities)
    {
        var projection = KeyboardControlProjection.From(capabilities);
        if (!capabilities.IsCurrent)
        {
            if (_lblKeyboardEvidence != null) _lblKeyboardEvidence.Text = projection.Explanation;
            return;
        }
        string signature = KeyboardUiSignature(projection, capabilities);
        if (_keyboardUiSignature == null) _keyboardUiSignature = signature;
        if (_keyboardUiSignature != signature && _tabPanels[2] != null)
        {
            int mode = SelectedRgbMode, brightness = _brightnessSlider.Value, speed = _speedSlider.Value;
            bool restoring = _restoringLighting;
            var previousTarget = _buildTarget;
            _restoringLighting = true;
            try
            {
                var page = _tabPanels[2];
                foreach (Control control in page.Controls.Cast<Control>().ToArray())
                {
                    if (control is Panel separator) _separators.Remove(separator);
                    control.Dispose();
                }
                page.Controls.Clear();
                Array.Clear(_btnZones);
                Array.Clear(_btnPresetColors);
                _switchKeyboardPower = null; _switchBacklight30s = null!;
                _lblKeyboardPower = _lblKeyboardEvidence = null; _lblBacklight30s = null!;
                _switchChassisLogo = null; _cboChassisLogoMode = null; _btnChassisLogoColor = null;
                _chassisLogoBrightnessSlider = null; _chassisLogoSpeedSlider = null;
                _lblChassisLogoToggle = _lblChassisLogoMode = _lblChassisLogoBrightness = _lblChassisLogoSpeed = _lblChassisLogoStatus = null;
                _lblDynamicLightingWarning = null;
                _cboLightbarMode = null; _btnLightbarColor = null;
                _lightbarBrightnessSlider = null; _lightbarSpeedSlider = null;
                _lblLightbarMode = _lblLightbarBrightness = _lblLightbarSpeed = _lblLightbarStatus = null;
                _lblBrightHdr = null!; _lblSpeedHdr = null!; _lblDirectionHdr = null; _cboRgbDirection = null;
                _btnAllZones = _btnCustomColor = null!;
                _btnSaveRgbProfile = _btnNewRgbProfile = _btnDeleteRgbProfile = null!;
                BuildKeyboardPage(capabilities);
                _brightnessSlider.Value = Math.Clamp(brightness, _brightnessSlider.Minimum, _brightnessSlider.Maximum);
                _speedSlider.Value = Math.Clamp(speed, _speedSlider.Minimum, _speedSlider.Maximum);
                SelectRgbMode(projection.AllowsEffect(mode) ? mode : projection.Effects.FirstOrDefault(-1));
                if (!projection.AllowsZone(_selectedZone)) _selectedZone = -1;
                LoadRgbProfilesIntoUi();
                UpdateRgbControlsState(SelectedRgbMode);
                _keyboardUiSignature = signature;
                ApplyCurrentTheme();
            }
            finally { _restoringLighting = restoring; _buildTarget = previousTarget; }
        }
        if (_lblKeyboardEvidence != null) _lblKeyboardEvidence.Text = projection.Explanation;
        UpdateKeyboardSwitches();
        UpdateChassisLogoUi(capabilities);
        if (projection.IdleTimeout && !_wmi.KeyboardControl.State.IdleTimeout.HasValue &&
            Interlocked.CompareExchange(ref _idleTimeoutReadInFlight, 1, 0) == 0)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    if (_wmi.KeyboardControl.RefreshIdleTimeout())
                        SafeInvoke(() => { UpdateKeyboardSwitches(); _jelli?.PublishState(); });
                }
                finally { Interlocked.Exchange(ref _idleTimeoutReadInFlight, 0); }
            });
        }
    }

    private static void PersistKeyboardSetting(string name, int value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\PredatorControl");
        CompatibilitySettings.Write(key, name, value);
    }

    private static bool? ExplicitKeyboardPreference(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\PredatorControl");
        return CompatibilitySettings.Read(key, name) is int value && value is 0 or 1 ? value == 1 : null;
    }

    private void RestoreKeyboardPreferences()
    {
        // Legacy Brightness/RGB_Mode/Backlight30s values are intentionally not migrated.
        // A missing preference means preserve firmware state, including on first launch.
        if (_wmi.Keyboard.Kind == KeyboardKind.Binary)
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\PredatorControl");
            var preferences = KeyboardPreferences.Read(name => CompatibilitySettings.Read(key, name));
            var projection = KeyboardControlProjection.From(_wmi.Capabilities);
            var result = _wmi.KeyboardControl.Restore(projection.Power ? preferences.Enabled : null,
                projection.IdleTimeout ? preferences.IdleTimeout : null);
            _keyboardNotice = result?.Message;
            if (projection.IdleTimeout && !preferences.IdleTimeout.HasValue)
                _wmi.KeyboardControl.RefreshIdleTimeout();
        }
        else if (_wmi.Keyboard.SupportsRgb)
        {
            if (ExplicitKeyboardPreference("KeyboardLightingConfigured") == true)
            {
                _restoringLighting = false;
                try { ApplyRgbModeFromDropdown(SelectedRgbMode); }
                finally { _restoringLighting = true; }
            }
            var timeout = ExplicitKeyboardPreference("KeyboardIdleTimeout");
            if (KeyboardControlProjection.From(_wmi.Capabilities).IdleTimeout)
            {
                if (timeout.HasValue)
                    _keyboardNotice = _wmi.KeyboardControl.Apply(null, timeout).Message;
                else
                    _wmi.KeyboardControl.RefreshIdleTimeout();
            }
        }
        UpdateKeyboardSwitches();
    }

    private void UpdateKeyboardSwitches()
    {
        _updatingKeyboard = true;
        try
        {
            var projection = KeyboardControlProjection.From(_wmi.Capabilities);
            var state = _wmi.KeyboardControl.State;
            if (_lblKeyboardPower != null)
                _lblKeyboardPower.Text = state.Enabled.HasValue ? "Keyboard backlight" : "Keyboard backlight (unverified)";
            if (_lblBacklight30s != null)
                _lblBacklight30s.Text = state.IdleTimeout.HasValue ? "Turn off after 30 seconds idle" : "Idle sleep · 30 sec (unverified)";
            if (_switchKeyboardPower != null)
            {
                _switchKeyboardPower.Checked = state.Enabled ?? false;
                _switchKeyboardPower.Visible = projection.Power;
                _switchKeyboardPower.Enabled = !_keyboardBusy && projection.Power;
            }
            if (_switchBacklight30s != null)
            {
                _switchBacklight30s.Checked = state.IdleTimeout ?? false;
                _switchBacklight30s.Visible = projection.IdleTimeout;
                _switchBacklight30s.Enabled = !_keyboardBusy && projection.IdleTimeout;
            }
        }
        finally { _updatingKeyboard = false; }
    }

    private async Task<KeyboardOperationResult> ChangeKeyboardAsync(bool power, bool value)
    {
        var projection = KeyboardControlProjection.From(_wmi.Capabilities);
        if (power ? !projection.Power : !projection.IdleTimeout)
            return new("failed", "This keyboard control has no verified interface. No command was sent.");
        if (_keyboardBusy) return new("failed", "Wait for the current keyboard operation to finish.");
        _keyboardBusy = true;
        UpdateKeyboardSwitches();
        try
        {
            var result = await Task.Run(() => _wmi.KeyboardControl.Apply(power ? value : null, power ? null : value));
            _keyboardNotice = result.Message;
            if (result.Confirmed)
                PersistKeyboardSetting(power ? "KeyboardPowerEnabled" : "KeyboardIdleTimeout", value ? 1 : 0);
            return result;
        }
        finally
        {
            _keyboardBusy = false;
            if (!IsDisposed) UpdateKeyboardSwitches();
        }
    }

    private async Task ChangeKeyboardFromClassicAsync(bool power, bool value)
    {
        try
        {
            var result = await ChangeKeyboardAsync(power, value);
            if (!IsDisposed) MessageBox.Show(this, result.Message, "Keyboard backlight", MessageBoxButtons.OK,
                result.Confirmed ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        catch (Exception ex) { if (!IsDisposed) Program.Report(ex, false); }
    }

    private ChassisLogoMode SelectedChassisLogoMode =>
        _cboChassisLogoMode != null && _cboChassisLogoMode.SelectedIndex >= 0 && _cboChassisLogoMode.SelectedIndex < _chassisLogoModeValues.Length
            ? _chassisLogoModeValues[_cboChassisLogoMode.SelectedIndex]
            : ChassisLogoMode.Static;

    private static string FormatChassisLogoModeName(ChassisLogoMode mode) => mode switch
    {
        ChassisLogoMode.Static => "Static",
        ChassisLogoMode.Breathing => "Breathing",
        ChassisLogoMode.Neon => "Neon",
        ChassisLogoMode.Off => "Off",
        _ => mode.ToString()
    };

    private void UpdateChassisLogoUi(HardwareCapabilities? capabilities = null, bool refreshFromHardware = true)
    {
        var caps = capabilities ?? _wmi.Capabilities;
        bool supported = caps.SupportsChassisLogo;
        var evidence = caps.Results.GetValueOrDefault(HardwareFeature.ChassisLogo);
        var state = supported ? _cachedChassisLogoState : null;

        if (supported && refreshFromHardware && caps.IsCurrent && Interlocked.CompareExchange(ref _chassisLogoPollInFlight, 1, 0) == 0)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    var latest = _wmi.GetChassisLogoState();
                    _cachedChassisLogoState = latest;
                    SafeInvoke(() => UpdateChassisLogoUi(_wmi.Capabilities, refreshFromHardware: false));
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _chassisLogoPollInFlight, 0);
                }
            });
        }

        _updatingChassisLogo = true;
        try
        {
            if (_switchChassisLogo != null)
            {
                _switchChassisLogo.Visible = supported;
                _switchChassisLogo.Enabled = supported && !_chassisLogoBusy;
                if (state != null) _switchChassisLogo.Checked = state.Enabled;
            }
            if (_cboChassisLogoMode != null)
            {
                _cboChassisLogoMode.Visible = supported;
                _cboChassisLogoMode.Enabled = supported && !_chassisLogoBusy;
                if (state != null)
                {
                    int idx = Array.IndexOf(_chassisLogoModeValues, state.Mode);
                    if (idx >= 0) _cboChassisLogoMode.SelectedIndex = idx;
                }
            }
            if (state != null)
            {
                _chassisLogoColor = Color.FromArgb(state.Red, state.Green, state.Blue);
            }
            var activeMode = state?.Mode ?? SelectedChassisLogoMode;
            bool colorRelevant = supported && caps.ChassisLighting.SupportsColor && activeMode is not (ChassisLogoMode.Neon or ChassisLogoMode.Off);
            if (_btnChassisLogoColor != null)
            {
                _btnChassisLogoColor.Visible = supported && caps.ChassisLighting.SupportsColor;
                _btnChassisLogoColor.Enabled = colorRelevant && !_chassisLogoBusy;
                _btnChassisLogoColor.ColorIndicator = _chassisLogoColor;
            }
            if (_chassisLogoBrightnessSlider != null && _lblChassisLogoBrightness != null)
            {
                _chassisLogoBrightnessSlider.Visible = _lblChassisLogoBrightness.Visible = supported && caps.ChassisLighting.SupportsBrightness;
                _chassisLogoBrightnessSlider.Enabled = supported && caps.ChassisLighting.SupportsBrightness && !_chassisLogoBusy;
                if (state != null)
                    _chassisLogoBrightnessSlider.Value = Math.Clamp(state.Brightness, _chassisLogoBrightnessSlider.Minimum, _chassisLogoBrightnessSlider.Maximum);
                _lblChassisLogoBrightness.Text = $"LOGO BRIGHTNESS: {_chassisLogoBrightnessSlider.Value}%";
            }
            if (_chassisLogoSpeedSlider != null && _lblChassisLogoSpeed != null)
            {
                bool showSpeed = supported && caps.ChassisLighting.SupportsSpeed;
                _chassisLogoSpeedSlider.Visible = _lblChassisLogoSpeed.Visible = showSpeed;
                _chassisLogoSpeedSlider.Enabled = showSpeed && activeMode is ChassisLogoMode.Breathing or ChassisLogoMode.Neon && !_chassisLogoBusy;
                if (state != null && state.Speed >= 1)
                    _chassisLogoSpeedSlider.Value = Math.Clamp(state.Speed, _chassisLogoSpeedSlider.Minimum, _chassisLogoSpeedSlider.Maximum);
                _lblChassisLogoSpeed.Text = $"LOGO SPEED: {_chassisLogoSpeedSlider.Value}";
            }
            if (_lblChassisLogoStatus != null)
            {
                if (!supported)
                {
                    _lblChassisLogoStatus.Text = FormatCapabilityStatusExplanation(
                        evidence?.Status ?? CapabilityStatus.Unsupported,
                        evidence?.Evidence ?? caps.ChassisLighting.Evidence,
                        evidence?.RestrictionCode);
                }
                else if (state != null)
                {
                    string verifyTag = caps.ChassisLighting.CanVerify ? "Verified" : "Unverified readback";
                    string hex = $"#{state.Red:X2}{state.Green:X2}{state.Blue:X2}";
                    _lblChassisLogoStatus.Text = state.Enabled
                        ? $"State: On · {FormatChassisLogoModeName(state.Mode)} · {hex} · {state.Brightness}% ({verifyTag})"
                        : $"State: Off ({verifyTag})";
                }
                else
                {
                    _lblChassisLogoStatus.Text = caps.ChassisLighting.Evidence;
                }
            }
        }
        finally { _updatingChassisLogo = false; }
    }

    private async Task ApplyChassisLogoFromClassicAsync(bool enabled, ChassisLogoMode mode, Color color, byte brightness, byte speed)
    {
        if (!_wmi.Capabilities.SupportsChassisLogo || _chassisLogoBusy) return;
        _chassisLogoBusy = true;
        UpdateChassisLogoUi();
        try
        {
            var (result, latest) = await Task.Run(() =>
            {
                var r = _wmi.SetChassisLogo(enabled, mode, color, brightness, speed);
                var s = r.Accepted ? (_wmi.GetChassisLogoState() ?? new ChassisLogoState(enabled, mode, color.R, color.G, color.B, brightness, speed)) : null;
                return (r, s);
            });
            if (latest != null) _cachedChassisLogoState = latest;
            if (!IsDisposed)
            {
                UpdateChassisLogoUi(refreshFromHardware: false);
                if (_lblChassisLogoStatus != null && !string.IsNullOrWhiteSpace(result.Message))
                    _lblChassisLogoStatus.Text = result.Message;
                _jelli?.PublishState();
            }
        }
        catch (Exception ex) { if (!IsDisposed) Program.Report(ex, false); }
        finally
        {
            _chassisLogoBusy = false;
            if (!IsDisposed) UpdateChassisLogoUi(refreshFromHardware: false);
        }
    }

    private async Task ApplyRearLightbarFromClassicAsync(byte mode, byte speed, byte brightness, Color color)
    {
        if (!_wmi.Capabilities.SupportsLightbar || _lightbarBusy) return;
        _lightbarBusy = true;
        try
        {
            var result = await Task.Run(() => _wmi.SetRearLightbar(mode, speed, brightness, 0, color));
            if (!IsDisposed)
            {
                if (_lblLightbarStatus != null) _lblLightbarStatus.Text = result.Message;
                _jelli?.PublishState();
            }
        }
        catch (Exception ex) { if (!IsDisposed) Program.Report(ex, false); }
        finally
        {
            _lightbarBusy = false;
        }
    }
}

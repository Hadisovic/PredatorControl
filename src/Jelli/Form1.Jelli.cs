using System.Text.Json;

namespace PredatorControlApp;

public partial class Form1 : IJelliBackend
{
    private JelliHostForm? _jelli;
    private TelemetrySnapshot? _jelliTelemetry;
    private readonly Dictionary<string, Action<JsonElement>> _jelliActions = new();
    private readonly Dictionary<string, ToolStripMenuItem> _jelliMenuActions = new();
    private bool _jelliFallback;
    private int? _cachedUsbChargingCutoff;
    private bool? _cachedStickyKey;
    private ChassisLogoState? _cachedChassisLogoState;
    private string _cachedThrottleReasons = "None";
    private long _lastSlowJelliPollTick;
    private int _slowJelliPollInFlight;
    private int _jelliStartGeneration;
    private bool _jelliGameSyncHooked;
    private bool _jelliBrowseOpen;

    private void EnsureSlowJelliStateAsync(HardwareCapabilities capabilities, bool forceRefresh = false)
    {
        long now = Environment.TickCount64;
        bool isInitial = _lastSlowJelliPollTick == 0;
        if (!forceRefresh && !isInitial && now - _lastSlowJelliPollTick < 5000)
            return;
        if (Interlocked.CompareExchange(ref _slowJelliPollInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                int? usbCutoff = capabilities.SupportsUsbCharging ? _wmi.GetUsbChargingCutoff() : null;
                bool? stickyKey = capabilities.CanWrite(HardwareFeature.StickyKey) ? _wmi.GetStickyKey() : null;
                ChassisLogoState? logo = capabilities.SupportsChassisLogo ? _wmi.GetChassisLogoState() : null;
                string throttle = NvmlGpuMonitor.QueryThrottleReasons().Summary;

                _cachedUsbChargingCutoff = usbCutoff;
                _cachedStickyKey = stickyKey;
                _cachedChassisLogoState = logo;
                _cachedThrottleReasons = throttle;
                _lastSlowJelliPollTick = Environment.TickCount64;

                if (isInitial && _jelli != null && !IsDisposed)
                    BeginInvoke(new Action(() => _jelli?.PublishState()));
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _slowJelliPollInFlight, 0);
            }
        });
    }

    private async Task StartJelliAsync()
    {
        if (Environment.GetCommandLineArgs().Contains("--legacy-ui")) return;
        EnsureJelliGameSyncHooked();
        int gen = Interlocked.Increment(ref _jelliStartGeneration);
        JelliHostForm? host = null;
        try
        {
            host = new JelliHostForm(this);
            _jelli = host;
            await host.InitializeAsync(_overlayForm?.Visible == true);
            if (gen != _jelliStartGeneration || _jelli != host || _jelliFallback || _isClosing || IsDisposed)
            {
                if (_jelli != host)
                {
                    try { host.Dispose(); } catch { }
                }
                return;
            }
            Hide();
            _telemetryService?.SetPollingState(true);
            _telemetryService?.SetSensorMask(true);
            host.SetGaming(_overlayForm?.Visible == true);
        }
        catch (Exception ex)
        {
            if (gen != _jelliStartGeneration || _jelliFallback || _isClosing || IsDisposed)
            {
                if (host != null && _jelli == host)
                {
                    try { host.Dispose(); } catch { }
                    _jelli = null;
                }
                return;
            }
            ApplyJelliFallback(showClassicWindow: !IsHiddenStartup);
            if (ex is OperationCanceledException) return;
            Program.Report(new InvalidOperationException(
                "Jelli could not start. The native controls remain available.\n\n" +
                "If Jelli throws an error after updating to a new version, open C:\\Program Files and delete the 'PredatorControlData' folder to make it work, then try again.\n\n" +
                "Error: " + ex.Message, ex), false);
        }
    }

    internal object JelliState(JelliSettings settings)
    {
        var capabilities = _wmi.Capabilities;
        var keyboardUi = KeyboardControlProjection.From(capabilities);
        _jelliActions.Clear();
        var sections = new List<JelliSection>();
        JelliControl Button(string id, string label, PredatorButton? b) {
            _jelliActions[id] = _ => { if (b == null || !b.Enabled) throw new InvalidOperationException("This action is currently unavailable."); b.InvokeAction(); };
            return new(id, label, "button", b?.IsActive ?? false, b?.Enabled ?? false, Accent: b?.ColorIndicator is Color color ? ColorTranslator.ToHtml(color) : null);
        }
        JelliControl Toggle(string id, string label, PredatorToggle? b) {
            _jelliActions[id] = d => { if (b == null || !b.Enabled) throw new InvalidOperationException("This feature is unavailable."); b.Checked = d.GetBoolean(); };
            return new(id, label, "toggle", b?.Checked ?? false, b?.Enabled ?? false);
        }
        JelliControl Select(string id, string label, PredatorDropDown? b) {
            _jelliActions[id] = d => {
                int i = d.GetInt32();
                if (b == null || !b.Enabled || i < 0 || i >= b.Items.Count) throw new ArgumentException("Unavailable selection.");
                b.SelectedIndex = i;
            };
            return new(id, label, "select", b?.SelectedIndex ?? 0, b?.Enabled ?? false,
                b?.Items.Cast<object>().Select((v, i) => new JelliChoice(v.ToString() ?? "", i)).ToArray() ?? Array.Empty<JelliChoice>());
        }
        JelliControl Range(string id, string label, PredatorSlider? b) {
            _jelliActions[id] = d => {
                int v = d.GetInt32();
                if (b == null || !b.Enabled || v < b.Minimum || v > b.Maximum) throw new ArgumentException("Value outside the available range.");
                b.CommitValue(v);
            };
            return new(id, label, "range", b?.Value ?? 0, b?.Enabled ?? false, Min: b?.Minimum ?? 0, Max: b?.Maximum ?? 100);
        }
        var powerControls = new List<JelliControl>();
        foreach (var mode in capabilities.PowerModes)
            powerControls.Add(Button(NitroPowerProfileCoordinator.ControlId(mode.Value), mode.Label, PowerByteToBtn(mode.Value)));
        var powerRes = capabilities.Resolutions.GetValueOrDefault(HardwareFeature.Power);
        string? powerNotice = capabilities.PowerModeCount == 0
            ? capabilities.Results.GetValueOrDefault(HardwareFeature.Power)?.Evidence ?? capabilities.Explanation
            : powerRes?.Status == CapabilityStatus.RestrictedByPowerState
                ? FormatCapabilityStatusExplanation(powerRes.Status, capabilities.PowerPlanNotice, powerRes.RestrictionCode)
                : capabilities.PowerPlanNotice;
        if (powerControls.Count > 0)
        {
            powerControls.Add(Select("power.ac", "When plugged in", _cboAcProfile));
            powerControls.Add(Select("power.battery", "On battery", _cboBatteryProfile));
        }
        if (powerControls.Count > 0 || powerNotice != null)
        {
            string powerSectionTitle = capabilities.ChassisFamily == AcerChassisFamily.Nitro ? "Nitro performance" : "Performance";
            sections.Add(new("power", powerSectionTitle, powerControls.ToArray()));
        }
        var fans = new List<JelliControl>();
        if (capabilities.CanWrite(HardwareFeature.FanAuto)) fans.Add(Button("fans.auto", "Auto", _btnAutoFan));
        if (capabilities.CanWrite(HardwareFeature.FanMax)) fans.Add(Button("fans.max", "Maximum", _btnMaxFan));
        if (capabilities.CanWrite(HardwareFeature.FanManual)) fans.Add(Button("fans.custom", "Custom", _btnCustomFan));
        if (capabilities.SupportsCoolBoost && _switchCoolBoost != null)
        {
            fans.Add(Toggle("fans.coolboost", "Acer CoolBoost", _switchCoolBoost));
            if (_switchAutoCoolBoost != null)
                fans.Add(Toggle("hardware.autocoolboost", "Auto-CoolBoost on Perf / Turbo", _switchAutoCoolBoost));
        }
        if (capabilities.CanWrite(HardwareFeature.FanManual) && GetCurrentFanByte() == 3)
        {
            fans.Add(Button("fans.fixed", "Fixed speed", _btnFixedSpeed));
            if (capabilities.CanWrite(HardwareFeature.FanCurve)) fans.Add(Button("fans.curve", "Edit fan curve ↗", _btnFanCurve));
            fans.Add(Range("fans.cpu", "CPU fan", _cpuFanSlider));
            fans.Add(Range("fans.gpu", "GPU fan", _gpuFanSlider));
            if (_wmi.HasAuxFan && _auxFanSlider != null)
                fans.Add(Range("fans.aux", "Aux fan", _auxFanSlider));
        }
        if (fans.Count > 0) sections.Add(new("fans", "Cooling", fans.ToArray()));
        if (capabilities.SupportsGpuMux)
        {
            var gpu = new List<JelliControl>();
        if ((_gpuCapability & 1) != 0) gpu.Add(Button("gpu.hybrid", "Hybrid", _btnGpuOptimus));
        if ((_gpuCapability & 2) != 0) gpu.Add(Button("gpu.discrete", "Discrete", _btnGpuDiscrete));
        if ((_gpuCapability & 4) != 0) gpu.Add(Button("gpu.auto", "Automatic", _btnGpuAuto));
            if (gpu.Count > 0) sections.Add(new("gpu", "GPU · restart required", gpu.ToArray()));
        }
        var display = new List<JelliControl>();
        if (_internalDisplayGdiName != null)
        {
            if (_btn60Hz != null) display.Add(Button("display.60", "60 Hz", _btn60Hz));
            if (_maxHz > 60 && _btnMaxHz != null) display.Add(Button("display.max", $"{_maxHz} Hz", _btnMaxHz));
        }
        foreach (var monitor in _externalMonitors) {
            string id = "display.external." + monitor.GdiName;
            _jelliActions[id] = d => {
                int hz = d.GetInt32();
                if (!monitor.SupportedHz.Contains(hz)) throw new ArgumentException("Unsupported display rate.");
                ApplyExternalDisplayMode(monitor.GdiName, hz);
            };
            display.Add(new(id, monitor.FriendlyName, "select", monitor.CurrentHz, Choices: monitor.SupportedHz.Select(hz => new JelliChoice($"{hz} Hz", hz)).ToArray()));
        }
        if (capabilities.SupportsLcdOverdrive && _switchLcdOverdrive != null)
        {
            display.Add(Toggle("display.overdrive", "LCD overdrive", _switchLcdOverdrive));
        }
        sections.Add(new("display", "Displays", display.ToArray()));
        _jelliActions["battery.report"] = _ => BatteryHealthMonitor.OpenBatteryReport();
        _jelliActions["battery.health"] = _ => BatteryHealthMonitor.OpenBatteryReport();

        var batteryControls = new List<JelliControl>
        {
            new("battery.limit", "Stop charging at 80%", "toggle", capabilities.BatteryLimitEnabled, capabilities.SupportsBatteryControl)
        };

        var batInfo = BatteryHealthMonitor.CachedInfo;
        if (batInfo != null)
        {
            double healthPct = Math.Max(0.0, Math.Round(100.0 - batInfo.WearLevelPercent, 1));
            string healthLabel = $"Health: {healthPct:0.#}% ({batInfo.HealthStatus}) · {batInfo.FullChargeCapacityMWh / 1000.0:0.0} Wh / {batInfo.DesignCapacityMWh / 1000.0:0.0} Wh";
            batteryControls.Add(new("battery.health", healthLabel, "button", false, Enabled: true));
        }

        batteryControls.Add(new("battery.report", "📊 View Full Battery Report ↗", "button", false, Enabled: true));

        sections.Add(new("battery", "Battery care", batteryControls.ToArray()));
        if (!keyboardUi.Rgb)
        {
            var controls = new List<JelliControl>();
            if (keyboardUi.Power)
                controls.Add(new("keyboard.power", "Keyboard backlight", "toggle", _wmi.KeyboardControl.State.Enabled, !_keyboardBusy));
            if (keyboardUi.IdleTimeout)
                controls.Add(new("keyboard.timeout", "Turn off after 30 seconds of inactivity", "toggle", _wmi.KeyboardControl.State.IdleTimeout, !_keyboardBusy));
            sections.Add(new("keyboard", "Keyboard backlight", controls.ToArray()));
        }
        else
        {
            var rgb = new List<JelliControl> { Select("rgb.mode", "Lighting effect", _rgbDropDown) };
        if (keyboardUi.AllowsDirection(SelectedRgbMode))
        {
            rgb.Add(new("rgb.direction", "Effect direction", "select", Math.Clamp(_rgbDirection, 0, 1), true,
                Choices: [new("Left to right", 0), new("Right to left", 1)]));
        }
        _jelliActions["rgb.direction"] = d => {
            if (!KeyboardControlProjection.From(_wmi.Capabilities).AllowsDirection(SelectedRgbMode))
                throw new InvalidOperationException("Effect direction is only available for Wave and Shifting.");
            int dir = d.GetInt32();
            if (dir is < 0 or > 1) throw new ArgumentException("Invalid RGB direction.");
            if (InvokeRequired) Invoke(new Action(() => { ApplyRgbDirection(dir); _jelli?.PublishState(); }));
            else { ApplyRgbDirection(dir); _jelli?.PublishState(); }
        };
        rgb.Add(Button("rgb.all", "All zones", _btnAllZones));
        for (int i = 0; i < keyboardUi.ZoneCount; i++) rgb.Add(Button($"rgb.zone{i}", $"Zone {i + 1}", _btnZones[i]));
        _jelliActions["rgb.color"] = d => {
            if (_btnCustomColor == null || !_btnCustomColor.Enabled) throw new InvalidOperationException("This lighting effect uses firmware colors.");
            var text = d.GetString() ?? "";
            if (!System.Text.RegularExpressions.Regex.IsMatch(text, "^#[0-9a-fA-F]{6}$")) throw new ArgumentException("Invalid RGB color.");
            ApplyPresetColor(ColorTranslator.FromHtml(text));
        };
        for (int i = 0; i < _btnPresetColors.Length; i++) rgb.Add(Button($"rgb.preset{i}", PresetColorNames[i], _btnPresetColors[i]));
        Color activeRgbColor = SelectedRgbMode == 0
            ? _currentZoneColors[Math.Clamp(_selectedZone, 0, _currentZoneColors.Length - 1)]
            : (_colorPicker?.Color ?? _currentZoneColors[0]);
        rgb.Add(new("rgb.color", "Zone color", "color", ColorTranslator.ToHtml(activeRgbColor), _btnCustomColor?.Enabled ?? false));

        var profiles = RgbProfileManager.LoadProfiles();
        var currentProfile = RgbProfileManager.GetActiveProfile();
        int activeProfIdx = profiles.FindIndex(p => string.Equals(p.Name, currentProfile, StringComparison.OrdinalIgnoreCase));
        if (activeProfIdx < 0 && profiles.Count > 0) activeProfIdx = 0;

        rgb.Add(new("rgb.profile", $"Saved {keyboardUi.ZoneCount}-Zone Profile", "select", activeProfIdx, true,
            Choices: profiles.Select((p, i) => new JelliChoice(p.Name, i)).ToArray()));
        rgb.Add(new("rgb.profile.save", "Save Zones to Profile", "button", false, true));
        rgb.Add(new("rgb.profile.new", "+ New Profile", "button", false, true));
        rgb.Add(new("rgb.profile.delete", "Delete Profile", "button", false, profiles.Count > 1));

        _jelliActions["rgb.profile"] = d => {
            int idx = d.GetInt32();
            var profList = RgbProfileManager.LoadProfiles();
            if (idx >= 0 && idx < profList.Count)
            {
                if (InvokeRequired) BeginInvoke(new Action(() => { ApplyRgbProfile(profList[idx]); _jelli?.PublishState(); }));
                else { ApplyRgbProfile(profList[idx]); _jelli?.PublishState(); }
            }
        };
        _jelliActions["rgb.profile.save"] = _ => {
            var profList = RgbProfileManager.LoadProfiles();
            string activeName = RgbProfileManager.GetActiveProfile();
            var current = profList.FirstOrDefault(p => string.Equals(p.Name, activeName, StringComparison.OrdinalIgnoreCase)) ?? profList.FirstOrDefault();
            string nameToSave = current?.Name ?? "Custom Profile";
            RgbProfileManager.AddOrUpdateProfile(nameToSave, _currentZoneColors, _brightnessSlider?.Value ?? 100);
            if (InvokeRequired) BeginInvoke(new Action(LoadRgbProfilesIntoUi));
            else LoadRgbProfilesIntoUi();
        };
        _jelliActions["rgb.profile.new"] = d => {
            string name = d.GetString()?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(name))
            {
                var profList = RgbProfileManager.LoadProfiles();
                name = $"Custom {profList.Count + 1}";
            }
            RgbProfileManager.AddOrUpdateProfile(name, _currentZoneColors, _brightnessSlider?.Value ?? 100);
            RgbProfileManager.SetActiveProfile(name);
            if (InvokeRequired) BeginInvoke(new Action(LoadRgbProfilesIntoUi));
            else LoadRgbProfilesIntoUi();
        };
        _jelliActions["rgb.profile.delete"] = _ => {
            var profList = RgbProfileManager.LoadProfiles();
            if (profList.Count <= 1) return;
            string activeName = RgbProfileManager.GetActiveProfile();
            var current = profList.FirstOrDefault(p => string.Equals(p.Name, activeName, StringComparison.OrdinalIgnoreCase)) ?? profList.FirstOrDefault();
            if (current != null)
            {
                RgbProfileManager.DeleteProfile(current.Name);
                var remaining = RgbProfileManager.LoadProfiles();
                if (InvokeRequired) BeginInvoke(new Action(() => {
                    LoadRgbProfilesIntoUi();
                    if (remaining.Count > 0) ApplyRgbProfile(remaining[0]);
                    _jelli?.PublishState();
                }));
                else
                {
                    LoadRgbProfilesIntoUi();
                    if (remaining.Count > 0) ApplyRgbProfile(remaining[0]);
                    _jelli?.PublishState();
                }
            }
        };

        if (keyboardUi.Brightness) rgb.Add(Range("rgb.brightness", "Brightness", _brightnessSlider));
        if (keyboardUi.EffectSpeed) rgb.Add(Range("rgb.speed", "Effect speed", _speedSlider));
        if (keyboardUi.IdleTimeout) rgb.Add(new("keyboard.timeout", "Turn off after 30 seconds of inactivity", "toggle", _wmi.KeyboardControl.State.IdleTimeout, !_keyboardBusy));
            sections.Add(new("rgb", "Keyboard light", rgb.ToArray()));
        }

        EnsureSlowJelliStateAsync(_wmi.Capabilities);
        var chassisLogoEvidence = capabilities.Results.GetValueOrDefault(HardwareFeature.ChassisLogo);
        var chassisLogoState = capabilities.SupportsChassisLogo
            ? (_cachedChassisLogoState ?? new ChassisLogoState(false, ChassisLogoMode.Off, _chassisLogoColor.R, _chassisLogoColor.G, _chassisLogoColor.B, 100, 1))
            : null;
        if (capabilities.SupportsChassisLogo && chassisLogoState != null)
        {
            var lighting = capabilities.ChassisLighting;
            var logoControls = new List<JelliControl>();
            logoControls.Add(new("chassisLogo.enabled", "Rear logo lighting", "toggle", chassisLogoState.Enabled, !_chassisLogoBusy));

            var modes = lighting.SupportedModes.Count > 0
                ? lighting.SupportedModes
                : [ChassisLogoMode.Static, ChassisLogoMode.Breathing, ChassisLogoMode.Neon, ChassisLogoMode.Off];
            logoControls.Add(new("chassisLogo.mode", "Effect", "select", (int)chassisLogoState.Mode, !_chassisLogoBusy,
                Choices: modes.Select(m => new JelliChoice(FormatChassisLogoModeName(m), (int)m)).ToArray()));

            if (lighting.SupportsColor)
            {
                string hex = $"#{chassisLogoState.Red:X2}{chassisLogoState.Green:X2}{chassisLogoState.Blue:X2}";
                bool colorEnabled = !_chassisLogoBusy && chassisLogoState.Mode is not (ChassisLogoMode.Neon or ChassisLogoMode.Off);
                logoControls.Add(new("chassisLogo.color", "Logo color", "color", hex, colorEnabled));
            }

            if (lighting.SupportsBrightness)
                logoControls.Add(new("chassisLogo.brightness", "Brightness", "range", chassisLogoState.Brightness, !_chassisLogoBusy, Min: 0, Max: 100));

            if (lighting.SupportsSpeed)
            {
                bool speedEnabled = !_chassisLogoBusy && chassisLogoState.Mode is ChassisLogoMode.Breathing or ChassisLogoMode.Neon;
                logoControls.Add(new("chassisLogo.speed", "Effect speed", "range", Math.Clamp((int)chassisLogoState.Speed, 1, 9), speedEnabled, Min: 1, Max: 9));
            }

            sections.Add(new("chassisLogo", "Rear Logo / Chassis Lighting", logoControls.ToArray()));
        }

        if (capabilities.SupportsLightbar)
        {
            var lbControls = new List<JelliControl>();
            lbControls.Add(new("lightbar.mode", "Effect", "select", _cboLightbarMode?.SelectedIndex ?? 1, !_lightbarBusy,
                Choices: new[] { "Off", "Static", "Breathing", "Neon", "Wave", "Shift" }.Select((lbl, idx) => new JelliChoice(lbl, idx)).ToArray()));

            lbControls.Add(new("lightbar.color", "Lightbar color", "color", $"#{_lightbarColor.R:X2}{_lightbarColor.G:X2}{_lightbarColor.B:X2}", !_lightbarBusy));

            lbControls.Add(new("lightbar.brightness", "Brightness", "range", _lightbarBrightnessSlider?.Value ?? 100, !_lightbarBusy, Min: 0, Max: 100));

            lbControls.Add(new("lightbar.speed", "Effect speed", "range", Math.Clamp(_lightbarSpeedSlider?.Value ?? 1, 1, 9), !_lightbarBusy, Min: 1, Max: 9));

            sections.Add(new("lightbar", "Rear Chassis Lightbar", lbControls.ToArray()));
        }
        _jelliActions["overlay.mode"] = d => {
            string m = d.GetString() ?? "default";
            OverlayMode mode = m.ToLowerInvariant() switch { "light" => OverlayMode.Light, "full" => OverlayMode.Full, "complete" => OverlayMode.Complete, _ => OverlayMode.Default };
            SetOverlayMode(mode);
        };
        _jelliActions["overlay.scale"] = d => {
            int s = d.GetInt32();
            SaveState("OverlayScale", s);
            _overlayForm?.SetScale(s);
        };
        _jelliActions["overlay.settings"] = _ => {
            if (InvokeRequired) BeginInvoke(new Action(OpenOverlaySettings));
            else OpenOverlaySettings();
        };
        var hwControls = new List<JelliControl>
        {
            Toggle("hardware.keyLock", "Lock Windows & Menu keys", _switchWinKeyLock)
        };
        if (capabilities.SupportsBootSound && _switchBootSound != null)
            hwControls.Add(Toggle("hardware.bootsound", "Startup Animation & Sound", _switchBootSound));
        if (capabilities.SupportsUsbCharging && _switchUsbCharging != null)
        {
            hwControls.Add(Toggle("hardware.usbcharging", "Power-off USB charging", _switchUsbCharging));
            if (_cboUsbChargingCutoff != null)
                hwControls.Add(Select("hardware.usbchargingCutoff", "USB charging cutoff", _cboUsbChargingCutoff));
        }
        if (capabilities.CanWrite(HardwareFeature.StickyKey) && _switchStickyKey != null)
            hwControls.Add(Toggle("hardware.stickykey", "Sticky Key", _switchStickyKey));

        // Hardware Key Actions (Image 2)
        if (_cboTurboAction != null)
            hwControls.Add(Select("hardware.turbokey", "Turbo / Mode Key", _cboTurboAction));
        if (_cboPredatorAction != null)
            hwControls.Add(Select("hardware.predatorkey", _wmi.ChassisFamily == AcerChassisFamily.Nitro ? "Nitro 'N' Key" : "Predator Key", _cboPredatorAction));

        // System Optimization (Image 3)
        if (_switchOptimizeServices != null)
            hwControls.Add(Toggle("hardware.optimizeServices", "Optimize Acer Services (Disable OEM Bloatware)", _switchOptimizeServices));
        if (_btnAutoRepair != null)
            hwControls.Add(Button("hardware.autoRepairServices", "\uD83D\uDEE0 Auto-Repair OEM Services", _btnAutoRepair));

        sections.Add(new("hardware", "Hardware", hwControls.ToArray()));
        sections.Add(new("games", "Game Sync", [Toggle("games.enabled", "Apply profiles when games launch", _switchGameSync), Button("games.configure", "Configure game profiles ↗", _btnConfigureGames)]));
        sections.Add(new("app", "Application", [
            Toggle("app.startup", "Start with Windows", _switchStartWithWindows),
            Button("app.updates", "Check for updates", _btnCheckUpdates)
        ]));
        _jelliActions["compatibility.export"] = _ => { if (InvokeRequired) BeginInvoke(new Action(ExportCompatibility)); else ExportCompatibility(); };
        sections.Add(new("compatibility", "Device compatibility", [new("compatibility.export", "Export compatibility report to JSON", "button", false),
            new("compatibility.refresh", "Refresh device compatibility", "button", false, !_refreshingCompatibilityUi)]));
        sections.Add(new("keyboardProfile", "Keyboard compatibility", Array.Empty<JelliControl>()));
        _jelliMenuActions.Clear();
        JelliMenu[] Menu(ToolStripItemCollection items, string prefix) => items.OfType<ToolStripMenuItem>().Where(i => i.Available).Select((item, index) => {
            string id = prefix + index;
            _jelliMenuActions[id] = item;
            return new JelliMenu(id, item.Text?.Trim() ?? "", item.Enabled, item.Checked, Menu(item.DropDownItems, id + "."));
        }).ToArray();
        var (cpuMin, cpuMax, gpuMin, gpuMax) = GetJelliFanBounds(capabilities);
        return new {
            telemetry = _jelliTelemetry,
            powerMode = _lblPowerStatus?.Text ?? "",
            powerPlanNotice = capabilities.PowerPlanNotice,
            powerNotice,
            fanMode = _lblFanStatus?.Text ?? "",
            gpuMode = _activeGpuModeBtn?.Text,
            gpuNotice = _lblGpuRestartNotice?.Text,
            fps = _overlayForm?.Visible == true ? _overlayForm.CurrentFps : null,
            overlay = _overlayForm?.Visible == true,
            sections,
            menu = _trayMenu != null ? Menu(_trayMenu.Items, "menu.") : Array.Empty<JelliMenu>(),
            settings = settings with { JelliEnabled = !_jelliFallback, SyncRgb = settings.SyncRgb && keyboardUi.Rgb && ExplicitKeyboardPreference("KeyboardLightingConfigured") == true },
            monitors = Screen.AllScreens.Select(s => new { id = s.DeviceName, label = s.DeviceName + (s.Primary ? " (primary)" : "") }),
            version = Updater.CurrentText,
            revision = Updater.BuildRevision,
            device = capabilities.Identity.Model,
            identity = capabilities.Identity,
            compatibility = capabilities,
            lastOperation = _wmi.LastOperation,
            theme = ThemeManager.Current.Mode.ToString(),
            keyboard = new {
                kind = _wmi.Keyboard.Kind.ToString().ToLowerInvariant(),
                supportsRgb = keyboardUi.Rgb,
                zoneCount = keyboardUi.ZoneCount,
                effects = keyboardUi.Effects,
                fixedColor = _wmi.Keyboard.FixedColor,
                supportsBrightness = keyboardUi.Brightness,
                supportsEffectSpeed = keyboardUi.EffectSpeed,
                supportsPower = keyboardUi.Power,
                supportsIdleTimeout = keyboardUi.IdleTimeout,
                evidence = _wmi.Keyboard.Evidence,
                notice = _keyboardNotice ?? "Startup preserves your firmware lighting until you save a compatible preference.",
                state = _wmi.KeyboardControl.State,
                rgbMode = keyboardUi.Rgb ? SelectedRgbMode : -1,
                zoneColors = keyboardUi.Rgb
                    ? Enumerable.Range(0, keyboardUi.ZoneCount).Select(i => ColorTranslator.ToHtml(_currentZoneColors[i])).ToArray()
                    : Array.Empty<string>(),
                activeColor = keyboardUi.Rgb
                    ? ColorTranslator.ToHtml(SelectedRgbMode == 0
                        ? _currentZoneColors[Math.Clamp(_selectedZone, 0, _currentZoneColors.Length - 1)]
                        : (_colorPicker?.Color ?? _currentZoneColors[0]))
                    : null,
                selectedZone = keyboardUi.Rgb ? _selectedZone : -1,
                brightness = keyboardUi.Rgb ? (_brightnessSlider?.Value ?? 100) : 100,
                speed = keyboardUi.Rgb ? (_speedSlider?.Value ?? 50) : 50,
                direction = keyboardUi.Rgb ? Math.Clamp(_rgbDirection, 0, 1) : 0,
            },
            chassisLighting = new {
                supported = capabilities.SupportsChassisLogo,
                status = chassisLogoEvidence?.Status ?? CapabilityStatus.Unsupported,
                statusExplanation = FormatCapabilityStatusExplanation(
                    chassisLogoEvidence?.Status ?? CapabilityStatus.Unsupported,
                    chassisLogoEvidence?.Evidence ?? capabilities.ChassisLighting.Evidence,
                    chassisLogoEvidence?.RestrictionCode),
                kind = capabilities.ChassisLighting.Kind,
                supportedModes = capabilities.ChassisLighting.SupportedModes,
                supportsColor = capabilities.ChassisLighting.SupportsColor,
                supportsBrightness = capabilities.ChassisLighting.SupportsBrightness,
                supportsSpeed = capabilities.ChassisLighting.SupportsSpeed,
                canVerify = capabilities.ChassisLighting.CanVerify,
                evidence = capabilities.ChassisLighting.Evidence,
                state = chassisLogoState,
            },
            featureRegistry = FeatureRegistry.Project(capabilities),
            windowsDynamicLighting = capabilities.WindowsDynamicLightingEnabled,
            lightbar = new {
                supported = capabilities.SupportsLightbar,
                status = capabilities.Results.GetValueOrDefault(HardwareFeature.Lightbar)?.Status ?? CapabilityStatus.Unsupported,
                evidence = capabilities.Results.GetValueOrDefault(HardwareFeature.Lightbar)?.Evidence ?? "",
            },
            auxFan = new {
                supported = _wmi.HasAuxFan || capabilities.CanWrite(HardwareFeature.AuxFan),
                rpm = _auxFanRpm,
            },
            coolBoost = new {
                supported = capabilities.SupportsCoolBoost,
                requiresAutoFan = true,
            },
            muxPendingReboot = new {
                rebootRequired = capabilities.GpuMuxRebootRequired,
                pendingMode = capabilities.PendingGpuMode,
            },
            usbChargingCutoff = capabilities.SupportsUsbCharging ? (_cachedUsbChargingCutoff ?? 10) : (int?)null,
            stickyKey = capabilities.CanWrite(HardwareFeature.StickyKey) ? _cachedStickyKey : null,
            throttleReasons = _cachedThrottleReasons,
            doubleClickMs = SystemInformation.DoubleClickTime,
            gameSyncStatus = _lblGameSyncStatus?.Text ?? "",
            gameSync = new {
                enabled = _gameSync?.IsEnabled ?? false,
                activeExe = _gameSync?.ActiveGameExe,
                profiles = _gameSync?.Profiles ?? Array.Empty<GameProfile>(),
                rgbProfiles = RgbProfileManager.LoadProfiles().Select(p => p.Name).ToArray(),
                maxRefreshHz = _maxHz,
                cpuMin,
                cpuMax,
                gpuMin,
                gpuMax,
                fanMin = Math.Min(cpuMin, gpuMin),
                fanMax = Math.Max(cpuMax, gpuMax),
            },
            batteryNotice = GetBatteryNotice(),
        };
    }

    private static string GetBatteryNotice()
    {
        var info = BatteryHealthMonitor.CachedInfo;
        if (info == null) return string.Empty;
        string cycleText = info.CycleCount > 0 ? $" • {info.CycleCount} cycles" : "";
        double healthPct = Math.Max(0.0, Math.Round(100.0 - info.WearLevelPercent, 1));
        return $"Health: {healthPct:0.#}% ({info.HealthStatus}) • Full: {info.FullChargeCapacityMWh:N0} mWh / Design: {info.DesignCapacityMWh:N0} mWh{cycleText} • Wear: {info.WearLevelPercent:0.#}%";
    }

    internal void JelliAction(string id, JsonElement data)
    {
        if (id.StartsWith("rgb.", StringComparison.Ordinal) ||
            (_jelliMenuActions.TryGetValue(id, out var selected) && new[] { _trayRgbStatic, _trayRgbBreathe, _trayRgbNeon, _trayRgbWave, _trayRgbShift, _trayRgbZoom, _trayRgbMeteor, _trayRgbTwinkle, _trayRgbOff }.Contains(selected)))
            _jelli?.DisableSync();
        if (_jelliActions.TryGetValue(id, out var action)) action(data);
        else if (_jelliMenuActions.TryGetValue(id, out var menu) && menu.Enabled && menu.Available && menu.DropDownItems.Count == 0) menu.PerformClick();
        else throw new ArgumentException("Unknown or unavailable control.");
    }

    private bool _isSyncingJelli;
    public void SetJelliEnabled(bool enabled)
    {
        if (InvokeRequired) { BeginInvoke(new Action(() => SetJelliEnabled(enabled))); return; }
        if (_isSyncingJelli) return;
        _isSyncingJelli = true;
        try
        {
            if (enabled && Environment.GetCommandLineArgs().Contains("--legacy-ui"))
            {
                _jelliFallback = true;
                if (_switchJelliEnabled != null && _switchJelliEnabled.Checked) _switchJelliEnabled.Checked = false;
                if (_trayJelliToggle != null && _trayJelliToggle.Checked) _trayJelliToggle.Checked = false;
                return;
            }
            _jelliFallback = !enabled;
            SaveState("JelliEnabled", enabled ? 1 : 0);

            if (_switchJelliEnabled != null && _switchJelliEnabled.Checked != enabled)
                _switchJelliEnabled.Checked = enabled;

            if (_trayJelliToggle != null && _trayJelliToggle.Checked != enabled)
                _trayJelliToggle.Checked = enabled;

            if (enabled)
            {
                Hide();
                if (_jelli != null)
                {
                    _jelli.Show();
                    _jelli.SetSurface("compact");
                }
                else
                {
                    _ = StartJelliAsync();
                }
            }
            else
            {
                Interlocked.Increment(ref _jelliStartGeneration);
                UnhookJelliGameSync();
                try { _jelli?.Dispose(); } catch { }
                _jelli = null;
                _ = Task.Run(TerminateWebView2Processes);
                Opacity = 1;
                ShowApp();
            }
        }
        finally
        {
            _isSyncingJelli = false;
        }
    }

    internal void JelliFallback()
    {
        ApplyJelliFallback(showClassicWindow: true);
    }

    private void ApplyJelliFallback(bool showClassicWindow)
    {
        if (InvokeRequired) { BeginInvoke(new Action(() => ApplyJelliFallback(showClassicWindow))); return; }
        if (_isSyncingJelli) return;
        _isSyncingJelli = true;
        try
        {
            // Session-only fallback: do not overwrite persisted JelliEnabled = 0 in registry.
            Interlocked.Increment(ref _jelliStartGeneration);
            _jelliFallback = true;
            UnhookJelliGameSync();

            if (_switchJelliEnabled != null && _switchJelliEnabled.Checked)
                _switchJelliEnabled.Checked = false;

            if (_trayJelliToggle != null && _trayJelliToggle.Checked)
                _trayJelliToggle.Checked = false;

            try { _jelli?.Dispose(); } catch { }
            _jelli = null;
            _ = Task.Run(TerminateWebView2Processes);
            if (showClassicWindow)
            {
                EnsureClassicChromeAttached();
                Opacity = 1;
                ShowApp();
            }
            else
            {
                HideApp();
            }
        }
        finally
        {
            _isSyncingJelli = false;
        }
    }

    internal void ApplyJelliOverlaySettings(JelliSettings settings)
    {
        _telemetryService?.SetCpuPowerEnabled(
            _overlayForm?.Visible == true ||
            settings.Metric1 == "cpuPowerW" ||
            settings.Metric2 == "cpuPowerW");
        _overlayForm?.Configure(settings);
    }
    internal bool WriteJelliColor(Color color)
    {
        // A transient override: preserve all manual zone colors and persisted settings.
        var keyboardUi = KeyboardControlProjection.From(_wmi.Capabilities);
        if (!keyboardUi.AllowsEffect(0) || ExplicitKeyboardPreference("KeyboardLightingConfigured") != true ||
            _gameSync.ActiveGameExe != null || _isGameSyncOverriding) return false;
        _wmi.Set4ZoneColors(Enumerable.Repeat(color, keyboardUi.ZoneCount).ToArray(), 0, (byte)_brightnessSlider.Value, GetMappedSpeed());
        return true;
    }
    object IJelliBackend.State(JelliSettings settings) => JelliState(settings);
    object IJelliBackend.Telemetry() => new
    {
        telemetry = _jelliTelemetry,
        powerMode = _lblPowerStatus?.Text ?? "",
        fanMode = _lblFanStatus?.Text ?? "",
        gpuMode = _activeGpuModeBtn?.Text,
        fps = _overlayForm?.Visible == true ? _overlayForm.CurrentFps : null,
        overlay = _overlayForm?.Visible == true,
        throttleReasons = _cachedThrottleReasons,
        auxFan = new { supported = _wmi.HasAuxFan || _wmi.Capabilities.CanWrite(HardwareFeature.AuxFan), rpm = _auxFanRpm },
        batteryNotice = GetBatteryNotice(),
        gameSyncStatus = _lblGameSyncStatus?.Text ?? ""
    };
    async Task<object?> IJelliBackend.Action(string id, JsonElement data)
    {
        if (id == "compatibility.refresh")
        {
            await RefreshCompatibilityUiAsync();
            _lastSlowJelliPollTick = 0;
            EnsureSlowJelliStateAsync(_wmi.Capabilities, forceRefresh: true);
            return new { status = "unverified", message = _wmi.Capabilities.Explanation };
        }
        if (id == "battery.limit")
        {
            bool wanted = data.GetBoolean();
            var result = await ApplyBatteryLimitAsync(wanted, persistPreference: true, publishToJelli: false);
            if (!result.Accepted) throw new InvalidOperationException(result.Message);
            return result;
        }
        if (id.StartsWith("chassisLogo.", StringComparison.Ordinal))
        {
            return await HandleJelliChassisLogoActionAsync(id, data);
        }
        if (id.StartsWith("lightbar.", StringComparison.Ordinal))
        {
            return await HandleJelliLightbarActionAsync(id, data);
        }
        if (id.StartsWith("games.", StringComparison.Ordinal))
        {
            return await HandleJelliGameSyncActionAsync(id, data);
        }
        int usbCutoff = SelectedUsbChargingCutoff();
        var toggleCommand = id switch
        {
            "fans.coolboost" => (_switchCoolBoost, "CoolBoostEnabled", HardwareFeature.CoolBoost, (Func<bool, bool>)_wmi.SetCoolBoost),
            "display.overdrive" => (_switchLcdOverdrive, "LcdOverdrive", HardwareFeature.LcdOverdrive, (Func<bool, bool>)_wmi.SetLcdOverdrive),
            "hardware.bootsound" => (_switchBootSound, "BootSound", HardwareFeature.BootSound, (Func<bool, bool>)_wmi.SetBootSound),
            "hardware.usbcharging" => (_switchUsbCharging, "UsbCharging", HardwareFeature.UsbCharging, (Func<bool, bool>)(v => _wmi.SetUsbCharging(v, usbCutoff))),
            "hardware.stickykey" => (_switchStickyKey, "StickyKey", HardwareFeature.StickyKey, (Func<bool, bool>)_wmi.SetStickyKey),
            _ => ((PredatorToggle?)null, "", HardwareFeature.CoolBoost, (Func<bool, bool>)(_ => false))
        };
        if (toggleCommand.Item1 is PredatorToggle toggle)
        {
            if (!toggle.Enabled) throw new InvalidOperationException("Control is unavailable or busy.");
            _changingHardwareToggle = true;
            try { toggle.Checked = data.GetBoolean(); } finally { _changingHardwareToggle = false; }
            return await ChangeHardwareToggle(toggle, toggleCommand.Item2, toggleCommand.Item3, toggleCommand.Item4);
        }
        if (id is "keyboard.power" or "keyboard.timeout")
        {
            var result = await ChangeKeyboardAsync(id == "keyboard.power", data.GetBoolean());
            return new { status = result.Status, message = result.Message };
        }
        if (id == "keyboard.sync")
        {
            if (data.GetBoolean())
            {
                if (!_wmi.Keyboard.SupportsRgb) throw new InvalidOperationException("RGB synchronization is unavailable on this keyboard.");
                PersistKeyboardSetting("KeyboardLightingConfigured", 1);
            }
            return null;
        }
        if (id == "hardware.keyLock")
        {
            bool wanted = data.GetBoolean();
            void ApplyUiState()
            {
                _changingHardwareToggle = true;
                try
                {
                    if (_switchWinKeyLock != null) _switchWinKeyLock.Checked = wanted;
                    if (_trayWinKey != null) _trayWinKey.Checked = wanted;
                }
                finally { _changingHardwareToggle = false; }
                PredatorKeyHook.SetWinKeyLocked(wanted);
                SaveState("LockWinKey", wanted ? 1 : 0);
            }
            if (InvokeRequired) Invoke(new Action(ApplyUiState));
            else ApplyUiState();

            if (_wmi.Capabilities.SupportsWinKey)
            {
                await Task.Run(() =>
                {
                    try { _wmi.SetWinKeyLock(wanted); } catch { }
                });
            }
            _jelli?.PublishState();
            return new HardwareOperationResult("unverified", wanted ? "Windows and Menu keys locked." : "Windows and Menu keys unlocked.");
        }
        if (id == "keyboard.profile")
            throw new InvalidOperationException("Keyboard preferences cannot override verified hardware capabilities.");
        var previousOp = _wmi.LastOperation;
        JelliAction(id, data);
        if (id.StartsWith("chassisLogo.", StringComparison.Ordinal) || id.StartsWith("hardware.", StringComparison.Ordinal))
            _lastSlowJelliPollTick = 0;
        return ReferenceEquals(_wmi.LastOperation, previousOp) ? null : _wmi.LastOperation;
    }
    void IJelliBackend.Fallback() => JelliFallback();
    void IJelliBackend.SetJelliEnabled(bool enabled) => SetJelliEnabled(enabled);
    void IJelliBackend.SetOverlayVisible(bool visible) => SetOverlayVisible(visible);
    void IJelliBackend.OpenOverlaySettings()
    {
        if (InvokeRequired) BeginInvoke(new Action(OpenOverlaySettings));
        else OpenOverlaySettings();
    }
    void IJelliBackend.ConfigureOverlay(JelliSettings settings) => ApplyJelliOverlaySettings(settings);
    bool IJelliBackend.TryWriteColor(Color color) => WriteJelliColor(color);
    void IJelliBackend.RestoreColor() => RestoreJelliColor();
    void IJelliBackend.Exit() => HandleIpcCommand("EXIT");
    internal void RestoreJelliColor() => ApplyRgbModeFromDropdown(SelectedRgbMode);

    private async Task<object?> HandleJelliChassisLogoActionAsync(string id, JsonElement data)
    {
        var capabilities = _wmi.Capabilities;
        if (!capabilities.SupportsChassisLogo)
            throw new InvalidOperationException("Rear logo lighting is unavailable.");

        var cur = _cachedChassisLogoState ?? new ChassisLogoState(false, ChassisLogoMode.Off, _chassisLogoColor.R, _chassisLogoColor.G, _chassisLogoColor.B, 100, 1);
        var lighting = capabilities.ChassisLighting;
        var modes = lighting.SupportedModes.Count > 0
            ? lighting.SupportedModes
            : [ChassisLogoMode.Static, ChassisLogoMode.Breathing, ChassisLogoMode.Neon, ChassisLogoMode.Off];

        bool enabled;
        ChassisLogoMode mode;
        Color color = Color.FromArgb(cur.Red, cur.Green, cur.Blue);
        byte brightness = cur.Brightness;
        byte speed = Math.Clamp(cur.Speed, (byte)1, (byte)9);

        switch (id)
        {
            case "chassisLogo.enabled":
                enabled = data.GetBoolean();
                mode = enabled && cur.Mode == ChassisLogoMode.Off ? ChassisLogoMode.Static : (enabled ? cur.Mode : ChassisLogoMode.Off);
                brightness = enabled ? Math.Max((byte)1, cur.Brightness) : (byte)0;
                break;
            case "chassisLogo.mode":
            {
                int raw = data.GetInt32();
                if (!Enum.IsDefined(typeof(ChassisLogoMode), raw) || !modes.Contains((ChassisLogoMode)raw))
                    throw new ArgumentException("Unsupported rear logo mode.");
                mode = (ChassisLogoMode)raw;
                enabled = mode != ChassisLogoMode.Off;
                brightness = enabled ? Math.Max((byte)1, cur.Brightness) : (byte)0;
                break;
            }
            case "chassisLogo.color":
            {
                if (!lighting.SupportsColor) throw new InvalidOperationException("Logo color is unavailable.");
                var text = data.GetString() ?? "";
                if (!System.Text.RegularExpressions.Regex.IsMatch(text, "^#[0-9a-fA-F]{6}$"))
                    throw new ArgumentException("Invalid RGB color.");
                color = ColorTranslator.FromHtml(text);
                mode = cur.Mode == ChassisLogoMode.Off ? ChassisLogoMode.Static : cur.Mode;
                enabled = true;
                brightness = Math.Max((byte)1, cur.Brightness);
                break;
            }
            case "chassisLogo.brightness":
            {
                if (!lighting.SupportsBrightness) throw new InvalidOperationException("Logo brightness is unavailable.");
                int b = data.GetInt32();
                if (b < 0 || b > 100) throw new ArgumentException("Brightness outside valid range.");
                enabled = b > 0;
                mode = !enabled ? ChassisLogoMode.Off : (cur.Mode == ChassisLogoMode.Off ? ChassisLogoMode.Static : cur.Mode);
                brightness = (byte)b;
                break;
            }
            case "chassisLogo.speed":
            {
                if (!lighting.SupportsSpeed) throw new InvalidOperationException("Logo speed is unavailable.");
                int s = data.GetInt32();
                if (s < 1 || s > 9) throw new ArgumentException("Speed outside valid range.");
                enabled = cur.Mode != ChassisLogoMode.Off;
                mode = cur.Mode;
                speed = (byte)s;
                break;
            }
            default:
                throw new ArgumentException("Unknown or unavailable control.");
        }

        var result = await Task.Run(() => _wmi.SetChassisLogo(enabled, mode, color, brightness, speed));
        if (!result.Accepted)
            throw new InvalidOperationException(result.Message);

        _cachedChassisLogoState = new ChassisLogoState(enabled, mode, color.R, color.G, color.B, brightness, speed);
        _lastSlowJelliPollTick = 0;
        if (!IsDisposed) UpdateChassisLogoUi(refreshFromHardware: false);
        return result;
    }

    private async Task<object?> HandleJelliLightbarActionAsync(string id, JsonElement data)
    {
        if (!_wmi.Capabilities.SupportsLightbar)
            throw new InvalidOperationException("Rear chassis lightbar is unavailable.");

        int curMode = _cboLightbarMode?.SelectedIndex ?? 1;
        byte curBrightness = (byte)(_lightbarBrightnessSlider?.Value ?? 100);
        byte curSpeed = (byte)Math.Clamp(_lightbarSpeedSlider?.Value ?? 1, 1, 9);
        Color color = _lightbarColor;
        byte mode;
        byte brightness = curBrightness;
        byte speed = curSpeed;

        switch (id)
        {
            case "lightbar.mode":
            {
                int m = data.GetInt32();
                if (m is < 0 or > 5) throw new ArgumentException("Unsupported lightbar mode.");
                mode = (byte)m;
                break;
            }
            case "lightbar.color":
            {
                var text = data.GetString() ?? "";
                if (!System.Text.RegularExpressions.Regex.IsMatch(text, "^#[0-9a-fA-F]{6}$"))
                    throw new ArgumentException("Invalid RGB color.");
                color = ColorTranslator.FromHtml(text);
                mode = (byte)(curMode <= 0 ? 1 : curMode);
                break;
            }
            case "lightbar.brightness":
            {
                int b = data.GetInt32();
                if (b < 0 || b > 100) throw new ArgumentException("Brightness outside valid range.");
                mode = b == 0 ? (byte)0 : (byte)(curMode <= 0 ? 1 : curMode);
                brightness = (byte)b;
                break;
            }
            case "lightbar.speed":
            {
                int s = data.GetInt32();
                if (s < 1 || s > 9) throw new ArgumentException("Speed outside valid range.");
                mode = (byte)Math.Clamp(curMode, 0, 5);
                speed = (byte)s;
                break;
            }
            default:
                throw new ArgumentException("Unknown or unavailable control.");
        }

        var res = await Task.Run(() => _wmi.SetRearLightbar(mode, speed, brightness, 0, color));
        if (!res.Accepted) throw new InvalidOperationException(res.Message);

        if (!IsDisposed)
        {
            bool restoring = _restoringLighting;
            _restoringLighting = true;
            try
            {
                _lightbarColor = color;
                if (_btnLightbarColor != null) _btnLightbarColor.ColorIndicator = color;
                if (_cboLightbarMode != null && mode < _cboLightbarMode.Items.Count) _cboLightbarMode.SelectedIndex = mode;
                if (_lightbarBrightnessSlider != null) _lightbarBrightnessSlider.Value = Math.Clamp((int)brightness, _lightbarBrightnessSlider.Minimum, _lightbarBrightnessSlider.Maximum);
                if (_lblLightbarBrightness != null) _lblLightbarBrightness.Text = $"LIGHTBAR BRIGHTNESS: {brightness}%";
                if (_lightbarSpeedSlider != null) _lightbarSpeedSlider.Value = Math.Clamp((int)speed, _lightbarSpeedSlider.Minimum, _lightbarSpeedSlider.Maximum);
                if (_lblLightbarSpeed != null) _lblLightbarSpeed.Text = $"LIGHTBAR SPEED: {speed}";
                if (_lblLightbarStatus != null && !string.IsNullOrWhiteSpace(res.Message)) _lblLightbarStatus.Text = res.Message;
            }
            finally { _restoringLighting = restoring; }
        }
        return res;
    }

    private (int CpuMin, int CpuMax, int GpuMin, int GpuMax) GetJelliFanBounds(HardwareCapabilities capabilities)
    {
        bool reviewedService = capabilities.Results.GetValueOrDefault(HardwareFeature.FanManual)?.Backend == VerifiedAcerProtocol.FanBackend;
        if (reviewedService && VerifiedAcerProtocol.TryGetCpuGpuFans(capabilities.FanChannels, out var cpu, out var gpu) &&
            VerifiedAcerProtocol.TryGetCustomSliderRange(cpu, out int cpuMin, out int cpuMax) &&
            VerifiedAcerProtocol.TryGetCustomSliderRange(gpu, out int gpuMin, out int gpuMax))
        {
            return (cpuMin, cpuMax, gpuMin, gpuMax);
        }
        return (_cpuFanSlider?.Minimum ?? 10, _cpuFanSlider?.Maximum ?? 100, _gpuFanSlider?.Minimum ?? 10, _gpuFanSlider?.Maximum ?? 100);
    }

    private void EnsureJelliGameSyncHooked()
    {
        if (_jelliGameSyncHooked || _gameSync == null) return;
        _jelliGameSyncHooked = true;
        _gameSync.ProfilesChanged += OnJelliGameSyncChanged;
        _gameSync.EnabledChanged += OnJelliGameSyncEnabledChanged;
    }

    private void UnhookJelliGameSync()
    {
        if (!_jelliGameSyncHooked || _gameSync == null) return;
        _jelliGameSyncHooked = false;
        _gameSync.ProfilesChanged -= OnJelliGameSyncChanged;
        _gameSync.EnabledChanged -= OnJelliGameSyncEnabledChanged;
    }

    private void OnJelliGameSyncEnabledChanged(bool _) => OnJelliGameSyncChanged();

    private void OnJelliGameSyncChanged()
    {
        if (IsDisposed || _isClosing || _jelli == null) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => { if (!IsDisposed && !_isClosing) _jelli?.PublishState(); })); }
            catch { }
            return;
        }
        _jelli.PublishState();
    }

    private async Task<object?> HandleJelliGameSyncActionAsync(string id, JsonElement data)
    {
        switch (id)
        {
            case "games.enabled":
            {
                bool wanted = data.GetBoolean();
                void ApplyEnabled()
                {
                    if (_switchGameSync != null)
                    {
                        if (_switchGameSync.Checked != wanted)
                            _switchGameSync.Checked = wanted;
                        else
                        {
                            _gameSync.IsEnabled = wanted;
                            if (_lblGameSyncStatus != null)
                                _lblGameSyncStatus.Text = wanted
                                    ? (_gameSync.ActiveGameExe != null ? $"Active \u2014 {_gameSync.ActiveGameExe}" : "Active \u2014 Monitoring")
                                    : "Disabled";
                        }
                    }
                    else
                    {
                        _gameSync.IsEnabled = wanted;
                    }
                }
                if (InvokeRequired) Invoke(new Action(ApplyEnabled));
                else ApplyEnabled();
                _jelli?.PublishState();
                return new HardwareOperationResult("confirmed", wanted ? "Game Sync enabled." : "Game Sync disabled.");
            }
            case "games.configure":
            {
                if (_btnConfigureGames == null || !_btnConfigureGames.Enabled)
                    throw new InvalidOperationException("Game Sync configuration is unavailable.");
                BeginInvoke(new Action(() =>
                {
                    if (!IsDisposed && !_isClosing)
                        _btnConfigureGames.InvokeAction();
                }));
                return null;
            }
            case "games.processes":
                return await Task.Run(() => GameSyncController.ListRunningApps());
            case "games.browse":
            {
                if (_jelliBrowseOpen) return null;
                _jelliBrowseOpen = true;
                BeginInvoke(new Action(() =>
                {
                    try
                    {
                        using var ofd = new OpenFileDialog
                        {
                            Filter = "Executable Files (*.exe)|*.exe",
                            Title = "Select Game Executable",
                            CheckFileExists = true,
                        };
                        IWin32Window owner = _jelli?.Visible == true ? _jelli : this;
                        if (ofd.ShowDialog(owner) == DialogResult.OK)
                        {
                            string exe = Path.GetFileName(ofd.FileName);
                            string display = Path.GetFileNameWithoutExtension(ofd.FileName);
                            if (!string.IsNullOrWhiteSpace(exe) && !string.IsNullOrWhiteSpace(display))
                            {
                                bool exists = _gameSync.Profiles.Any(p =>
                                    string.Equals(p.ExecutableName, exe, StringComparison.OrdinalIgnoreCase));
                                if (!exists)
                                {
                                    _gameSync.AddProfile(new GameProfile
                                    {
                                        ExecutableName = exe,
                                        DisplayName = display,
                                        PowerMode = GameProfile.DontChangeMode,
                                        FanMode = GameProfile.DontChangeMode,
                                    });
                                }
                                _jelli?.PublishState();
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!IsDisposed) Program.Report(ex, false);
                    }
                    finally
                    {
                        _jelliBrowseOpen = false;
                    }
                }));
                return null;
            }
            case "games.save":
            {
                var profile = data.Deserialize<GameProfile>(JelliSettings.Json)
                    ?? throw new ArgumentException("Invalid game profile payload.");
                profile.ExecutableName = profile.ExecutableName?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(profile.ExecutableName) ||
                    !profile.ExecutableName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(profile.ExecutableName)) ||
                    profile.ExecutableName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    throw new ArgumentException("Choose a valid game executable.");
                }
                profile.DisplayName = string.IsNullOrWhiteSpace(profile.DisplayName)
                    ? Path.GetFileNameWithoutExtension(profile.ExecutableName)
                    : profile.DisplayName.Trim();
                profile.RgbProfileName = profile.RgbProfileName?.Trim() ?? "";

                var (cpuMin, cpuMax, gpuMin, gpuMax) = GetJelliFanBounds(_wmi.Capabilities);
                if (profile.CpuFanSpeed >= 0) profile.CpuFanSpeed = Math.Clamp(profile.CpuFanSpeed, cpuMin, cpuMax);
                if (profile.GpuFanSpeed >= 0) profile.GpuFanSpeed = Math.Clamp(profile.GpuFanSpeed, gpuMin, gpuMax);
                if (profile.RgbBrightness >= 0) profile.RgbBrightness = Math.Clamp(profile.RgbBrightness, 0, 100);
                if (profile.RgbSpeed >= 0) profile.RgbSpeed = Math.Clamp(profile.RgbSpeed, 1, 100);
                if (profile.RgbR >= 0) profile.RgbR = Math.Clamp(profile.RgbR, 0, 255);
                if (profile.RgbG >= 0) profile.RgbG = Math.Clamp(profile.RgbG, 0, 255);
                if (profile.RgbB >= 0) profile.RgbB = Math.Clamp(profile.RgbB, 0, 255);

                _gameSync.UpdateProfile(profile);
                _jelli?.PublishState();
                return new HardwareOperationResult("confirmed", $"Saved {profile.DisplayName}.");
            }
            case "games.remove":
            {
                string exeName = data.ValueKind == JsonValueKind.String
                    ? (data.GetString()?.Trim() ?? "")
                    : (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("exeName", out var prop)
                        ? prop.GetString()?.Trim() ?? ""
                        : "");
                if (string.IsNullOrWhiteSpace(exeName))
                    throw new ArgumentException("Missing executable name.");
                _gameSync.RemoveProfile(exeName);
                _jelli?.PublishState();
                return new HardwareOperationResult("confirmed", $"Removed {exeName}.");
            }
            default:
                throw new ArgumentException("Unknown or unavailable control.");
        }
    }

    private static void TerminateWebView2Processes()
    {
        try
        {
            int myPid = Environment.ProcessId;
            using var searcher = new System.Management.ManagementObjectSearcher(
                $"SELECT ProcessId FROM Win32_Process WHERE ParentProcessId = {myPid} AND Name = 'msedgewebview2.exe'");
            foreach (var obj in searcher.Get())
            {
                if (uint.TryParse(obj["ProcessId"]?.ToString(), out uint childPid))
                {
                    try
                    {
                        using var childProc = System.Diagnostics.Process.GetProcessById((int)childPid);
                        if (!childProc.HasExited) childProc.Kill();
                    }
                    catch { }
                }
            }
        }
        catch { }
    }
}

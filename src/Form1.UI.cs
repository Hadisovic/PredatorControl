// ====================================================================================================
// PREDATOR CONTROL · CLASSIC DASHBOARD UI CONSTRUCTION & RESPONSIVE DPI LAYOUT (5-TAB EDITION)
// File: src/Form1.UI.cs
// ====================================================================================================

using System.Runtime.Versioning;

namespace PredatorControlApp
{
    [SupportedOSPlatform("windows")]
    public partial class Form1
    {
        #region UI Building & Responsive Layout

        private DarkScrollPanel _buildTarget = null!;
        private PredatorButton? _btnBatteryReport;
        private PictureBox? _picTitleIcon;
        private Label? _lblCloseBtn, _lblMinBtn, _lblPredatorKeyHdr;
        private int _externalMonitorSectionHeight;
        private static readonly string[] ClassicTabNames = { "Overview", "Hardware", "Keyboard", "Games", "Settings" };

        private void EnsureClassicChromeAttached()
        {
            if (_classicChromeAttached) return;
            _classicChromeAttached = true;

            int initialW = S(540);
            ClientSize = new Size(initialW, S(480));
            FormBorderStyle = FormBorderStyle.Sizable;
            ControlBox = false;
            MinimumSize = new Size(S(460), S(320));
            MaximumSize = Size.Empty;
            StartPosition = FormStartPosition.CenterScreen;
            try
            {
                var extIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (extIcon != null)
                {
                    Icon = extIcon;
                    if (_picTitleIcon != null && _picTitleIcon.Image == null)
                        _picTitleIcon.Image = extIcon.ToBitmap();
                }
            }
            catch { }

            if (_pnlTabContainer != null) Controls.Add(_pnlTabContainer);
            if (_pnlTabBar != null) Controls.Add(_pnlTabBar);
            if (_pnlTitle != null) Controls.Add(_pnlTitle);
            _pnlTitle?.BringToFront();
            _pnlTabBar?.BringToFront();

            EnableDarkTitleBar();
            ApplyCurrentTheme();
            ApplyCapabilityUi();
            PerformCustomLayout();
            AdjustWindowHeightToActiveTab();
        }

        private void BuildUI(bool attachChrome = true)
        {
            Controls.Clear();
            _separators.Clear();
            _classicChromeAttached = attachChrome;
            var theme = ThemeManager.Current;
            BackColor = theme.FormBg;
            ForeColor = Color.White;

            int initialW = S(540);
            ClientSize = new Size(initialW, S(480));
            if (attachChrome)
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                ControlBox = false;
                Text = string.Empty;
                MinimumSize = new Size(S(460), S(320));
                MaximumSize = Size.Empty;
                StartPosition = FormStartPosition.CenterScreen;
                try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            }
            else
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                Location = new Point(-32000, -32000);
            }

            int pad = S(24);
            int gap = S(6);
            int btnH = S(34);
            int switchH = S(30);

            // 1. Title bar
            _pnlTitle = new Panel { Width = initialW, Height = S(40), Dock = DockStyle.None, BackColor = theme.TitleBarBg };
            _pnlTitle.MouseDown += TitleBar_MouseDown;

            var picIcon = new PictureBox
            {
                SizeMode = PictureBoxSizeMode.Zoom,
                Size = new Size(S(16), S(16)),
                Location = new Point(pad - S(4), S(12)),
                BackColor = Color.Transparent
            };
            _picTitleIcon = picIcon;
            if (attachChrome)
            {
                try
                {
                    var extIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                    if (extIcon != null) picIcon.Image = extIcon.ToBitmap();
                }
                catch { }
            }
            picIcon.MouseDown += TitleBar_MouseDown;
            _pnlTitle.Controls.Add(picIcon);

            _lblTitle = new Label
            {
                Text = _wmi.ChassisFamily == AcerChassisFamily.Nitro ? "Nitro Control" : "Predator Control",
                ForeColor = Color.White,
                Font = FontTitle,
                AutoSize = true,
                Location = new Point(pad + S(20), S(11)),
                BackColor = Color.Transparent
            };
            _lblTitle.MouseDown += TitleBar_MouseDown;
            _pnlTitle.Controls.Add(_lblTitle);

            var lblClose = new Label
            {
                Text = "\u25CF",
                ForeColor = Color.FromArgb(255, 95, 86),
                Font = new Font("Arial", 12f),
                AutoSize = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(_pnlTitle.Width - pad - S(4), S(9)),
                Cursor = Cursors.Hand,
                BackColor = Color.Transparent
            };
            var lblMin = new Label
            {
                Text = "\u25CF",
                ForeColor = Color.FromArgb(255, 189, 46),
                Font = new Font("Arial", 12f),
                AutoSize = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(_pnlTitle.Width - pad - S(24), S(9)),
                Cursor = Cursors.Hand,
                BackColor = Color.Transparent
            };
            _lblCloseBtn = lblClose;
            _lblMinBtn = lblMin;

            lblClose.MouseEnter += (s, e) => lblClose.ForeColor = Color.FromArgb(255, 125, 115);
            lblClose.MouseLeave += (s, e) => lblClose.ForeColor = Color.FromArgb(255, 95, 86);
            lblMin.MouseEnter += (s, e) => lblMin.ForeColor = Color.FromArgb(255, 215, 80);
            lblMin.MouseLeave += (s, e) => lblMin.ForeColor = Color.FromArgb(255, 189, 46);

            lblClose.Click += (s, e) => Close();
            lblMin.Click += (s, e) => WindowState = FormWindowState.Minimized;

            _pnlTitle.Controls.Add(lblClose);
            _pnlTitle.Controls.Add(lblMin);

            // 2. Tab Navigation Bar (matches Jelli 5-tab layout)
            _pnlTabBar = new Panel { Height = S(42), Dock = DockStyle.None, BackColor = theme.TitleBarBg };
            int contentW = initialW - pad * 2;
            int tabW = (contentW - 4 * gap) / 5;
            for (int i = 0; i < 5; i++)
            {
                int tabIdx = i;
                var tabBtn = new PredatorButton
                {
                    Text = ClassicTabNames[i],
                    Location = new Point(pad + (tabW + gap) * i, S(4)),
                    Size = new Size(tabW, S(30)),
                    IsActive = (i == 0)
                };
                tabBtn.Click += (s, e) => SwitchClassicTab(tabIdx, save: true);
                _tabBtns[i] = tabBtn;
                _pnlTabBar.Controls.Add(tabBtn);
            }
            _tabBarSeparator = new Panel
            {
                Location = new Point(pad, S(40)),
                Size = new Size(contentW, 1),
                BackColor = theme.Separator
            };
            _separators.Add(_tabBarSeparator);
            _pnlTabBar.Controls.Add(_tabBarSeparator);

            // 3. Tab Content Container (strictly isolates tab content below tab bar)
            _pnlTabContainer = new Panel
            {
                Dock = DockStyle.None,
                BackColor = theme.FormBg
            };

            for (int i = 0; i < 5; i++)
            {
                var panel = new DarkScrollPanel
                {
                    Dock = DockStyle.Fill,
                    BackColor = theme.FormBg,
                    Visible = (i == 0)
                };
                panel.SetDpiScale(_dpiScale);
                _tabPanels[i] = panel;
                _pnlTabContainer.Controls.Add(panel);
            }
            if (attachChrome)
            {
                Controls.Add(_pnlTabContainer);
                Controls.Add(_pnlTabBar);
                Controls.Add(_pnlTitle);
                _pnlTitle.BringToFront();
                _pnlTabBar.BringToFront();
            }
            _contentPanel = _tabPanels[0];

            // ========================================================================================
            // TAB 0: OVERVIEW (Telemetry, GPU MUX, Displays, Battery Care)
            // ========================================================================================
            _buildTarget = _tabPanels[0];
            int y = S(16);

            MakeSectionHeader("LIVE READINGS", pad, y);
            y += S(22);

            _lblCpuHdr = MakeLabel("CPU:", pad, y, FontBody, Color.FromArgb(120, 120, 135));
            _lblCpuHdr.AutoSize = true;
            _lblCpuTemp = MakeLabel("--\u00b0C", _lblCpuHdr.Right + S(6), y, FontBodyBold, Color.White);
            _lblCpuTemp.AutoSize = true;

            int midX = initialW / 2;
            _lblGpuHdr = MakeLabel("GPU:", midX + S(10), y, FontBody, Color.FromArgb(120, 120, 135));
            _lblGpuHdr.AutoSize = true;
            _lblGpuTemp = MakeLabel("--\u00b0C", _lblGpuHdr.Right + S(6), y, FontBodyBold, Color.White);
            _lblGpuTemp.AutoSize = true;

            y += S(24);
            _lblCpuFanHdr = MakeLabel("CPU FAN:", pad, y, FontBody, Color.FromArgb(120, 120, 135));
            _lblCpuFanHdr.AutoSize = true;
            _lblCpuRpm = MakeLabel("N/A", _lblCpuFanHdr.Right + S(6), y, FontBodyBold, Color.White);
            _lblCpuRpm.AutoSize = true;

            _lblGpuFanHdr = MakeLabel("GPU FAN:", midX + S(10), y, FontBody, Color.FromArgb(120, 120, 135));
            _lblGpuFanHdr.AutoSize = true;
            _lblGpuRpm = MakeLabel("N/A", _lblGpuFanHdr.Right + S(6), y, FontBodyBold, Color.White);
            _lblGpuRpm.AutoSize = true;

            if (_wmi.HasAuxFan)
            {
                y += S(20);
                _lblAuxFanHdr = MakeLabel("AUX FAN:", pad, y, FontBody, Color.FromArgb(120, 120, 135));
                _lblAuxFanHdr.AutoSize = true;
                _lblAuxRpm = MakeLabel("N/A", _lblAuxFanHdr.Right + S(6), y, FontBodyBold, Color.White);
                _lblAuxRpm.AutoSize = true;
            }

            y += S(24);
            _lblFanHdr = MakeLabel("Fan speed:", pad, y, FontBody, Color.FromArgb(120, 120, 135));
            _lblFanHdr.AutoSize = true;
            _lblFanStatus = MakeLabel("Auto", _lblFanHdr.Right + S(6), y, FontBodyBold, Color.White);
            _lblFanStatus.AutoSize = true;

            _lblPowerHdr = MakeLabel("Power:", midX + S(10), y, FontBody, Color.FromArgb(120, 120, 135));
            _lblPowerHdr.AutoSize = true;
            _lblPowerStatus = MakeLabel("Checking...", _lblPowerHdr.Right + S(6), y, FontBodyBold, Color.White);
            _lblPowerStatus.AutoSize = true;

            _lblCpuHdr.SizeChanged += (s, e) => RepositionTelemetryLabels();
            _lblCpuFanHdr.SizeChanged += (s, e) => RepositionTelemetryLabels();
            _lblFanHdr.SizeChanged += (s, e) => RepositionTelemetryLabels();
            _lblGpuHdr.SizeChanged += (s, e) => RepositionTelemetryLabels();
            _lblGpuFanHdr.SizeChanged += (s, e) => RepositionTelemetryLabels();
            _lblPowerHdr.SizeChanged += (s, e) => RepositionTelemetryLabels();
            if (_lblAuxFanHdr != null)
                _lblAuxFanHdr.SizeChanged += (s, e) => RepositionTelemetryLabels();
            RepositionTelemetryLabels();

            y += S(30);
            AddSeparator(y);

            // GPU WORKING MODE (MUX SWITCH)
            if (_wmi.Capabilities.SupportsGpuMux)
            {
                y += S(18);
                _lblGpuModeHdr = MakeLabel("GPU WORKING MODE (MUX SWITCH)", pad, y, FontSectionHeader, Color.FromArgb(120, 120, 135));

                y += S(24);
                int gpuBtnW = (contentW - 2 * gap) / 3;
                _btnGpuOptimus = MakeButton("Optimus", pad, y, gpuBtnW, btnH);
                _btnGpuDiscrete = MakeButton("Discrete GPU", pad + gpuBtnW + gap, y, gpuBtnW, btnH);
                _btnGpuAuto = MakeButton("Auto (Adv)", pad + (gpuBtnW + gap) * 2, y, gpuBtnW, btnH);

                _btnGpuOptimus.Click += (s, e) => ApplyGpuMode(AcerAgentClient.GPU_MODE_OPTIMUS, _btnGpuOptimus, "Optimus (Hybrid)");
                _btnGpuDiscrete.Click += (s, e) => ApplyGpuMode(AcerAgentClient.GPU_MODE_DISCRETE, _btnGpuDiscrete, "Discrete GPU Only");
                _btnGpuAuto.Click += (s, e) => ApplyGpuMode(AcerAgentClient.GPU_MODE_AUTO, _btnGpuAuto, "Auto (Advanced Optimus)");

                HighlightBtn(_btnGpuOptimus, ref _activeGpuModeBtn);
                _currentGpuMode = AcerAgentClient.GPU_MODE_OPTIMUS;

                y += btnH + S(8);
                _lblGpuRestartNotice = MakeLabel("Requires system restart to take effect in firmware", pad, y, FontBody, Color.FromArgb(120, 120, 135));

                y += S(24);
                AddSeparator(y);
            }

            // NOTEBOOK DISPLAY REFRESH RATE
            y += S(18);
            _lblDisplayHdr = MakeLabel("DISPLAYS & REFRESH RATE", pad, y, FontSectionHeader, Color.FromArgb(120, 120, 135));

            y += S(24);
            if (_maxHz <= 60)
            {
                _btn60Hz = MakeButton("60 Hz", pad, y, contentW, btnH);
                _btnMaxHz = null;
                _btn60Hz.Click += (s, e) => ApplyDisplayMode(60, _btn60Hz);
            }
            else
            {
                int dispBtnW = (contentW - gap) / 2;
                _btn60Hz = MakeButton("60 Hz", pad, y, dispBtnW, btnH);
                _btnMaxHz = MakeButton($"{_maxHz} Hz (Max)", pad + dispBtnW + gap, y, dispBtnW, btnH);

                _btn60Hz.Click += (s, e) => ApplyDisplayMode(60, _btn60Hz);
                _btnMaxHz.Click += (s, e) => ApplyDisplayMode(_maxHz, _btnMaxHz);
            }

            y += btnH + S(12);
            if (_wmi.Capabilities.SupportsLcdOverdrive)
            {
                _lblLcdOverdrive = MakeLabel("LCD Overdrive (3ms Response Boost)", pad, y, FontBody, Color.FromArgb(120, 120, 135));
                CenterV(_lblLcdOverdrive, y, switchH);

                _switchLcdOverdrive = new PredatorToggle
                {
                    Location = new Point(ClientSize.Width - pad - S(48), y),
                    Size = new Size(S(48), switchH)
                };
                _buildTarget.Controls.Add(_switchLcdOverdrive);

                _switchLcdOverdrive.CheckedChanged += async (s, e) =>
                    await ChangeHardwareToggle(_switchLcdOverdrive, "LcdOverdrive", HardwareFeature.LcdOverdrive, value => _wmi.SetLcdOverdrive(value));
                y += switchH + S(12);
            }

            _lblExternalDisplayHdr = MakeLabel("EXTERNAL DISPLAY(S)", pad, y, FontSectionHeader, Color.FromArgb(120, 120, 135));
            _pnlExternalMonitors = new Panel
            {
                Location = new Point(pad, y + S(22)),
                Width = contentW,
                Height = 0,
                BackColor = Color.Transparent
            };
            _buildTarget.Controls.Add(_pnlExternalMonitors);
            _externalMonitorSectionHeight = 0;
            RefreshExternalMonitorSection(isInitialBuild: true);
            if (_externalMonitors.Count > 0)
            {
                _externalMonitorSectionHeight = S(22) + _pnlExternalMonitors.Height + S(10);
                y += _externalMonitorSectionHeight;
            }

            AddSeparator(y);

            // BATTERY CARE
            y += S(18);
            MakeSectionHeader("BATTERY CARE", pad, y);

            y += S(24);
            _lblBatteryStatus = MakeLabel("Full Charge (100%)", pad, y, FontBody, Color.FromArgb(120, 120, 135));
            CenterV(_lblBatteryStatus, y, switchH);

            _switchBatteryLimit = new PredatorToggle
            {
                Location = new Point(ClientSize.Width - pad - S(48), y),
                Size = new Size(S(48), switchH)
            };
            _buildTarget.Controls.Add(_switchBatteryLimit);
            _switchBatteryLimit.CheckedChanged += (s, e) => ApplyBatteryLimit(_switchBatteryLimit.Checked);

            y += switchH + S(8);
            _lblBatteryHealth = MakeLabel("Battery Diagnostics: Calculating...", pad, y, FontBody, Color.FromArgb(120, 120, 135));
            _lblBatteryHealth.AutoSize = true;
            _lblBatteryHealth.MaximumSize = new Size(contentW, 0);

            UpdateBatteryHealthUI();

            y += S(24);
            _btnBatteryReport = MakeButton("\uD83D\uDCCA  View Full Battery Report", pad, y, contentW, btnH);
            _btnBatteryReport.Click += (s, e) =>
            {
                BatteryHealthMonitor.OpenBatteryReport();
                UpdateBatteryHealthUI(forceRefresh: true);
            };

            // ========================================================================================
            // TAB 1: HARDWARE (Performance, Fan Control, System Keys, Service Optimization)
            // ========================================================================================
            _buildTarget = _tabPanels[1];
            y = S(16);

            MakeSectionHeader("POWER MODE", pad, y);

            y += S(24);
            int btnW = (contentW - 4 * gap) / 5;
            _btnQuiet = MakeButton("Quiet", pad, y, btnW, btnH);
            _btnBalanced = MakeButton("Balanced", pad + (btnW + gap), y, btnW, btnH);
            _btnPerform = MakeButton("Perf", pad + (btnW + gap) * 2, y, btnW, btnH);
            _btnTurbo = MakeButton("Turbo", pad + (btnW + gap) * 3, y, btnW, btnH);
            _btnEco = MakeButton("Eco", pad + (btnW + gap) * 4, y, btnW, btnH);

            _btnQuiet.Click += (s, e) => ApplyPowerMode(0x00, _btnQuiet);
            _btnBalanced.Click += (s, e) => ApplyPowerMode(0x01, _btnBalanced);
            _btnPerform.Click += (s, e) => ApplyPowerMode(0x04, _btnPerform);
            _btnTurbo.Click += (s, e) => ApplyPowerMode(0x05, _btnTurbo);
            _btnEco.Click += (s, e) => ApplyPowerMode(UsesWindowsPowerPlans ? (byte)2 : (byte)6, _btnEco);
            LayoutPowerControls(pad, contentW, gap);
            if (_wmi.Capabilities.PowerModeCount == 0)
                MakeLabel("No verified power controls \u00b7 export a compatibility report", pad, y, FontBody, Color.Gray);

            y += btnH + S(14);
            if (_wmi.Capabilities.PowerPlanNotice is string planNotice)
            {
                _lblPowerPlanNotice = MakeLabel(planNotice, pad, y, FontBody, Color.Gray);
                _lblPowerPlanNotice.AutoSize = false;
                _lblPowerPlanNotice.Size = new Size(contentW, S(42));
                y += S(48);
            }
            int profileDropW = (contentW - gap) / 2;
            _lblAcProfileHdr = MakeLabel("ON AC POWER:", pad, y, FontSectionHeader, Color.FromArgb(120, 120, 135));
            _lblBatteryProfileHdr = MakeLabel("ON BATTERY:", pad + profileDropW + gap, y, FontSectionHeader, Color.FromArgb(120, 120, 135));

            y += S(20);
            _cboAcProfile = new PredatorDropDown { Location = new Point(pad, y), Size = new Size(profileDropW, S(30)) };
            _buildTarget.Controls.Add(_cboAcProfile);

            _cboBatteryProfile = new PredatorDropDown { Location = new Point(pad + profileDropW + gap, y), Size = new Size(profileDropW, S(30)) };
            PopulateAutoModes();
            _buildTarget.Controls.Add(_cboBatteryProfile);

            _cboAcProfile.SelectedIndexChanged += (s, e) =>
            {
                if (_loadingPreferences || _cboAcProfile.SelectedIndex < 0) return;
                SaveState("AutoPowerACValue", _acModeValues[_cboAcProfile.SelectedIndex]);
                if (_isPluggedIn == true) ApplyPowerRules(true);
            };
            _cboBatteryProfile.SelectedIndexChanged += (s, e) =>
            {
                if (_loadingPreferences || _cboBatteryProfile.SelectedIndex < 0) return;
                SaveState("AutoPowerBatteryValue", _batteryModeValues[_cboBatteryProfile.SelectedIndex]);
                if (_isPluggedIn == false) ApplyPowerRules(false);
            };

            y += S(30) + S(18);
            AddSeparator(y);

            // FAN CONTROL
            y += S(18);
            MakeSectionHeader("COOLING & FAN CONTROL", pad, y);

            y += S(24);
            int fanBtnW = (contentW - 2 * gap) / 3;
            _btnAutoFan = MakeButton("Auto", pad, y, fanBtnW, btnH);
            _btnMaxFan = MakeButton("Max", pad + (fanBtnW + gap), y, fanBtnW, btnH);
            _btnCustomFan = MakeButton("Custom", pad + (fanBtnW + gap) * 2, y, fanBtnW, btnH);

            _btnAutoFan.Click += (s, e) => ApplyFanMode(0x01, _btnAutoFan);
            _btnMaxFan.Click += (s, e) => ApplyFanMode(0x02, _btnMaxFan);
            _btnCustomFan.Click += (s, e) => ApplyFanMode(0x03, _btnCustomFan);

            y += btnH + S(12);

            int fanSliderW = _wmi.HasAuxFan ? (contentW - gap * 2) / 3 : (contentW - gap) / 2;
            int subBtnW = (contentW - gap) / 2;
            int customH = S(22) + S(28) + S(8) + btnH;
            _customFanShiftHeight = customH + S(12);

            _pnlCustomFan = new Panel
            {
                Location = new Point(pad, y),
                Size = new Size(contentW, customH),
                Visible = false,
                BackColor = ThemeManager.Current.FormBg
            };
            _buildTarget.Controls.Add(_pnlCustomFan);

            _lblCpuFanSpeedHdr = MakeLabelIn(_pnlCustomFan, "CPU FAN: 50%", 0, 0, FontSectionHeader, Color.FromArgb(120, 120, 135));
            _lblGpuFanSpeedHdr = MakeLabelIn(_pnlCustomFan, "GPU FAN: 50%", fanSliderW + gap, 0, FontSectionHeader, Color.FromArgb(120, 120, 135));

            _cpuFanSlider = new PredatorSlider
            {
                Location = new Point(0, S(22)),
                Size = new Size(fanSliderW, S(28)),
                Minimum = 10, Maximum = 100, Value = 50,
            };
            _gpuFanSlider = new PredatorSlider
            {
                Location = new Point(fanSliderW + gap, S(22)),
                Size = new Size(fanSliderW, S(28)),
                Minimum = 10, Maximum = 100, Value = 50,
            };
            _pnlCustomFan.Controls.Add(_cpuFanSlider);
            _pnlCustomFan.Controls.Add(_gpuFanSlider);

            if (_wmi.HasAuxFan)
            {
                _lblAuxFanSpeedHdr = MakeLabelIn(_pnlCustomFan, "AUX FAN: 50%", (fanSliderW + gap) * 2, 0, FontSectionHeader, Color.FromArgb(120, 120, 135));
                _auxFanSlider = new PredatorSlider
                {
                    Location = new Point((fanSliderW + gap) * 2, S(22)),
                    Size = new Size(fanSliderW, S(28)),
                    Minimum = 10, Maximum = 100, Value = 50,
                };
                _pnlCustomFan.Controls.Add(_auxFanSlider);

                _auxFanSlider.ValueChanged += (s, e) => { if (_lblAuxFanSpeedHdr != null) _lblAuxFanSpeedHdr.Text = $"AUX FAN: {_auxFanSlider.Value}%"; };
                _auxFanSlider.ValueCommitted += (s, e) =>
                {
                    int auxVal = _auxFanSlider.Value;
                    SaveState("FanSpeedAux", auxVal);
                    _ = Task.Run(() => _wmi.SetAuxFanSpeed((byte)auxVal));
                };
            }

            _cpuFanSlider.ValueChanged += (s, e) => _lblCpuFanSpeedHdr.Text = $"CPU FAN: {_cpuFanSlider.Value}%";
            _gpuFanSlider.ValueChanged += (s, e) => _lblGpuFanSpeedHdr.Text = $"GPU FAN: {_gpuFanSlider.Value}%";

            _cpuFanSlider.ValueCommitted += (s, e) =>
            {
                int cpuVal = _cpuFanSlider.Value;
                int gpuVal = _gpuFanSlider.Value;
                SaveState("FanSpeedCpu", cpuVal);
                _ = Task.Run(() =>
                {
                    if (_wmi.Capabilities.Results.GetValueOrDefault(HardwareFeature.FanManual)?.Backend == VerifiedAcerProtocol.FanBackend)
                        _wmi.SetFanSpeed((byte)cpuVal, (byte)gpuVal);
                    else _wmi.SetCpuFanSpeed((byte)cpuVal);
                });
            };
            _gpuFanSlider.ValueCommitted += (s, e) =>
            {
                int cpuVal = _cpuFanSlider.Value;
                int gpuVal = _gpuFanSlider.Value;
                SaveState("FanSpeedGpu", gpuVal);
                _ = Task.Run(() =>
                {
                    if (_wmi.Capabilities.Results.GetValueOrDefault(HardwareFeature.FanManual)?.Backend == VerifiedAcerProtocol.FanBackend)
                        _wmi.SetFanSpeed((byte)cpuVal, (byte)gpuVal);
                    else _wmi.SetGpuFanSpeed((byte)gpuVal);
                });
            };

            int subBtnY = S(22) + S(28) + S(8);
            _btnFixedSpeed = MakeButtonIn(_pnlCustomFan, "Fixed Speed", 0, subBtnY, subBtnW, btnH);
            _btnFanCurve = MakeButtonIn(_pnlCustomFan, "Curve", subBtnW + gap, subBtnY, subBtnW, btnH);

            _btnFixedSpeed.Click += (s, e) =>
            {
                _fanCurveEnabled = false;
                _lastCurveCpuSpeed = -1;
                _lastCurveGpuSpeed = -1;
                _lastCurveAuxSpeed = -1;
                HighlightBtn(_btnFixedSpeed, ref _activeCustomSubBtn);
                SaveState("FanCurveEnabled", 0);

                if (_fanCurveForm != null && !_fanCurveForm.IsDisposed)
                    _fanCurveForm.Close();

                _cpuFanSlider.Enabled = true;
                _gpuFanSlider.Enabled = true;
                int cpuVal = _cpuFanSlider.Value;
                int gpuVal = _gpuFanSlider.Value;
                int? auxVal = null;
                if (_auxFanSlider != null)
                {
                    _auxFanSlider.Enabled = true;
                    auxVal = _auxFanSlider.Value;
                }

                _ = Task.Run(() =>
                {
                    _wmi.SetFanSpeed((byte)cpuVal, (byte)gpuVal);
                    if (auxVal.HasValue) _wmi.SetAuxFanSpeed((byte)auxVal.Value);
                });
            };

            _btnFanCurve.Click += (s, e) =>
            {
                HighlightBtn(_btnFanCurve, ref _activeCustomSubBtn);
                _cpuFanSlider.Enabled = false;
                _gpuFanSlider.Enabled = false;
                if (_auxFanSlider != null) _auxFanSlider.Enabled = false;
                OpenFanCurveEditor();
            };

            BuildCoolBoostControls(ref y);

            AddSeparator(y);

            // SYSTEM & HARDWARE CONTROLS
            y += S(18);
            MakeSectionHeader("SYSTEM & HARDWARE CONTROLS", pad, y);

            y += S(24);
            _lblWinKeyLock = MakeLabel("Lock Windows & Menu Keys", pad, y, FontBody, Color.FromArgb(120, 120, 135));
            CenterV(_lblWinKeyLock, y, switchH);

            _switchWinKeyLock = new PredatorToggle
            {
                Location = new Point(ClientSize.Width - pad - S(48), y),
                Size = new Size(S(48), switchH)
            };
            _buildTarget.Controls.Add(_switchWinKeyLock);

            _switchWinKeyLock.CheckedChanged += (s, e) =>
            {
                if (_changingHardwareToggle) return;
                bool lockKeys = _switchWinKeyLock.Checked;
                if (_trayWinKey != null) _trayWinKey.Checked = lockKeys;
                PredatorKeyHook.SetWinKeyLocked(lockKeys);
                if (_loadingPreferences) return;
                SaveState("LockWinKey", lockKeys ? 1 : 0);
                if (_wmi.Capabilities.SupportsWinKey)
                {
                    Task.Run(() =>
                    {
                        try
                        {
                            _wmi.SetWinKeyLock(lockKeys);
                            if (!IsDisposed && IsHandleCreated) BeginInvoke(() => _jelli?.PublishState());
                        }
                        catch { }
                    });
                }
                else
                {
                    _jelli?.PublishState();
                }
            };

            if (_wmi.Supports(AcerFeature.BootSound))
            {
                y += switchH + S(12);
                _lblBootSound = MakeLabel("Startup Animation & Sound", pad, y, FontBody, Color.FromArgb(120, 120, 135));
                CenterV(_lblBootSound, y, switchH);

                _switchBootSound = new PredatorToggle
                {
                    Location = new Point(ClientSize.Width - pad - S(48), y),
                    Size = new Size(S(48), switchH),
                    Checked = _wmi.GetBootSound()
                };
                _buildTarget.Controls.Add(_switchBootSound);

                var tipBoot = new ToolTip();
                tipBoot.SetToolTip(_lblBootSound, "Startup Animation & Sound:\nControls the boot logo animation and sound chime on startup (POST Animation & Sound in BIOS).");
                tipBoot.SetToolTip(_switchBootSound, "Startup Animation & Sound:\nControls the boot logo animation and sound chime on startup (POST Animation & Sound in BIOS).");

                _switchBootSound.CheckedChanged += async (s, e) =>
                    await ChangeHardwareToggle(_switchBootSound, "BootSound", HardwareFeature.BootSound, value => _wmi.SetBootSound(value));
            }

            if (_wmi.Supports(AcerFeature.UsbCharging))
            {
                y += switchH + S(12);
                _lblUsbCharging = MakeLabel("Power-off USB Charging", pad, y, FontBody, Color.FromArgb(120, 120, 135));
                CenterV(_lblUsbCharging, y, switchH);

                _switchUsbCharging = new PredatorToggle
                {
                    Location = new Point(ClientSize.Width - pad - S(48), y),
                    Size = new Size(S(48), switchH),
                    Checked = _wmi.GetUsbCharging()
                };
                _buildTarget.Controls.Add(_switchUsbCharging);

                _compatibilityTip.SetToolTip(_lblUsbCharging, "Power-off USB Charging:\nKeeps the USB port with the battery/lightning icon powered when the laptop is off or sleeping to charge external devices (phone, earbuds, etc.).");
                _compatibilityTip.SetToolTip(_switchUsbCharging, "Power-off USB Charging:\nKeeps the USB port with the battery/lightning icon powered when the laptop is off or sleeping to charge external devices (phone, earbuds, etc.).");

                _switchUsbCharging.CheckedChanged += async (s, e) =>
                {
                    int cutoff = SelectedUsbChargingCutoff();
                    await ChangeHardwareToggle(_switchUsbCharging, "UsbCharging", HardwareFeature.UsbCharging, value => _wmi.SetUsbCharging(value, cutoff));
                };

                y += switchH + S(10);
                _lblUsbChargingCutoff = MakeLabel("USB Charging Battery Cutoff", pad, y, FontBody, Color.FromArgb(120, 120, 135));
                _cboUsbChargingCutoff = new PredatorDropDown
                {
                    Location = new Point(ClientSize.Width - pad - S(96), y - S(4)),
                    Size = new Size(S(96), S(28))
                };
                _cboUsbChargingCutoff.Items.AddRange(["10%", "20%", "30%"]);
                int currentCutoff = _wmi.GetUsbChargingCutoff() ?? 10;
                _cboUsbChargingCutoff.SelectedIndex = currentCutoff switch { 20 => 1, 30 => 2, _ => 0 };
                _cboUsbChargingCutoff.SelectedIndexChanged += async (_, _) =>
                {
                    if (_loadingPreferences || _changingHardwareToggle || _switchUsbCharging == null) return;
                    bool usbChecked = _switchUsbCharging.Checked;
                    int cutoff = SelectedUsbChargingCutoff();
                    await Task.Run(() => _wmi.SetUsbCharging(usbChecked, cutoff));
                    _jelli?.PublishState();
                };
                _buildTarget.Controls.Add(_cboUsbChargingCutoff);
            }

            if (_wmi.Capabilities.CanWrite(HardwareFeature.StickyKey))
            {
                y += switchH + S(12);
                _lblStickyKey = MakeLabel("Sticky Key (Keyboard Accessibility)", pad, y, FontBody, Color.FromArgb(120, 120, 135));
                CenterV(_lblStickyKey, y, switchH);

                _switchStickyKey = new PredatorToggle
                {
                    Location = new Point(ClientSize.Width - pad - S(48), y),
                    Size = new Size(S(48), switchH),
                    Checked = _wmi.GetStickyKey() ?? false
                };
                _buildTarget.Controls.Add(_switchStickyKey);
                _switchStickyKey.CheckedChanged += async (_, _) =>
                    await ChangeHardwareToggle(_switchStickyKey, "StickyKey", HardwareFeature.StickyKey, value => _wmi.SetStickyKey(value));
            }

            // Hardware Key Action Customization
            y += switchH + S(18);
            AddSeparator(y);

            y += S(18);
            MakeSectionHeader("HARDWARE KEY ACTIONS", pad, y);

            y += S(20);
            int keyDropW = (contentW - gap) / 2;
            MakeLabel("Turbo / Mode Key:", pad, y, FontBody, Color.FromArgb(140, 140, 155));
            _lblPredatorKeyHdr = MakeLabel(_wmi.ChassisFamily == AcerChassisFamily.Nitro ? "Nitro 'N' Key:" : "Predator Key:", pad + keyDropW + gap, y, FontBody, Color.FromArgb(140, 140, 155));

            y += S(20);
            _cboTurboAction = new PredatorDropDown
            {
                Location = new Point(pad, y),
                Size = new Size(keyDropW, S(30))
            };
            _cboTurboAction.Items.Add("Cycle Power Modes");
            _cboTurboAction.Items.Add("Toggle Max Fans");
            _cboTurboAction.Items.Add("Instant Turbo Mode");
            _cboTurboAction.SelectedIndex = Math.Clamp(LoadState("TurboKeyAction", 0), 0, 2);
            _cboTurboAction.SelectedIndexChanged += (s, e) => SaveState("TurboKeyAction", _cboTurboAction.SelectedIndex);
            _buildTarget.Controls.Add(_cboTurboAction);

            _cboPredatorAction = new PredatorDropDown
            {
                Location = new Point(pad + keyDropW + gap, y),
                Size = new Size(keyDropW, S(30))
            };
            _cboPredatorAction.Items.Add("Toggle Window");
            _cboPredatorAction.Items.Add("Toggle In-Game HUD");
            _cboPredatorAction.Items.Add("Toggle Max Fans");
            _cboPredatorAction.SelectedIndex = Math.Clamp(LoadState("PredatorKeyAction", 0), 0, 2);
            _cboPredatorAction.SelectedIndexChanged += (s, e) => SaveState("PredatorKeyAction", _cboPredatorAction.SelectedIndex);
            _buildTarget.Controls.Add(_cboPredatorAction);

            y += S(30) + S(18);
            AddSeparator(y);

            // SYSTEM OPTIMIZATION
            y += S(18);
            MakeSectionHeader("SYSTEM OPTIMIZATION", pad, y);

            y += S(20);
            int optSwitchH = S(30);
            _lblOptimizeServices = MakeLabel("Optimize Acer Services (Disable OEM Bloatware)", pad, y, FontBody, Color.FromArgb(120, 120, 135));
            CenterV(_lblOptimizeServices, y, optSwitchH);

            _switchOptimizeServices = new PredatorToggle
            {
                Location = new Point(ClientSize.Width - pad - S(48), y),
                Size = new Size(S(48), optSwitchH),
                Checked = IsServicesOptimizationEnabled()
            };
            _buildTarget.Controls.Add(_switchOptimizeServices);

            y += optSwitchH + S(6);
            _lblOptimizeCounter = MakeLabel(string.Empty, pad, y, FontBody, Color.FromArgb(120, 120, 135));
            UpdateOptimizeCounter();

            y += S(22);
            int repairBtnH = S(34);
            _btnAutoRepair = MakeButton("\uD83D\uDEE0  Auto-Repair OEM Services", pad, y, contentW, repairBtnH);
            _btnAutoRepair.Click += async (s, e) =>
            {
                _btnAutoRepair.Enabled = false;
                _btnAutoRepair.Text = "\u23F3  Repairing...";
                if (_lblOptimizeCounter != null)
                {
                    _lblOptimizeCounter.Text = "Scanning DriverStore and repairing OEM services...";
                    _lblOptimizeCounter.ForeColor = Color.FromArgb(255, 189, 46);
                }

                await Task.Run(() =>
                {
                    try
                    {
                        OemServiceManager.AutoRepairForChassis(_wmi.ChassisFamily, msg =>
                        {
                            try
                            {
                                if (!IsDisposed && _lblOptimizeCounter != null)
                                    BeginInvoke(() => _lblOptimizeCounter.Text = msg);
                            }
                            catch { }
                        }, forcePrompt: true);
                    }
                    catch { }
                });

                if (!IsDisposed)
                {
                    _btnAutoRepair.Enabled = true;
                    _btnAutoRepair.Text = "\uD83D\uDEE0  Auto-Repair OEM Services";
                    await RefreshCompatibilityUiAsync();
                    UpdateOptimizeCounter();
                }
            };

            _switchOptimizeServices.CheckedChanged += (s, e) =>
            {
                bool enabled = _switchOptimizeServices.Checked;
                SetServicesOptimizationEnabled(enabled);
                if (enabled) OptimizeAcerServices();
                else RestoreAcerServices();
                UpdateOptimizeCounter();
                Task.Delay(1500).ContinueWith(_ =>
                {
                    try { if (!IsDisposed) BeginInvoke(new Action(UpdateOptimizeCounter)); } catch { }
                });
            };

            // ========================================================================================
            // TAB 2: KEYBOARD (RGB Zones, Effects, Presets, Profiles, Idle Sleep)
            // ========================================================================================
            BuildKeyboardPage();

            // ========================================================================================
            // TAB 3: GAMES (Game Sync + Gaming Overlay HUD)
            // ========================================================================================
            _buildTarget = _tabPanels[3];
            y = S(16);

            MakeSectionHeader("GAME SYNC", pad, y);

            y += S(24);
            int syncSwitchH = S(30);
            _lblGameSyncStatus = MakeLabel("Disabled", pad, y, FontBody, Color.FromArgb(120, 120, 135));
            CenterV(_lblGameSyncStatus, y, syncSwitchH);

            _switchGameSync = new PredatorToggle
            {
                Location = new Point(ClientSize.Width - pad - S(48), y),
                Size = new Size(S(48), syncSwitchH)
            };
            _buildTarget.Controls.Add(_switchGameSync);

            _switchGameSync.CheckedChanged += (s, e) =>
            {
                _gameSync.IsEnabled = _switchGameSync.Checked;
                _lblGameSyncStatus.Text = _switchGameSync.Checked ? "Active \u2014 Monitoring" : "Disabled";
            };

            y += syncSwitchH + S(12);
            _btnConfigureGames = MakeButton("\uD83C\uDFAE  Configure Game Profiles", pad, y, contentW, btnH);
            _btnConfigureGames.Click += (s, e) =>
            {
                using var form = new GameSyncForm(_gameSync, _maxHz, _wmi.Capabilities);
                IWin32Window owner = _jelli?.Visible == true ? _jelli : this;
                form.ShowDialog(owner);
            };

            y += btnH + S(20);
            AddSeparator(y);

            y += S(18);
            MakeSectionHeader("GAMING OVERLAY HUD", pad, y);

            y += S(24);
            _lblOverlay = MakeLabel("Gaming Overlay HUD (Ctrl+Shift+O)", pad, y, FontBody, Color.FromArgb(120, 120, 135));
            CenterV(_lblOverlay, y, switchH);

            _switchOverlay = new PredatorToggle
            {
                Location = new Point(ClientSize.Width - pad - S(48), y),
                Size = new Size(S(48), switchH)
            };
            _buildTarget.Controls.Add(_switchOverlay);
            _switchOverlay.CheckedChanged += (s, e) => SetOverlayVisible(_switchOverlay.Checked);

            y += switchH + S(14);
            MakeLabel("HUD DISPLAY MODE:", pad, y, FontSectionHeader, Color.FromArgb(120, 120, 135));

            y += S(20);
            int modeBtnW = (contentW - gap * 3) / 4;
            _btnOverlayLight = MakeButton("Light", pad, y, modeBtnW, btnH);
            _btnOverlayDefault = MakeButton("Default", pad + modeBtnW + gap, y, modeBtnW, btnH);
            _btnOverlayFull = MakeButton("Full", pad + (modeBtnW + gap) * 2, y, modeBtnW, btnH);
            _btnOverlayComplete = MakeButton("Complete", pad + (modeBtnW + gap) * 3, y, modeBtnW, btnH);

            _btnOverlayLight.Click += (s, e) => SetOverlayMode(OverlayMode.Light);
            _btnOverlayDefault.Click += (s, e) => SetOverlayMode(OverlayMode.Default);
            _btnOverlayFull.Click += (s, e) => SetOverlayMode(OverlayMode.Full);
            _btnOverlayComplete.Click += (s, e) => SetOverlayMode(OverlayMode.Complete);

            y += btnH + S(10);
            _btnOverlaySettings = MakeButton("\u2699  Overlay Settings & Customization", pad, y, contentW, btnH);
            _btnOverlaySettings.Click += (s, e) => OpenOverlaySettings();

            UpdateOverlayUI();

            // ========================================================================================
            // TAB 4: SETTINGS (Start with Windows, Jelli Companion, Updates, Theme, Compatibility)
            // ========================================================================================
            _buildTarget = _tabPanels[4];
            y = S(16);

            MakeSectionHeader("APPLICATION", pad, y);

            y += S(20);
            _lblStartupStatus = MakeLabel("Start with Windows", pad, y, FontBody, Color.FromArgb(120, 120, 135));
            CenterV(_lblStartupStatus, y, switchH);

            // Installation is an explicit startup-toggle action, never a UI construction side effect.

            _switchStartWithWindows = new PredatorToggle
            {
                Location = new Point(ClientSize.Width - pad - S(48), y),
                Size = new Size(S(48), switchH),
                Checked = IsStartupEnabled()
            };
            _buildTarget.Controls.Add(_switchStartWithWindows);

            _switchStartWithWindows.CheckedChanged += (s, e) =>
            {
                if (_suppressStartupToggle) return;

                bool wanted = _switchStartWithWindows.Checked;
                IWin32Window owner = _jelli?.Visible == true ? _jelli : this;
                if (SetStartupEnabled(wanted) && IsStartupEnabled() == wanted)
                {
                    return;
                }

                _suppressStartupToggle = true;
                _switchStartWithWindows.Checked = !wanted;
                _suppressStartupToggle = false;

                MessageBox.Show(owner,
                    wanted
                        ? "Could not enable Start with Windows. " + StartupFailureReason
                        : "Could not remove the Predator Control startup task.",
                    "Start with Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };

            y += switchH + S(12);
            _lblJelliEnabled = MakeLabel("Jelli Companion (Desktop Creature)", pad, y, FontBody, Color.FromArgb(120, 120, 135));
            CenterV(_lblJelliEnabled, y, switchH);

            _switchJelliEnabled = new PredatorToggle
            {
                Location = new Point(ClientSize.Width - pad - S(48), y),
                Size = new Size(S(48), switchH),
                Checked = !_jelliFallback
            };
            _buildTarget.Controls.Add(_switchJelliEnabled);

            _switchJelliEnabled.CheckedChanged += (s, e) =>
            {
                if ((!_jelliFallback) != _switchJelliEnabled.Checked)
                    SetJelliEnabled(_switchJelliEnabled.Checked);
            };

            y += switchH + S(12);
            int updBtnH = S(30), updBtnW = S(170);
            var lblVersion = MakeLabel($"Version {Updater.CurrentText}", pad, y, FontBody, Color.FromArgb(120, 120, 135));
            CenterV(lblVersion, y, updBtnH);

            _btnCheckUpdates = MakeButton("\u2B07  Check for Updates", ClientSize.Width - pad - updBtnW, y, updBtnW, updBtnH);
            _btnCheckUpdates.Click += async (s, e) => await CheckForUpdatesAsync();

            y += updBtnH + S(18);
            AddSeparator(y);

            // APP THEME (Classic UI only)
            y += S(18);
            MakeSectionHeader("APP THEME", pad, y);

            y += S(20);
            int themeBtnW = (contentW - 2 * gap) / 3;
            _btnThemeTeal = MakeButton("Teal", pad, y, themeBtnW, btnH);
            _btnThemeCrimson = MakeButton("Crimson", pad + themeBtnW + gap, y, themeBtnW, btnH);
            _btnThemeOled = MakeButton("OLED Black", pad + (themeBtnW + gap) * 2, y, themeBtnW, btnH);

            _btnThemeTeal.Click += (s, e) => ThemeManager.SetTheme(ThemeMode.PredatorTeal);
            _btnThemeCrimson.Click += (s, e) => ThemeManager.SetTheme(ThemeMode.NitroCrimson);
            _btnThemeOled.Click += (s, e) => ThemeManager.SetTheme(ThemeMode.OledBlack);

            y += btnH + S(18);
            AddSeparator(y);

            // DEVICE COMPATIBILITY (Export to JSON)
            y += S(18);
            MakeSectionHeader("DEVICE COMPATIBILITY", pad, y);

            y += S(20);
            _btnExportCompatibility = MakeButton("Export compatibility report to JSON", pad, y, contentW, btnH);
            _btnExportCompatibility.Click += (s, e) => ExportCompatibility();
            y += btnH + S(10);
            _btnRefreshCompatibility = MakeButton("Refresh device compatibility", pad, y, contentW, btnH);
            _btnRefreshCompatibility.Click += async (_, _) => await RefreshCompatibilityUiAsync();

            LoadRgbProfilesIntoUi();

            int savedTab = Math.Clamp(LoadState("ClassicActiveTab", 0), 0, 4);
            SwitchClassicTab(savedTab, save: false, adjustHeight: true);
            PerformCustomLayout();
            UpdateScrollMinSize();
            AdjustWindowHeightToActiveTab();
        }

        private void BuildCoolBoostControls(ref int y, HardwareCapabilities? capabilities = null)
        {
            int pad = S(24), switchH = S(30);
            int startY = y;
            int start = _buildTarget.Controls.Count;
            var caps = capabilities ?? _wmi.Capabilities;
            if (caps.SupportsCoolBoost)
            {
                int coolH = S(30);
                _lblCoolBoost = MakeLabel("Acer CoolBoost", pad, y, FontBody, Color.FromArgb(120, 120, 135));
                CenterV(_lblCoolBoost, y, coolH);

                _switchCoolBoost = new PredatorToggle
                {
                    Location = new Point(ClientSize.Width - pad - S(48), y),
                    Size = new Size(S(48), coolH),
                    Checked = _wmi.CoolBoost
                };
                _buildTarget.Controls.Add(_switchCoolBoost);

                _switchCoolBoost.CheckedChanged += async (s, e) =>
                    await ChangeHardwareToggle(_switchCoolBoost, "CoolBoostEnabled", HardwareFeature.CoolBoost, value => _wmi.SetCoolBoost(value));
                y += coolH + S(12);
            }

            if (caps.SupportsCoolBoost)
            {
                _lblAutoCoolBoost = MakeLabel("Auto-CoolBoost on Performance / Turbo", pad, y, FontBody, Color.FromArgb(120, 120, 135));
                CenterV(_lblAutoCoolBoost, y, switchH);

                _switchAutoCoolBoost = new PredatorToggle
                {
                    Location = new Point(ClientSize.Width - pad - S(48), y),
                    Size = new Size(S(48), switchH),
                    Checked = LoadState("AutoCoolBoost", 0) == 1
                };
                _buildTarget.Controls.Add(_switchAutoCoolBoost);

                _switchAutoCoolBoost.CheckedChanged += (s, e) =>
                {
                    SaveState("AutoCoolBoost", _switchAutoCoolBoost.Checked ? 1 : 0);
                };
                y += switchH + S(6);

                _lblCoolBoostNotice = MakeLabel("CoolBoost requires Fan Mode = Auto.", pad, y, FontBody, Color.FromArgb(130, 135, 150));
                y += S(22);
            }

            _coolBoostSectionHeight = y - startY;
            _coolBoostRows = _buildTarget.Controls.Cast<Control>().Skip(start).ToArray();
        }

        private void BuildKeyboardPage(HardwareCapabilities? capabilities = null)
        {
            _buildTarget = _tabPanels[2];
            int pad = S(24), gap = S(6), btnH = S(34), switchH = S(30);
            int contentW = ClientSize.Width - pad * 2;
            int y = S(16);
            var caps = capabilities ?? _wmi.Capabilities;
            var keyboardUi = KeyboardControlProjection.From(caps);
            _keyboardUiSignature = KeyboardUiSignature(keyboardUi, caps);

            if (caps.WindowsDynamicLightingEnabled)
            {
                _lblDynamicLightingWarning = MakeLabel(
                    "Windows Dynamic Lighting is enabled and may override app RGB effects.",
                    pad, y, FontBody, Color.FromArgb(255, 190, 60));
                _lblDynamicLightingWarning.AutoSize = false;
                _lblDynamicLightingWarning.Size = new Size(contentW, S(24));
                y += S(26);
            }

            if (!keyboardUi.Rgb)
            {
                MakeSectionHeader("KEYBOARD BACKLIGHT", pad, y);
                y += S(24);
                MakeLabel(keyboardUi.Power ? "On/off keyboard backlight" : "Keyboard type unverified", pad, y, FontBody, Color.FromArgb(140, 140, 155));
                y += S(28);
                _lblKeyboardPower = MakeLabel("Keyboard backlight (unverified)", pad, y, FontBody, Color.FromArgb(180, 190, 200));
                _switchKeyboardPower = new PredatorToggle
                {
                    Location = new Point(ClientSize.Width - pad - S(48), y),
                    Size = new Size(S(48), switchH), Enabled = keyboardUi.Power, Visible = keyboardUi.Power
                };
                _buildTarget.Controls.Add(_switchKeyboardPower);
                _switchKeyboardPower.CheckedChanged += async (_, _) =>
                {
                    if (_restoringLighting || _updatingKeyboard) return;
                    await ChangeKeyboardFromClassicAsync(true, _switchKeyboardPower.Checked);
                };
                _lblKeyboardPower.Visible = keyboardUi.Power;
                if (keyboardUi.FixedColor is string fixedColor && keyboardUi.Power)
                {
                    var indicator = MakeLabel("●", ClientSize.Width - pad - S(20), y - S(26), FontBodyBold, ColorTranslator.FromHtml(fixedColor));
                    indicator.AccessibleName = "Fixed keyboard backlight color";
                }
                y += S(28);
                if (_brightnessSlider?.Parent == null) _brightnessSlider?.Dispose();
                _brightnessSlider = new PredatorSlider { Minimum = 0, Maximum = 100, Value = 100 };

                _lblKeyboardEvidence = MakeLabel(keyboardUi.Explanation, pad, y, FontBody, Color.Gray);
                _lblKeyboardEvidence.AutoSize = false;
                _lblKeyboardEvidence.Size = new Size(contentW, S(44));
                y += S(44);
                if (_rgbDropDown?.Parent == null) _rgbDropDown?.Dispose();
                _rgbDropDown = new PredatorDropDown();
                foreach (var name in RgbModeNames) _rgbDropDown.Items.Add(name);
                SelectRgbMode(0);
                if (_cboRgbDirection?.Parent == null) _cboRgbDirection?.Dispose();
                _cboRgbDirection = null;
                _lblDirectionHdr = null;
                if (_cboRgbProfiles?.Parent == null) _cboRgbProfiles?.Dispose();
                _cboRgbProfiles = new PredatorDropDown();
                if (_speedSlider?.Parent == null) _speedSlider?.Dispose();
                _speedSlider = new PredatorSlider { Minimum = 1, Maximum = 100, Value = 50 };
            }
            else
            {
                MakeSectionHeader("KEYBOARD RGB LIGHTING", pad, y);

                y += S(24);
                int dropH = S(34);
                _rgbDropDown = new PredatorDropDown { Location = new Point(pad, y), Size = new Size(contentW, dropH) };
                _rgbModeValues = keyboardUi.Effects.ToArray();
                foreach (int effect in _rgbModeValues) _rgbDropDown.Items.Add(RgbModeNames[effect]);
                _rgbDropDown.SelectedIndex = _rgbModeValues.Length > 0 ? 0 : -1;
                _buildTarget.Controls.Add(_rgbDropDown);

                y += dropH + S(16);
                MakeLabel($"KEYBOARD {keyboardUi.ZoneCount}-ZONE CONFIG:", pad, y, FontSectionHeader, Color.FromArgb(120, 120, 135));

                y += S(20);
                int zoneBtnW = (contentW - keyboardUi.ZoneCount * gap) / Math.Max(1, keyboardUi.ZoneCount + 1);
                _btnAllZones = MakeButton("All Zones", pad, y, zoneBtnW, S(30));
                _btnAllZones.IsActive = true;
                _btnAllZones.ColorIndicator = _currentZoneColors[0];
                _btnAllZones.Click += (s, e) => SelectZone(-1);

                string[] zoneLabels = { "Zone 1", "Zone 2", "Zone 3", "Zone 4" };
                for (int z = 0; z < 4; z++)
                {
                    int zIdx = z;
                    _btnZones[z] = MakeButton(zoneLabels[z], pad + (zoneBtnW + gap) * (z + 1), y, zoneBtnW, S(30));
                    _btnZones[z].ColorIndicator = _currentZoneColors[z];
                    _btnZones[z].Visible = z < keyboardUi.ZoneCount;
                    _btnZones[z].Click += (s, e) => SelectZone(zIdx);
                }

                y += S(30) + S(16);
                MakeLabel("QUICK COLOR PRESETS:", pad, y, FontSectionHeader, Color.FromArgb(120, 120, 135));

                y += S(20);
                int preW = (contentW - 5 * gap) / 6;
                for (int p = 0; p < 6; p++)
                {
                    int pIdx = p;
                    _btnPresetColors[p] = MakeButton(PresetColorNames[p], pad + (preW + gap) * p, y, preW, S(28));
                    _btnPresetColors[p].ColorIndicator = PresetColors[p];
                    _btnPresetColors[p].Click += (s, e) => ApplyPresetColor(PresetColors[pIdx]);
                }

                y += S(28) + S(12);
                _btnCustomColor = MakeButton("\uD83C\uDFA8  Custom Color...", pad, y, contentW, btnH);
                _btnCustomColor.Click += (s, e) =>
                {
                    if (_selectedZone >= 0 && _selectedZone < 4)
                        _colorPicker.Color = _currentZoneColors[_selectedZone];
                    else
                        _colorPicker.Color = _currentZoneColors[0];

                    if (_colorPicker.ShowDialog() == DialogResult.OK)
                    {
                        ApplyPresetColor(_colorPicker.Color);
                    }
                };

                y += btnH + S(16);
                MakeLabel("SAVED RGB PROFILES:", pad, y, FontSectionHeader, Color.FromArgb(120, 120, 135));

                y += S(20);
                int profBtnW = S(68);
                int profDropW = contentW - (profBtnW * 3 + gap * 3);
                _cboRgbProfiles = new PredatorDropDown { Location = new Point(pad, y), Size = new Size(profDropW, S(30)) };
                _cboRgbProfiles.SelectedIndexChanged += (s, e) =>
                {
                    if (_isApplyingRgbProfile) return;
                    int idx = _cboRgbProfiles.SelectedIndex;
                    var profiles = RgbProfileManager.LoadProfiles();
                    if (idx >= 0 && idx < profiles.Count)
                    {
                        ApplyRgbProfile(profiles[idx]);
                    }
                };
                _buildTarget.Controls.Add(_cboRgbProfiles);

                _btnSaveRgbProfile = MakeButton("Save", pad + profDropW + gap, y, profBtnW, S(30));
                _btnSaveRgbProfile.Click += (s, e) => SaveCurrentRgbProfile();

                _btnNewRgbProfile = MakeButton("+ New", pad + profDropW + gap + profBtnW + gap, y, profBtnW, S(30));
                _btnNewRgbProfile.Click += (s, e) => CreateNewRgbProfile();

                _btnDeleteRgbProfile = MakeButton("Delete", pad + profDropW + gap + (profBtnW + gap) * 2, y, profBtnW, S(30));
                _btnDeleteRgbProfile.Click += (s, e) => DeleteCurrentRgbProfile();

                y += S(30) + S(16);
                _lblBrightHdr = MakeLabel("BRIGHTNESS: 100%", pad, y, FontSectionHeader, Color.FromArgb(120, 120, 135));
                _lblSpeedHdr = MakeLabel("EFFECT SPEED: 50%", ClientSize.Width / 2 + S(10), y, FontSectionHeader, Color.FromArgb(120, 120, 135));

                y += S(24);
                int sliderW = (contentW - gap * 4) / 2;
                _brightnessSlider = new PredatorSlider { Location = new Point(pad, y), Size = new Size(sliderW, S(28)), Minimum = 0, Maximum = 100, Value = 100 };
                _buildTarget.Controls.Add(_brightnessSlider);

                _speedSlider = new PredatorSlider { Location = new Point(ClientSize.Width / 2 + S(10), y), Size = new Size(sliderW, S(28)), Minimum = 1, Maximum = 100, Value = 50 };
                _buildTarget.Controls.Add(_speedSlider);
                _brightnessSlider.Visible = _lblBrightHdr.Visible = keyboardUi.Brightness;
                _speedSlider.Visible = _lblSpeedHdr.Visible = keyboardUi.EffectSpeed;

                _brightnessSlider.ValueChanged += (s, e) =>
                {
                    if (_restoringLighting || !KeyboardControlProjection.From(_wmi.Capabilities).Brightness) return;
                    int brightVal = _brightnessSlider.Value;
                    _lblBrightHdr.Text = $"BRIGHTNESS: {brightVal}%";
                    DebounceHelper.Debounce("RgbBrightnessLive", () =>
                    {
                        _wmi.SetBrightness((byte)brightVal);
                    }, 40);
                };
                _brightnessSlider.ValueCommitted += (s, e) =>
                {
                    if (_restoringLighting || !KeyboardControlProjection.From(_wmi.Capabilities).Brightness) return;
                    int brightVal = _brightnessSlider.Value;
                    SaveState("Brightness", brightVal);
                    DebounceHelper.Debounce("RgbBrightnessLive", () =>
                    {
                        _wmi.SetBrightness((byte)brightVal);
                    }, 0);
                };

                _speedSlider.ValueChanged += (s, e) =>
                {
                    if (_restoringLighting || !KeyboardControlProjection.From(_wmi.Capabilities).EffectSpeed) return;
                    int speedVal = _speedSlider.Value;
                    byte mappedSpeed = GetMappedSpeed();
                    _lblSpeedHdr.Text = $"EFFECT SPEED: {speedVal}%";
                    DebounceHelper.Debounce("RgbSpeedLive", () =>
                    {
                        _wmi.SetSpeed(mappedSpeed);
                    }, 40);
                };
                _speedSlider.ValueCommitted += (s, e) =>
                {
                    if (_restoringLighting || !KeyboardControlProjection.From(_wmi.Capabilities).EffectSpeed) return;
                    int speedVal = _speedSlider.Value;
                    byte mappedSpeed = GetMappedSpeed();
                    SaveState("RGB_Speed", speedVal);
                    DebounceHelper.Debounce("RgbSpeedLive", () =>
                    {
                        _wmi.SetSpeed(mappedSpeed);
                    }, 0);
                };

                _rgbDropDown.SelectedIndexChanged += (s, e) =>
                {
                    if (_isGameSyncOverriding || _restoringLighting) return;
                    int mode = SelectedRgbMode;
                    ApplyRgbModeFromDropdown(mode);
                };

                if (keyboardUi.SupportsDirection)
                {
                    y += S(28) + S(16);
                    _lblDirectionHdr = MakeLabel("EFFECT DIRECTION:", pad, y, FontSectionHeader, Color.FromArgb(120, 120, 135));
                    y += S(20);
                    _cboRgbDirection = new PredatorDropDown { Location = new Point(pad, y), Size = new Size(contentW, dropH) };
                    _cboRgbDirection.Items.Add("Left to right");
                    _cboRgbDirection.Items.Add("Right to left");
                    _cboRgbDirection.SelectedIndex = Math.Clamp(_rgbDirection, 0, 1);
                    _cboRgbDirection.SelectedIndexChanged += (s, e) =>
                    {
                        if (_isGameSyncOverriding || _restoringLighting) return;
                        ApplyRgbDirection(_cboRgbDirection.SelectedIndex);
                    };
                    _buildTarget.Controls.Add(_cboRgbDirection);
                    y += dropH - S(28);
                }
                else
                {
                    if (_cboRgbDirection?.Parent == null) _cboRgbDirection?.Dispose();
                    _cboRgbDirection = null;
                    _lblDirectionHdr = null;
                }

                UpdateRgbControlsState(SelectedRgbMode);
            }

            if (keyboardUi.IdleTimeout)
            {
                y += S(28) + S(16);
                AddSeparator(y);

                y += S(14);
                _lblBacklight30s = MakeLabel("Backlight 30-Sec Idle Sleep", pad, y, FontBody, Color.FromArgb(120, 120, 135));
                CenterV(_lblBacklight30s, y, switchH);

                _switchBacklight30s = new PredatorToggle
                {
                    Location = new Point(ClientSize.Width - pad - S(48), y),
                    Size = new Size(S(48), switchH)
                };
                _buildTarget.Controls.Add(_switchBacklight30s);

                _switchBacklight30s.Visible = _lblBacklight30s.Visible = keyboardUi.IdleTimeout;
                _switchBacklight30s.Enabled = keyboardUi.IdleTimeout;
                _switchBacklight30s.CheckedChanged += async (_, _) =>
                {
                    if (_restoringLighting || _updatingKeyboard) return;
                    await ChangeKeyboardFromClassicAsync(false, _switchBacklight30s.Checked);
                };
            }

            y += keyboardUi.IdleTimeout ? switchH + S(12) : (keyboardUi.Rgb ? S(28) + S(12) : S(8));
            BuildChassisLogoSection(caps, pad, contentW, ref y, btnH, switchH, gap);
            BuildLightbarSection(caps, pad, contentW, ref y, btnH, gap);
        }

        private int SelectedUsbChargingCutoff() => _cboUsbChargingCutoff?.SelectedIndex switch
        {
            1 => 20,
            2 => 30,
            _ => 10
        };

        private void BuildLightbarSection(HardwareCapabilities caps, int pad, int contentW, ref int y, int btnH, int gap)
        {
            if (!caps.SupportsLightbar)
            {
                var lbEvidence = caps.Results.GetValueOrDefault(HardwareFeature.Lightbar);
                if (lbEvidence != null && lbEvidence.Status != CapabilityStatus.Unsupported)
                {
                    AddSeparator(y);
                    y += S(14);
                    MakeSectionHeader("REAR CHASSIS LIGHTBAR", pad, y);
                    y += S(24);
                    _lblLightbarStatus = MakeLabel(
                        FormatCapabilityStatusExplanation(lbEvidence.Status, lbEvidence.Evidence, lbEvidence.RestrictionCode),
                        pad, y, FontBody, Color.Gray);
                    _lblLightbarStatus.AutoSize = false;
                    _lblLightbarStatus.Size = new Size(contentW, S(36));
                    y += S(40);
                }
                return;
            }

            AddSeparator(y);
            y += S(14);
            MakeSectionHeader("REAR CHASSIS LIGHTBAR", pad, y);
            y += S(24);

            _lblLightbarMode = MakeLabel("EFFECT", pad, y, FontSectionHeader, Color.FromArgb(120, 120, 135));
            y += S(18);
            int dropH = S(32);
            _cboLightbarMode = new PredatorDropDown { Location = new Point(pad, y), Size = new Size(contentW, dropH) };
            _cboLightbarMode.Items.AddRange(["Off", "Static", "Breathing", "Neon", "Wave", "Shift"]);
            _cboLightbarMode.SelectedIndex = 1;
            _buildTarget.Controls.Add(_cboLightbarMode);
            _cboLightbarMode.SelectedIndexChanged += async (_, _) =>
            {
                if (_restoringLighting) return;
                byte mode = (byte)Math.Max(0, _cboLightbarMode.SelectedIndex);
                byte speed = (byte)(_lightbarSpeedSlider?.Value ?? 1);
                byte brightness = (byte)(_lightbarBrightnessSlider?.Value ?? 100);
                await ApplyRearLightbarFromClassicAsync(mode, speed, brightness, _lightbarColor);
            };
            y += dropH + S(12);

            _btnLightbarColor = MakeButton("Lightbar Color...", pad, y, contentW, btnH);
            _btnLightbarColor.ColorIndicator = _lightbarColor;
            _btnLightbarColor.Click += async (_, _) =>
            {
                if (_restoringLighting) return;
                _colorPicker.Color = _lightbarColor;
                if (_colorPicker.ShowDialog() == DialogResult.OK)
                {
                    _lightbarColor = _colorPicker.Color;
                    _btnLightbarColor.ColorIndicator = _lightbarColor;
                    byte mode = (byte)Math.Max(1, _cboLightbarMode?.SelectedIndex ?? 1);
                    byte speed = (byte)(_lightbarSpeedSlider?.Value ?? 1);
                    byte brightness = (byte)(_lightbarBrightnessSlider?.Value ?? 100);
                    await ApplyRearLightbarFromClassicAsync(mode, speed, brightness, _lightbarColor);
                }
            };
            y += btnH + S(12);

            int sliderW = (contentW - gap * 4) / 2;
            _lblLightbarBrightness = MakeLabel("LIGHTBAR BRIGHTNESS: 100%", pad, y, FontSectionHeader, Color.FromArgb(120, 120, 135));
            _lightbarBrightnessSlider = new PredatorSlider { Location = new Point(pad, y + S(22)), Size = new Size(sliderW, S(28)), Minimum = 0, Maximum = 100, Value = 100 };
            _buildTarget.Controls.Add(_lightbarBrightnessSlider);
            _lightbarBrightnessSlider.ValueChanged += (_, _) =>
            {
                if (_lblLightbarBrightness != null)
                    _lblLightbarBrightness.Text = $"LIGHTBAR BRIGHTNESS: {_lightbarBrightnessSlider.Value}%";
            };
            _lightbarBrightnessSlider.ValueCommitted += async (_, _) =>
            {
                if (_restoringLighting) return;
                byte mode = (byte)Math.Max(1, _cboLightbarMode?.SelectedIndex ?? 1);
                byte speed = (byte)(_lightbarSpeedSlider?.Value ?? 1);
                await ApplyRearLightbarFromClassicAsync(mode, speed, (byte)_lightbarBrightnessSlider.Value, _lightbarColor);
            };

            _lblLightbarSpeed = MakeLabel("LIGHTBAR SPEED: 1", ClientSize.Width / 2 + S(10), y, FontSectionHeader, Color.FromArgb(120, 120, 135));
            _lightbarSpeedSlider = new PredatorSlider { Location = new Point(ClientSize.Width / 2 + S(10), y + S(22)), Size = new Size(sliderW, S(28)), Minimum = 1, Maximum = 9, Value = 1 };
            _buildTarget.Controls.Add(_lightbarSpeedSlider);
            _lightbarSpeedSlider.ValueChanged += (_, _) =>
            {
                if (_lblLightbarSpeed != null)
                    _lblLightbarSpeed.Text = $"LIGHTBAR SPEED: {_lightbarSpeedSlider.Value}";
            };
            _lightbarSpeedSlider.ValueCommitted += async (_, _) =>
            {
                if (_restoringLighting) return;
                byte mode = (byte)Math.Max(1, _cboLightbarMode?.SelectedIndex ?? 1);
                byte brightness = (byte)(_lightbarBrightnessSlider?.Value ?? 100);
                await ApplyRearLightbarFromClassicAsync(mode, (byte)_lightbarSpeedSlider.Value, brightness, _lightbarColor);
            };
            y += S(54);

            _lblLightbarStatus = MakeLabel(caps.Results.GetValueOrDefault(HardwareFeature.Lightbar)?.Evidence ?? "EC Rear Lightbar ready.", pad, y, FontBody, Color.Gray);
            _lblLightbarStatus.AutoSize = false;
            _lblLightbarStatus.Size = new Size(contentW, S(36));
            y += S(40);
        }

        private void BuildChassisLogoSection(HardwareCapabilities caps, int pad, int contentW, ref int y, int btnH, int switchH, int gap)
        {
            AddSeparator(y);
            y += S(14);
            MakeSectionHeader("REAR LOGO / CHASSIS LIGHTING", pad, y);
            y += S(24);

            if (!caps.SupportsChassisLogo)
            {
                var logoEvidence = caps.Results.GetValueOrDefault(HardwareFeature.ChassisLogo);
                string explanation = FormatCapabilityStatusExplanation(
                    logoEvidence?.Status ?? CapabilityStatus.Unsupported,
                    logoEvidence?.Evidence ?? caps.ChassisLighting.Evidence,
                    logoEvidence?.RestrictionCode);
                _lblChassisLogoStatus = MakeLabel(explanation, pad, y, FontBody, Color.Gray);
                _lblChassisLogoStatus.AutoSize = false;
                _lblChassisLogoStatus.Size = new Size(contentW, S(40));
                y += S(44);
                return;
            }

            var lighting = caps.ChassisLighting;
            _lblChassisLogoToggle = MakeLabel("Rear Logo Lighting", pad, y, FontBody, Color.FromArgb(200, 210, 220));
            CenterV(_lblChassisLogoToggle, y, switchH);
            _switchChassisLogo = new PredatorToggle
            {
                Location = new Point(ClientSize.Width - pad - S(48), y),
                Size = new Size(S(48), switchH)
            };
            _buildTarget.Controls.Add(_switchChassisLogo);
            _switchChassisLogo.CheckedChanged += async (_, _) =>
            {
                if (_restoringLighting || _updatingChassisLogo) return;
                var mode = SelectedChassisLogoMode == ChassisLogoMode.Off && _switchChassisLogo.Checked
                    ? ChassisLogoMode.Static
                    : SelectedChassisLogoMode;
                byte brightness = (byte)(_chassisLogoBrightnessSlider?.Value ?? 100);
                byte speed = (byte)(_chassisLogoSpeedSlider?.Value ?? 1);
                await ApplyChassisLogoFromClassicAsync(_switchChassisLogo.Checked, mode, _chassisLogoColor, brightness, speed);
            };
            y += switchH + S(10);

            _lblChassisLogoMode = MakeLabel("EFFECT", pad, y, FontSectionHeader, Color.FromArgb(120, 120, 135));
            y += S(18);
            int dropH = S(32);
            _chassisLogoModeValues = lighting.SupportedModes.Count > 0
                ? lighting.SupportedModes.ToArray()
                : [ChassisLogoMode.Static, ChassisLogoMode.Breathing, ChassisLogoMode.Neon, ChassisLogoMode.Off];
            _cboChassisLogoMode = new PredatorDropDown { Location = new Point(pad, y), Size = new Size(contentW, dropH) };
            foreach (var m in _chassisLogoModeValues) _cboChassisLogoMode.Items.Add(FormatChassisLogoModeName(m));
            _cboChassisLogoMode.SelectedIndex = 0;
            _buildTarget.Controls.Add(_cboChassisLogoMode);
            _cboChassisLogoMode.SelectedIndexChanged += async (_, _) =>
            {
                if (_restoringLighting || _updatingChassisLogo) return;
                var mode = SelectedChassisLogoMode;
                bool enabled = mode != ChassisLogoMode.Off;
                byte brightness = (byte)(_chassisLogoBrightnessSlider?.Value ?? 100);
                byte speed = (byte)(_chassisLogoSpeedSlider?.Value ?? 1);
                await ApplyChassisLogoFromClassicAsync(enabled, mode, _chassisLogoColor, brightness, speed);
            };
            y += dropH + S(12);

            if (lighting.SupportsColor)
            {
                _btnChassisLogoColor = MakeButton("Rear Logo Color...", pad, y, contentW, btnH);
                _btnChassisLogoColor.ColorIndicator = _chassisLogoColor;
                _btnChassisLogoColor.Click += async (_, _) =>
                {
                    if (_restoringLighting || _updatingChassisLogo) return;
                    _colorPicker.Color = _chassisLogoColor;
                    if (_colorPicker.ShowDialog() == DialogResult.OK)
                    {
                        _chassisLogoColor = _colorPicker.Color;
                        var mode = SelectedChassisLogoMode == ChassisLogoMode.Off ? ChassisLogoMode.Static : SelectedChassisLogoMode;
                        byte brightness = (byte)(_chassisLogoBrightnessSlider?.Value ?? 100);
                        byte speed = (byte)(_chassisLogoSpeedSlider?.Value ?? 1);
                        await ApplyChassisLogoFromClassicAsync(true, mode, _chassisLogoColor, brightness, speed);
                    }
                };
                y += btnH + S(12);
            }

            if (lighting.SupportsBrightness || lighting.SupportsSpeed)
            {
                int sliderW = (contentW - gap * 4) / 2;
                if (lighting.SupportsBrightness)
                {
                    _lblChassisLogoBrightness = MakeLabel("LOGO BRIGHTNESS: 100%", pad, y, FontSectionHeader, Color.FromArgb(120, 120, 135));
                    _chassisLogoBrightnessSlider = new PredatorSlider { Location = new Point(pad, y + S(22)), Size = new Size(sliderW, S(28)), Minimum = 0, Maximum = 100, Value = 100 };
                    _buildTarget.Controls.Add(_chassisLogoBrightnessSlider);
                    _chassisLogoBrightnessSlider.ValueChanged += (_, _) =>
                    {
                        if (_lblChassisLogoBrightness != null)
                            _lblChassisLogoBrightness.Text = $"LOGO BRIGHTNESS: {_chassisLogoBrightnessSlider.Value}%";
                    };
                    _chassisLogoBrightnessSlider.ValueCommitted += async (_, _) =>
                    {
                        if (_restoringLighting || _updatingChassisLogo) return;
                        byte brightness = (byte)_chassisLogoBrightnessSlider.Value;
                        bool enabled = brightness > 0;
                        var mode = !enabled ? ChassisLogoMode.Off : (SelectedChassisLogoMode == ChassisLogoMode.Off ? ChassisLogoMode.Static : SelectedChassisLogoMode);
                        byte speed = (byte)(_chassisLogoSpeedSlider?.Value ?? 1);
                        await ApplyChassisLogoFromClassicAsync(enabled, mode, _chassisLogoColor, brightness, speed);
                    };
                }
                if (lighting.SupportsSpeed)
                {
                    _lblChassisLogoSpeed = MakeLabel("LOGO SPEED: 1", ClientSize.Width / 2 + S(10), y, FontSectionHeader, Color.FromArgb(120, 120, 135));
                    _chassisLogoSpeedSlider = new PredatorSlider { Location = new Point(ClientSize.Width / 2 + S(10), y + S(22)), Size = new Size(sliderW, S(28)), Minimum = 1, Maximum = 9, Value = 1 };
                    _buildTarget.Controls.Add(_chassisLogoSpeedSlider);
                    _chassisLogoSpeedSlider.ValueChanged += (_, _) =>
                    {
                        if (_lblChassisLogoSpeed != null)
                            _lblChassisLogoSpeed.Text = $"LOGO SPEED: {_chassisLogoSpeedSlider.Value}";
                    };
                    _chassisLogoSpeedSlider.ValueCommitted += async (_, _) =>
                    {
                        if (_restoringLighting || _updatingChassisLogo) return;
                        byte brightness = (byte)(_chassisLogoBrightnessSlider?.Value ?? 100);
                        byte speed = (byte)_chassisLogoSpeedSlider.Value;
                        await ApplyChassisLogoFromClassicAsync(SelectedChassisLogoMode != ChassisLogoMode.Off, SelectedChassisLogoMode, _chassisLogoColor, brightness, speed);
                    };
                }
                y += S(54);
            }

            _lblChassisLogoStatus = MakeLabel(lighting.Evidence, pad, y, FontBody, Color.Gray);
            _lblChassisLogoStatus.AutoSize = false;
            _lblChassisLogoStatus.Size = new Size(contentW, S(36));
            y += S(40);
            UpdateChassisLogoUi(caps);
        }

        private void SwitchClassicTab(int index, bool save = true, bool adjustHeight = true)
        {
            index = Math.Clamp(index, 0, _tabPanels.Length - 1);
            _activeTabIndex = index;
            for (int i = 0; i < _tabPanels.Length; i++)
            {
                if (_tabBtns[i] != null) _tabBtns[i].IsActive = (i == index);
                if (_tabPanels[i] != null) _tabPanels[i].Visible = (i == index);
            }
            if (_tabPanels[index] != null)
            {
                _contentPanel = _tabPanels[index];
                _tabPanels[index].AutoScrollPosition = Point.Empty;
                _tabPanels[index].BringToFront();
            }
            if (save) SaveState("ClassicActiveTab", index);
            PerformCustomLayout();
            UpdateScrollMinSize();
            if (adjustHeight) AdjustWindowHeightToActiveTab();
        }

        private void RefreshExternalMonitorSection() => RefreshExternalMonitorSection(isInitialBuild: false);

        private void RefreshExternalMonitorSection(bool isInitialBuild)
        {
            if (_pnlExternalMonitors == null) return;

            _externalMonitors = DisplayCcdController.GetExternalMonitors();
            bool hasExternal = _externalMonitors.Count > 0;

            if (_lblExternalDisplayHdr != null)
                _lblExternalDisplayHdr.Visible = hasExternal;

            foreach (Control c in _pnlExternalMonitors.Controls.Cast<Control>().ToArray())
                c.Dispose();
            _pnlExternalMonitors.Controls.Clear();
            _pnlExternalMonitors.Height = 0;

            if (!hasExternal)
            {
                _pnlExternalMonitors.Visible = false;
            }
            else
            {
                _pnlExternalMonitors.Visible = true;

                int rowH = S(36);
                int rowGap = S(6);
                int dropW = S(120);
                int btnW = S(70);
                int gap = S(6);
                int contentW = _pnlExternalMonitors.Width;
                int totalH = 0;

                var theme = ThemeManager.Current;

                for (int mi = 0; mi < _externalMonitors.Count; mi++)
                {
                    var mon = _externalMonitors[mi];
                    int rowY = mi * (rowH + rowGap);

                    string connType = mon.OutputTechnology switch
                    {
                        DisplayCcdController.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_HDMI => "HDMI",
                        DisplayCcdController.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EXTERNAL => "DP",
                        DisplayCcdController.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DVI => "DVI",
                        _ => "EXT"
                    };
                    string labelText = $"{mon.FriendlyName}  [{connType}]";
                    var lbl = new Label
                    {
                        Text = labelText,
                        Location = new Point(0, rowY + (rowH - S(16)) / 2),
                        AutoSize = false,
                        Width = contentW - dropW - btnW - gap * 2,
                        Height = S(18),
                        Font = FontBody,
                        ForeColor = theme.TextSecondary,
                        BackColor = Color.Transparent,
                        TextAlign = ContentAlignment.MiddleLeft
                    };
                    _pnlExternalMonitors.Controls.Add(lbl);

                    var cbo = new PredatorDropDown
                    {
                        Location = new Point(contentW - dropW - btnW - gap, rowY),
                        Size = new Size(dropW, rowH)
                    };
                    foreach (int hz in mon.SupportedHz)
                        cbo.Items.Add($"{hz} Hz");

                    int curIdx = mon.SupportedHz.IndexOf(mon.CurrentHz);
                    cbo.SelectedIndex = curIdx >= 0 ? curIdx : 0;
                    _pnlExternalMonitors.Controls.Add(cbo);

                    var capturedMon = mon;
                    var capturedCbo = cbo;
                    var applyBtn = new PredatorButton
                    {
                        Text = "Apply",
                        Location = new Point(contentW - btnW, rowY),
                        Size = new Size(btnW, rowH)
                    };
                    applyBtn.Click += (s, e) =>
                    {
                        if (capturedCbo.SelectedIndex < 0) return;
                        int targetHz = capturedMon.SupportedHz[capturedCbo.SelectedIndex];
                        DisplayCcdController.SetExternalRefreshRate(capturedMon.GdiName, targetHz);
                        BeginInvoke(new Action(RefreshExternalMonitorSection));
                    };
                    _pnlExternalMonitors.Controls.Add(applyBtn);

                    totalH = rowY + rowH;
                }

                _pnlExternalMonitors.Height = totalH + rowGap;
                foreach (Control c in _pnlExternalMonitors.Controls)
                {
                    if (c is Label lbl2) lbl2.ForeColor = theme.TextSecondary;
                }
            }

            if (!isInitialBuild && _lblExternalDisplayHdr != null)
            {
                int newSectionH = hasExternal ? (S(22) + _pnlExternalMonitors.Height + S(10)) : 0;
                int delta = newSectionH - _externalMonitorSectionHeight;
                if (delta != 0)
                {
                    _externalMonitorSectionHeight = newSectionH;
                    var hostPanel = _pnlExternalMonitors.Parent as DarkScrollPanel ?? _tabPanels[0];
                    if (hostPanel != null)
                    {
                        int threshold = _lblExternalDisplayHdr.Top;
                        hostPanel.SuspendLayout();
                        try
                        {
                            foreach (Control c in hostPanel.Controls)
                            {
                                if (c != _lblExternalDisplayHdr && c != _pnlExternalMonitors && c.Top >= threshold)
                                    c.Top += delta;
                            }
                            UpdateScrollMinSizeFor(hostPanel);
                        }
                        finally
                        {
                            hostPanel.ResumeLayout(true);
                        }
                        if (_activeTabIndex == 0) AdjustWindowHeightToActiveTab();
                    }
                }
            }
        }

        private void ApplyExternalDisplayMode(string gdiName, int hz)
        {
            if (DisplayCcdController.SetExternalRefreshRate(gdiName, hz))
            {
                RefreshExternalMonitorSection(isInitialBuild: false);
                _jelli?.PublishState();
            }
        }

        private void MakeSectionHeader(string label, int x, int y)
        {
            MakeLabel(label, x, y, FontSectionHeader, Color.FromArgb(120, 120, 135));
        }

        private Label MakeLabelIn(Control parent, string text, int x, int y, Font font, Color color)
        {
            var lbl = new Label
            {
                Text = text, Location = new Point(x, y), AutoSize = true, Font = font, ForeColor = color, BackColor = Color.Transparent,
                UseMnemonic = false
            };
            parent.Controls.Add(lbl);
            return lbl;
        }

        private Label MakeLabel(string text, int x, int y, Font font, Color color) => MakeLabelIn(_buildTarget, text, x, y, font, color);

        private PredatorButton MakeButtonIn(Control parent, string text, int x, int y, int width, int height)
        {
            var btn = new PredatorButton { Text = text, Location = new Point(x, y), Size = new Size(width, height) };
            parent.Controls.Add(btn);
            return btn;
        }

        private PredatorButton MakeButton(string text, int x, int y, int width, int height) => MakeButtonIn(_buildTarget, text, x, y, width, height);

        private void AddSeparator(int y)
        {
            int pad = S(24);
            var sep = new Panel
            {
                Location = new Point(pad, y),
                Size = new Size(ClientSize.Width - pad * 2, 1),
                BackColor = ThemeManager.Current.Separator
            };
            _separators.Add(sep);
            _buildTarget.Controls.Add(sep);
        }

        private void CenterV(Label lbl, int controlY, int controlH)
        {
            lbl.Location = new Point(lbl.Left, controlY + (controlH - lbl.Height) / 2);
        }

        private void RepositionTelemetryLabels()
        {
            if (!_classicChromeAttached || _contentPanel == null || _lblCpuHdr == null) return;
            int pad = S(24);
            int midX = ClientSize.Width / 2;

            _lblCpuHdr.Left = pad;
            if (_lblCpuTemp != null)
                _lblCpuTemp.Left = Math.Max(_lblCpuHdr.Right + S(6), pad + S(42));

            _lblCpuFanHdr.Left = pad;
            if (_lblCpuRpm != null)
                _lblCpuRpm.Left = Math.Max(_lblCpuFanHdr.Right + S(6), pad + S(74));

            if (_lblAuxFanHdr != null)
            {
                _lblAuxFanHdr.Left = pad;
                if (_lblAuxRpm != null)
                    _lblAuxRpm.Left = Math.Max(_lblAuxFanHdr.Right + S(6), pad + S(74));
            }

            _lblFanHdr.Left = pad;
            if (_lblFanStatus != null)
                _lblFanStatus.Left = Math.Max(_lblFanHdr.Right + S(6), pad + S(80));

            if (_lblGpuHdr != null) _lblGpuHdr.Left = midX + S(10);
            if (_lblGpuTemp != null && _lblGpuHdr != null)
                _lblGpuTemp.Left = Math.Max(_lblGpuHdr.Right + S(6), midX + S(46));

            if (_lblGpuFanHdr != null) _lblGpuFanHdr.Left = midX + S(10);
            if (_lblGpuRpm != null && _lblGpuFanHdr != null)
                _lblGpuRpm.Left = Math.Max(_lblGpuFanHdr.Right + S(6), midX + S(74));

            if (_lblPowerHdr != null) _lblPowerHdr.Left = midX + S(10);
            if (_lblPowerStatus != null && _lblPowerHdr != null)
                _lblPowerStatus.Left = Math.Max(_lblPowerHdr.Right + S(6), midX + S(58));
        }

        internal static void LayoutClassicChrome(Control title, Control tabs, Control content, Size client, int titleHeight, int tabHeight)
        {
            title.Dock = tabs.Dock = content.Dock = DockStyle.None;
            title.SetBounds(0, 0, client.Width, titleHeight);
            tabs.SetBounds(0, title.Bottom, client.Width, tabHeight);
            content.SetBounds(0, tabs.Bottom, client.Width, Math.Max(0, client.Height - tabs.Bottom));
        }

        private void PerformCustomLayout()
        {
            if (!_classicChromeAttached || _contentPanel == null || _lblTitle == null) return;

            if (_pnlTitle != null && _pnlTabBar != null && _pnlTabContainer != null)
            {
                bool resized = _pnlTabContainer.Size != new Size(ClientSize.Width, Math.Max(0, ClientSize.Height - S(82)));
                LayoutClassicChrome(_pnlTitle, _pnlTabBar, _pnlTabContainer, ClientSize, S(40), S(42));
                if (resized)
                    foreach (var panel in _tabPanels) if (panel != null) panel.AutoScrollPosition = Point.Empty;
            }
            int pad = S(24);
            int gap = S(6);
            int contentW = Math.Max(S(280), ClientSize.Width - pad * 2);

            if (_lblCloseBtn != null && _pnlTitle != null)
                _lblCloseBtn.Left = _pnlTitle.ClientSize.Width - pad - S(4);
            if (_lblMinBtn != null && _pnlTitle != null)
                _lblMinBtn.Left = _pnlTitle.ClientSize.Width - pad - S(24);

            int tabW = (contentW - 4 * gap) / 5;
            for (int i = 0; i < _tabBtns.Length; i++)
            {
                if (_tabBtns[i] != null)
                {
                    _tabBtns[i].Left = pad + (tabW + gap) * i;
                    _tabBtns[i].Width = (i == 4) ? (contentW - (_tabBtns[i].Left - pad)) : tabW;
                }
            }

            foreach (var sep in _separators)
            {
                sep.Left = pad;
                sep.Width = contentW;
            }

            RepositionTelemetryLabels();

            int themeBtnW = (contentW - 2 * gap) / 3;
            if (_btnThemeTeal != null) { _btnThemeTeal.Left = pad; _btnThemeTeal.Width = themeBtnW; }
            if (_btnThemeCrimson != null) { _btnThemeCrimson.Left = pad + themeBtnW + gap; _btnThemeCrimson.Width = themeBtnW; }
            if (_btnThemeOled != null) { _btnThemeOled.Left = pad + (themeBtnW + gap) * 2; _btnThemeOled.Width = contentW - (_btnThemeOled.Left - pad); }

            LayoutPowerControls(pad, contentW, gap);

            int profileDropW = (contentW - gap) / 2;
            if (_cboAcProfile != null) { _cboAcProfile.Left = pad; _cboAcProfile.Width = profileDropW; }
            if (_lblBatteryProfileHdr != null) _lblBatteryProfileHdr.Left = pad + profileDropW + gap;
            if (_cboBatteryProfile != null) { _cboBatteryProfile.Left = pad + profileDropW + gap; _cboBatteryProfile.Width = contentW - profileDropW - gap; }

            int fanBtnW = (contentW - 2 * gap) / 3;
            if (_btnAutoFan != null) { _btnAutoFan.Left = pad; _btnAutoFan.Width = fanBtnW; }
            if (_btnMaxFan != null) { _btnMaxFan.Left = pad + (fanBtnW + gap); _btnMaxFan.Width = fanBtnW; }
            if (_btnCustomFan != null) { _btnCustomFan.Left = pad + (fanBtnW + gap) * 2; _btnCustomFan.Width = contentW - (_btnCustomFan.Left - pad); }

            if (_pnlCustomFan != null)
            {
                _pnlCustomFan.Left = pad;
                _pnlCustomFan.Width = contentW;
                if (_wmi.HasAuxFan)
                {
                    int fanSliderW = (contentW - gap * 2) / 3;
                    if (_lblGpuFanSpeedHdr != null) _lblGpuFanSpeedHdr.Left = fanSliderW + gap;
                    if (_cpuFanSlider != null) _cpuFanSlider.Width = fanSliderW;
                    if (_gpuFanSlider != null) { _gpuFanSlider.Left = fanSliderW + gap; _gpuFanSlider.Width = fanSliderW; }
                    if (_lblAuxFanSpeedHdr != null) _lblAuxFanSpeedHdr.Left = (fanSliderW + gap) * 2;
                    if (_auxFanSlider != null) { _auxFanSlider.Left = (fanSliderW + gap) * 2; _auxFanSlider.Width = contentW - (_auxFanSlider.Left); }
                }
                else
                {
                    int fanSliderW = (contentW - gap) / 2;
                    if (_lblGpuFanSpeedHdr != null) _lblGpuFanSpeedHdr.Left = fanSliderW + gap;
                    if (_cpuFanSlider != null) _cpuFanSlider.Width = fanSliderW;
                    if (_gpuFanSlider != null) { _gpuFanSlider.Left = fanSliderW + gap; _gpuFanSlider.Width = contentW - fanSliderW - gap; }
                }

                int subBtnW = (contentW - gap) / 2;
                if (_btnFixedSpeed != null) { _btnFixedSpeed.Left = 0; _btnFixedSpeed.Width = subBtnW; }
                if (_btnFanCurve != null) { _btnFanCurve.Left = subBtnW + gap; _btnFanCurve.Width = contentW - subBtnW - gap; }
            }

            if (_maxHz <= 60 || _btnMaxHz == null)
            {
                if (_btn60Hz != null)
                {
                    _btn60Hz.Left = pad;
                    _btn60Hz.Width = contentW;
                }
            }
            else
            {
                int dispBtnW = (contentW - gap) / 2;
                if (_btn60Hz != null) { _btn60Hz.Left = pad; _btn60Hz.Width = dispBtnW; }
                if (_btnMaxHz != null) { _btnMaxHz.Left = pad + dispBtnW + gap; _btnMaxHz.Width = contentW - dispBtnW - gap; }
            }

            int gpuBtnW = (contentW - 2 * gap) / 3;
            if (_btnGpuOptimus != null) { _btnGpuOptimus.Left = pad; _btnGpuOptimus.Width = gpuBtnW; }
            if (_btnGpuDiscrete != null) { _btnGpuDiscrete.Left = pad + gpuBtnW + gap; _btnGpuDiscrete.Width = gpuBtnW; }
            if (_btnGpuAuto != null) { _btnGpuAuto.Left = pad + (gpuBtnW + gap) * 2; _btnGpuAuto.Width = contentW - (_btnGpuAuto.Left - pad); }

            if (_pnlExternalMonitors != null && _externalMonitors.Count > 0)
            {
                _pnlExternalMonitors.Left = pad;
                _pnlExternalMonitors.Width = contentW;
                int extDropW = S(120);
                int extBtnW = S(70);
                int extGap = S(6);
                foreach (Control c in _pnlExternalMonitors.Controls)
                {
                    if (c is PredatorButton pb && pb.Text == "Apply")
                    {
                        pb.Left = contentW - extBtnW;
                        pb.Width = extBtnW;
                    }
                    else if (c is PredatorDropDown pdd)
                    {
                        pdd.Left = contentW - extDropW - extBtnW - extGap;
                        pdd.Width = extDropW;
                    }
                    else if (c is Label lbl)
                    {
                        lbl.Left = 0;
                        lbl.Width = Math.Max(10, contentW - extDropW - extBtnW - extGap * 2);
                    }
                }
            }

            int switchRight = pad + contentW;
            void PlaceToggle(PredatorToggle? sw)
            {
                if (sw != null) sw.Left = switchRight - sw.Width;
            }

            PlaceToggle(_switchCoolBoost);
            PlaceToggle(_switchLcdOverdrive);
            PlaceToggle(_switchBacklight30s);
            PlaceToggle(_switchKeyboardPower);
            PlaceToggle(_switchBatteryLimit);
            PlaceToggle(_switchStartWithWindows);
            PlaceToggle(_switchWinKeyLock);
            PlaceToggle(_switchJelliEnabled);
            PlaceToggle(_switchBootSound);
            PlaceToggle(_switchUsbCharging);
            if (_cboUsbChargingCutoff != null) _cboUsbChargingCutoff.Left = ClientSize.Width - pad - _cboUsbChargingCutoff.Width;
            PlaceToggle(_switchStickyKey);
            PlaceToggle(_switchAutoCoolBoost);
            PlaceToggle(_switchOptimizeServices);
            PlaceToggle(_switchOverlay);
            PlaceToggle(_switchGameSync);

            if (_lblBatteryHealth != null)
            {
                _lblBatteryHealth.Left = pad;
                _lblBatteryHealth.MaximumSize = new Size(contentW, 0);
            }
            if (_btnBatteryReport != null) { _btnBatteryReport.Left = pad; _btnBatteryReport.Width = contentW; }

            if (_cboTurboAction != null && _cboPredatorAction != null)
            {
                int keyDropW = (contentW - gap) / 2;
                _cboTurboAction.Left = pad;
                _cboTurboAction.Width = keyDropW;
                if (_lblPredatorKeyHdr != null) _lblPredatorKeyHdr.Left = pad + keyDropW + gap;
                _cboPredatorAction.Left = pad + keyDropW + gap;
                _cboPredatorAction.Width = contentW - keyDropW - gap;
            }

            int overlayModeBtnW = (contentW - 3 * gap) / 4;
            if (_btnOverlayLight != null) { _btnOverlayLight.Left = pad; _btnOverlayLight.Width = overlayModeBtnW; }
            if (_btnOverlayDefault != null) { _btnOverlayDefault.Left = pad + overlayModeBtnW + gap; _btnOverlayDefault.Width = overlayModeBtnW; }
            if (_btnOverlayFull != null) { _btnOverlayFull.Left = pad + (overlayModeBtnW + gap) * 2; _btnOverlayFull.Width = overlayModeBtnW; }
            if (_btnOverlayComplete != null) { _btnOverlayComplete.Left = pad + (overlayModeBtnW + gap) * 3; _btnOverlayComplete.Width = contentW - (_btnOverlayComplete.Left - pad); }
            if (_btnOverlaySettings != null) { _btnOverlaySettings.Left = pad; _btnOverlaySettings.Width = contentW; }

            if (_rgbDropDown != null) { _rgbDropDown.Left = pad; _rgbDropDown.Width = contentW; }

            int zoneCount = KeyboardControlProjection.From(_wmi.Capabilities).ZoneCount;
            int zoneBtnW = (contentW - zoneCount * gap) / Math.Max(1, zoneCount + 1);
            if (_btnAllZones != null)
            {
                _btnAllZones.Left = pad;
                _btnAllZones.Width = (zoneCount == 0) ? contentW : zoneBtnW;
            }
            for (int z = 0; z < 4; z++)
            {
                if (_btnZones[z] != null)
                {
                    _btnZones[z].Left = pad + (zoneBtnW + gap) * (z + 1);
                    _btnZones[z].Width = (z == zoneCount - 1) ? (contentW - (_btnZones[z].Left - pad)) : zoneBtnW;
                }
            }

            int preW = (contentW - 5 * gap) / 6;
            for (int i = 0; i < 6; i++)
            {
                if (_btnPresetColors[i] != null)
                {
                    _btnPresetColors[i].Left = pad + (preW + gap) * i;
                    _btnPresetColors[i].Width = (i == 5) ? (contentW - (_btnPresetColors[i].Left - pad)) : preW;
                }
            }

            if (_btnCustomColor != null) { _btnCustomColor.Left = pad; _btnCustomColor.Width = contentW; }

            if (_cboRgbProfiles != null && _btnSaveRgbProfile != null && _btnNewRgbProfile != null && _btnDeleteRgbProfile != null)
            {
                int profBtnW = S(68);
                int profDropW = Math.Max(S(80), contentW - (profBtnW * 3 + gap * 3));
                _cboRgbProfiles.Left = pad;
                _cboRgbProfiles.Width = profDropW;
                _btnSaveRgbProfile.Left = pad + profDropW + gap;
                _btnSaveRgbProfile.Width = profBtnW;
                _btnNewRgbProfile.Left = pad + profDropW + gap + profBtnW + gap;
                _btnNewRgbProfile.Width = profBtnW;
                _btnDeleteRgbProfile.Left = pad + contentW - profBtnW;
                _btnDeleteRgbProfile.Width = profBtnW;
            }

            int midX = ClientSize.Width / 2;
            int sliderW = _wmi.Capabilities.SupportsRgbLighting ? (contentW - gap * 4) / 2 : contentW;
            if (_brightnessSlider != null) { _brightnessSlider.Left = pad; _brightnessSlider.Width = sliderW; }
            if (_lblSpeedHdr != null) _lblSpeedHdr.Left = midX + S(10);
            if (_speedSlider != null) { _speedSlider.Left = midX + S(10); _speedSlider.Width = Math.Max(S(80), pad + contentW - (midX + S(10))); }
            if (_cboRgbDirection != null) { _cboRgbDirection.Left = pad; _cboRgbDirection.Width = contentW; }

            if (_btnAutoRepair != null) { _btnAutoRepair.Left = pad; _btnAutoRepair.Width = contentW; }
            if (_btnConfigureGames != null) { _btnConfigureGames.Left = pad; _btnConfigureGames.Width = contentW; }
            if (_btnCheckUpdates != null) _btnCheckUpdates.Left = pad + contentW - _btnCheckUpdates.Width;
            if (_btnExportCompatibility != null) { _btnExportCompatibility.Left = pad; _btnExportCompatibility.Width = contentW; }
            if (_btnRefreshCompatibility != null) { _btnRefreshCompatibility.Left = pad; _btnRefreshCompatibility.Width = contentW; }

            UpdateScrollMinSize();
            _contentPanel.Invalidate(true);
        }

        private void UpdateCustomFanLayout(bool isCustom)
        {
            if (_isCustomFanExpanded == isCustom || _pnlCustomFan == null) return;
            _isCustomFanExpanded = isCustom;

            int delta = isCustom ? _customFanShiftHeight : -_customFanShiftHeight;
            int threshold = _pnlCustomFan.Top;
            var hostPanel = _pnlCustomFan.Parent as DarkScrollPanel ?? _contentPanel;

            hostPanel.SuspendLayout();
            try
            {
                _pnlCustomFan.Visible = isCustom;
                foreach (Control c in hostPanel.Controls)
                {
                    if (c != _pnlCustomFan && c.Top >= threshold)
                    {
                        c.Top += delta;
                    }
                }
                UpdateScrollMinSizeFor(hostPanel);
            }
            finally
            {
                hostPanel.ResumeLayout(true);
            }
            if (_activeTabIndex == 1) AdjustWindowHeightToActiveTab();
        }

        private bool IsControlActiveInLayout(Control c)
        {
            if (c == _pnlCustomFan) return _isCustomFanExpanded;
            if (c == _pnlExternalMonitors || c == _lblExternalDisplayHdr) return _externalMonitors.Count > 0;
            return true;
        }

        private int GetTabContentHeight(DarkScrollPanel? panel)
        {
            if (panel == null || panel.IsDisposed) return 0;
            int maxBottom = 0;
            int dispY = panel.DisplayRectangle.Y;
            foreach (Control c in panel.Controls)
            {
                if (IsControlActiveInLayout(c))
                {
                    int unscrolledBottom = (c.Top - dispY) + c.Height;
                    if (unscrolledBottom > maxBottom)
                        maxBottom = unscrolledBottom;
                }
            }
            return maxBottom;
        }

        private void AdjustWindowHeightToActiveTab()
        {
            if (!_classicChromeAttached || WindowState == FormWindowState.Minimized || WindowState == FormWindowState.Maximized) return;
            var activePanel = (_activeTabIndex >= 0 && _activeTabIndex < _tabPanels.Length) ? _tabPanels[_activeTabIndex] : _contentPanel;
            int contentBottom = GetTabContentHeight(activePanel);
            if (contentBottom <= 0) return;

            int chromeH = (_pnlTitle?.Height ?? S(40)) + (_pnlTabBar?.Height ?? S(42));
            int desiredClientH = chromeH + contentBottom + S(28);

            try
            {
                var screen = Screen.FromControl(this) ?? Screen.PrimaryScreen;
                int borderH = Math.Max(0, Height - ClientSize.Height);
                int maxClientH = (screen?.WorkingArea.Height ?? S(1000)) - borderH - S(24);
                int targetClientH = Math.Clamp(desiredClientH, S(300), Math.Max(S(300), maxClientH));
                int targetFormH = targetClientH + borderH;

                MaximumSize = Size.Empty;
                MinimumSize = new Size(S(460), S(320));

                if (Math.Abs(ClientSize.Height - targetClientH) > 1)
                {
                    ClientSize = new Size(ClientSize.Width, targetClientH);
                }

                if (screen != null && IsHandleCreated && Visible)
                {
                    if (Bottom > screen.WorkingArea.Bottom)
                        Top = Math.Max(screen.WorkingArea.Top, screen.WorkingArea.Bottom - Height);
                    if (Top < screen.WorkingArea.Top)
                        Top = screen.WorkingArea.Top;
                }
            }
            catch { }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            PerformCustomLayout();

            if (WindowState == FormWindowState.Minimized)
            {
                bool keepThermalPolling = GetCurrentFanByte() == 0x03;
                _telemetryService?.SetPollingState(keepThermalPolling);
            }
            else
            {
                _telemetryService?.SetPollingState(true);
            }
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            foreach (var p in _tabPanels)
            {
                if (p != null) p.AutoScrollPosition = new Point(0, 0);
            }
            base.OnDpiChanged(e);
            _dpiScale = e.DeviceDpiNew / 96f;
            foreach (var p in _tabPanels)
            {
                p?.SetDpiScale(_dpiScale);
            }

            if (!e.SuggestedRectangle.IsEmpty)
            {
                Bounds = e.SuggestedRectangle;
            }

            MinimumSize = new Size(S(460), S(320));
            MaximumSize = Size.Empty;
            if (Width < S(460)) Width = S(460);

            PerformCustomLayout();
            UpdateScrollMinSize();
            AdjustWindowHeightToActiveTab();
            _contentPanel?.Invalidate(true);
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            float currentDpiScale = DeviceDpi / 96f;
            if (Math.Abs(currentDpiScale - _dpiScale) > 0.01f)
            {
                _dpiScale = currentDpiScale;
                foreach (var p in _tabPanels)
                {
                    p?.SetDpiScale(_dpiScale);
                }
                MinimumSize = new Size(S(460), S(320));
                MaximumSize = Size.Empty;
                if (Width < S(460)) Width = S(460);
                PerformCustomLayout();
                UpdateScrollMinSize();
                AdjustWindowHeightToActiveTab();
                _contentPanel?.Invalidate(true);
            }
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            FitFormToCurrentScreen();
            PerformCustomLayout();
            UpdateScrollMinSize();
        }

        private void FitFormToCurrentScreen()
        {
            try
            {
                var screen = Screen.FromControl(this);
                if (screen != null && Height > screen.WorkingArea.Height)
                {
                    Height = Math.Max(S(320), screen.WorkingArea.Height - 24);
                    if (Top < screen.WorkingArea.Top) Top = screen.WorkingArea.Top;
                }
            }
            catch { }
        }

        private void UpdateScrollMinSize()
        {
            foreach (var p in _tabPanels)
            {
                UpdateScrollMinSizeFor(p);
            }
        }

        private void UpdateScrollMinSizeFor(DarkScrollPanel? panel)
        {
            if (panel == null || panel.IsDisposed) return;
            int maxBottom = GetTabContentHeight(panel);
            panel.AutoScrollMinSize = maxBottom > 0 ? new Size(0, maxBottom + S(20)) : Size.Empty;
        }

        private byte GetMappedSpeed() => (byte)Math.Clamp(Math.Round(_speedSlider.Value * 9.0 / 100.0), 1, 9);

        private void HighlightBtn(PredatorButton btn, ref PredatorButton? tracker)
        {
            if (tracker != null) tracker.IsActive = false;
            btn.IsActive = true;
            tracker = btn;
        }

        #endregion
    }
}

using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PredatorControlApp
{
    [SupportedOSPlatform("windows")]
    public class GameSyncForm : Form
    {
        #region Fields & Fonts

        private readonly GameSyncController _controller;
        private readonly int _maxHz;
        private readonly HardwareCapabilities _capabilities;

        private float _dpiScale = 1f;
        private readonly List<Font> _ownedFonts = new();
        private Icon? _ownedIcon;

        private Font _fontTitle = null!;
        private Font _fontSection = null!;
        private Font _fontBody = null!;
        private Font _fontBodyBold = null!;
        private Font _fontSmall = null!;
        private Font _fontSmallBold = null!;
        private Font _closeFont = null!;

        private Panel _pnlTitle = null!;
        private Panel _pnlTitleSep = null!;
        private Label _lblTitle = null!;
        private Label _lblClose = null!;

        private Label _lblAppsHeader = null!;
        private Panel _pnlListBorder = null!;
        private ListBox _lstProfiles = null!;
        private PredatorButton _btnAdd = null!;
        private PredatorButton _btnPick = null!;

        private Panel _pnlEmpty = null!;
        private Label _lblEmptyTitle = null!;
        private Label _lblEmpty = null!;

        private Panel _pnlEditor = null!;
        private Label _lblDisplayNameHdr = null!;
        private Panel _pnlDisplayNameBorder = null!;
        private TextBox _txtDisplayName = null!;
        private Label _lblExeName = null!;
        private Panel _editorSeparator = null!;

        private Label _lblPowerHdr = null!;
        private PredatorDropDown _cboPower = null!;

        private Label _lblFanHdr = null!;
        private PredatorDropDown _cboFan = null!;
        private Label _lblCpuFanHdr = null!;
        private Label _lblGpuFanHdr = null!;
        private PredatorSlider _trkCpuFan = null!;
        private PredatorSlider _trkGpuFan = null!;

        private Label _lblRefreshHdr = null!;
        private PredatorDropDown _cboRefresh = null!;

        private Label _lblLcdOverdriveHdr = null!;
        private PredatorDropDown _cboLcdOverdrive = null!;

        private Label _lblWinKeyHdr = null!;
        private PredatorDropDown _cboWinKey = null!;

        private Label _lblBatteryHdr = null!;
        private PredatorDropDown _cboBattery = null!;

        private Label _lblRgbModeHdr = null!;
        private PredatorDropDown _cboRgbMode = null!;
        private Label _lblRgbProfileHdr = null!;
        private PredatorDropDown _cboRgbProfile = null!;

        private Label _lblBrightHdr = null!;
        private Label _lblBrightVal = null!;
        private PredatorSlider _trkBrightness = null!;

        private Label _lblSpeedHdr = null!;
        private Label _lblSpeedVal = null!;
        private PredatorSlider _trkSpeed = null!;

        private Label _lblColorHdr = null!;
        private PredatorButton _btnColorPick = null!;
        private Color _selectedColor = Color.FromArgb(0, 200, 160);
        private readonly ColorDialog _colorPicker = new() { FullOpen = true };

        private PredatorButton _btnSave = null!;
        private PredatorButton _btnRemove = null!;

        private readonly List<Label> _sectionLabels = new();
        private readonly List<Label> _valueLabels = new();
        private readonly List<GameProfile> _displayedProfiles = new();

        private GameProfile? _editingProfile;
        private bool _isLoadingProfile;
        private bool _isDirty;
        private bool _suppressSelectionChanged;

        private System.Windows.Forms.Timer? _saveFeedbackTimer;
        private readonly Action _themeChangedHandler;

        private readonly string[] PowerModeNames;
        private readonly byte[] PowerModeValues;
        private readonly string[] FanModeNames;
        private readonly byte[] FanModeValues;
        private readonly int[] _rgbValues;
        private readonly string[] RgbModeNames;
        private readonly bool _supportsRgb;
        private readonly int _cpuFanMin;
        private readonly int _cpuFanMax;
        private readonly int _gpuFanMin;
        private readonly int _gpuFanMax;

        private const string UnavailableFallbackText = "Keep saved preference (unavailable)";
        private const string CustomSingleColorText = "Custom Single Color";
        private const string DefaultSaveButtonText = "💾  Save Profile";

        #endregion

        #region Constructor

        public GameSyncForm(GameSyncController controller, int maxHz, HardwareCapabilities capabilities)
        {
            _controller = controller ?? throw new ArgumentNullException(nameof(controller));
            _maxHz = maxHz;
            _capabilities = capabilities ?? HardwareCapabilities.None;
            _supportsRgb = _capabilities.SupportsRgbLighting;

            PowerModeValues = new byte[] { GameProfile.DontChangeMode }.Concat(_capabilities.PowerModeValues).ToArray();
            PowerModeNames = new[] { "Don't Change" }.Concat(_capabilities.PowerModeLabels).ToArray();

            var fans = new[]
            {
                (HardwareFeature.FanAuto, (byte)1, "Auto"),
                (HardwareFeature.FanMax, (byte)2, "Max"),
                (HardwareFeature.FanManual, (byte)3, "Custom")
            }.Where(f => _capabilities.CanWrite(f.Item1)).ToArray();

            FanModeValues = new byte[] { GameProfile.DontChangeMode }.Concat(fans.Select(f => f.Item2)).ToArray();
            FanModeNames = new[] { "Don't Change" }.Concat(fans.Select(f => f.Item3)).ToArray();

            string[] effects = ["Static", "Breathing", "Neon", "Wave", "Shifting", "Zoom", "Meteor", "Twinkling", "Off"];
            var supportedEffects = (_capabilities.Keyboard.Effects ?? Array.Empty<int>())
                .Where(v => v >= 0 && v < effects.Length)
                .Distinct()
                .ToArray();
            _rgbValues = new[] { -1 }.Concat(supportedEffects).ToArray();
            RgbModeNames = _rgbValues.Select(v => v < 0 ? "Don't Change" : effects[v]).ToArray();

            (_cpuFanMin, _cpuFanMax, _gpuFanMin, _gpuFanMax) = ResolveFanRanges(_capabilities);

            AutoScaleMode = AutoScaleMode.None;
            _dpiScale = DeviceDpi > 0 ? DeviceDpi / 96f : 1f;

            InitFonts();

            var theme = ThemeManager.Current;
            Text = "Game Sync Configuration";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = theme.FormBg;
            ForeColor = theme.TextPrimary;
            DoubleBuffered = true;
            ShowInTaskbar = false;
            KeyPreview = true;
            ClientSize = ComputeClampedClientSize(null);

            try
            {
                _ownedIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                Icon = _ownedIcon;
            }
            catch { }

            _themeChangedHandler = () =>
            {
                if (IsDisposed) return;
                if (IsHandleCreated && InvokeRequired)
                {
                    try { BeginInvoke(new Action(ApplyTheme)); } catch { }
                }
                else
                {
                    ApplyTheme();
                }
            };
            ThemeManager.ThemeChanged += _themeChangedHandler;

            BuildUI();
            ApplyTheme();
            PopulateList();
            UpdateEmptyStateVisibility();
        }

        private static (int cpuMin, int cpuMax, int gpuMin, int gpuMax) ResolveFanRanges(HardwareCapabilities capabilities)
        {
            int cpuMin = 10, cpuMax = 100, gpuMin = 10, gpuMax = 100;
            bool reviewedService = capabilities.Results.GetValueOrDefault(HardwareFeature.FanManual)?.Backend == VerifiedAcerProtocol.FanBackend;
            if (reviewedService &&
                VerifiedAcerProtocol.TryGetCpuGpuFans(capabilities.FanChannels, out var cpu, out var gpu) &&
                VerifiedAcerProtocol.TryGetCustomSliderRange(cpu, out int cMin, out int cMax) &&
                VerifiedAcerProtocol.TryGetCustomSliderRange(gpu, out int gMin, out int gMax))
            {
                cpuMin = cMin;
                cpuMax = cMax;
                gpuMin = gMin;
                gpuMax = gMax;
            }
            return (cpuMin, cpuMax, gpuMin, gpuMax);
        }

        private Font OwnFont(string family, float ptSize, FontStyle style = FontStyle.Regular)
        {
            var font = new Font(family, ptSize, style);
            _ownedFonts.Add(font);
            return font;
        }

        private void InitFonts()
        {
            _fontTitle = OwnFont("Segoe UI", 11f, FontStyle.Bold);
            _fontSection = OwnFont("Segoe UI", 8.5f, FontStyle.Bold);
            _fontBody = OwnFont("Segoe UI", 9.5f, FontStyle.Regular);
            _fontBodyBold = OwnFont("Segoe UI", 9.5f, FontStyle.Bold);
            _fontSmall = OwnFont("Segoe UI", 8f, FontStyle.Regular);
            _fontSmallBold = OwnFont("Segoe UI", 7.5f, FontStyle.Bold);
            _closeFont = OwnFont("Arial", 12f);
        }

        private int S(int px) => px == 0 ? 0 : Math.Max(1, (int)Math.Round(px * _dpiScale));

        private Size ComputeClampedClientSize(Control? owner)
        {
            var workArea = Screen.FromControl(owner ?? this).WorkingArea;
            int maxW = Math.Max(S(520), workArea.Width - S(24));
            int maxH = Math.Max(S(420), workArea.Height - S(24));
            return new Size(Math.Min(S(800), maxW), Math.Min(S(680), maxH));
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            float currentScale = DeviceDpi > 0 ? DeviceDpi / 96f : _dpiScale;
            if (Math.Abs(currentScale - _dpiScale) > 0.01f)
                _dpiScale = currentScale;

            var targetSize = ComputeClampedClientSize(Owner);
            if (ClientSize != targetSize)
            {
                ClientSize = targetSize;
                LayoutOuterControls();
                ReflowEditorLayout();
            }

            ClampToWorkingArea(Owner);
        }

        private void ClampToWorkingArea(Control? owner)
        {
            var workArea = Screen.FromControl(owner ?? this).WorkingArea;
            int x = Left;
            int y = Top;
            if (owner != null)
            {
                x = owner.Left + (owner.Width - Width) / 2;
                y = owner.Top + (owner.Height - Height) / 2;
            }
            x = Math.Clamp(x, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width));
            y = Math.Clamp(y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - Height));
            Location = new Point(x, y);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                Close();
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var borderPen = new Pen(ThemeManager.Current.Border, 1f);
            e.Graphics.DrawRectangle(borderPen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        #endregion

        #region Window Dragging

        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HT_CAPTION = 0x2;

        [DllImport("user32.dll")]
        private static extern int SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        private void TitleBar_MouseDown(object? sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, HT_CAPTION, 0);
            }
        }

        #endregion

        #region UI Building

        private void BuildUI()
        {
            var theme = ThemeManager.Current;
            int pad = S(24);

            _pnlTitle = new Panel
            {
                Height = S(42),
                Dock = DockStyle.Top,
                BackColor = theme.TitleBarBg
            };
            _pnlTitle.MouseDown += TitleBar_MouseDown;
            Controls.Add(_pnlTitle);

            _lblTitle = new Label
            {
                Text = "🎮  Game Sync Configuration",
                Font = _fontTitle,
                ForeColor = theme.TextPrimary,
                AutoSize = true,
                Location = new Point(pad, S(11)),
                BackColor = Color.Transparent
            };
            _lblTitle.MouseDown += TitleBar_MouseDown;
            _pnlTitle.Controls.Add(_lblTitle);

            _lblClose = new Label
            {
                Text = "●",
                ForeColor = Color.FromArgb(255, 95, 86),
                Font = _closeFont,
                AutoSize = true,
                Cursor = Cursors.Hand,
                BackColor = Color.Transparent,
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            _lblClose.Location = new Point(ClientSize.Width - pad - _lblClose.PreferredWidth - S(2), S(9));
            _lblClose.MouseEnter += (s, e) => _lblClose.ForeColor = Color.FromArgb(255, 125, 115);
            _lblClose.MouseLeave += (s, e) => _lblClose.ForeColor = Color.FromArgb(255, 95, 86);
            _lblClose.Click += (s, e) => Close();
            _pnlTitle.Controls.Add(_lblClose);

            _pnlTitleSep = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 1,
                BackColor = theme.Separator
            };
            _pnlTitle.Controls.Add(_pnlTitleSep);

            _lblAppsHeader = MakeSectionLabel(this, "CONFIGURED APPS", pad, S(42) + pad);

            _pnlListBorder = new Panel
            {
                Padding = new Padding(1),
                BackColor = theme.Border
            };
            Controls.Add(_pnlListBorder);

            _lstProfiles = new ListBox
            {
                Dock = DockStyle.Fill,
                BackColor = theme.CardBg,
                ForeColor = theme.TextPrimary,
                Font = _fontBody,
                BorderStyle = BorderStyle.None,
                IntegralHeight = false,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = S(44)
            };
            _lstProfiles.DrawItem += LstProfiles_DrawItem;
            _lstProfiles.SelectedIndexChanged += LstProfiles_SelectedIndexChanged;
            _pnlListBorder.Controls.Add(_lstProfiles);

            _btnAdd = new PredatorButton { Text = "＋  Browse for .exe" };
            _btnAdd.Click += BtnAdd_Click;
            Controls.Add(_btnAdd);

            _btnPick = new PredatorButton { Text = "⚡  Pick Running App" };
            _btnPick.Click += BtnPickRunning_Click;
            Controls.Add(_btnPick);

            _pnlEmpty = new Panel
            {
                BackColor = theme.FormBg,
                Visible = true
            };
            Controls.Add(_pnlEmpty);

            _lblEmptyTitle = new Label
            {
                Text = "No Game Profile Selected",
                ForeColor = theme.TextPrimary,
                Font = _fontTitle,
                AutoSize = false,
                TextAlign = ContentAlignment.BottomCenter,
                BackColor = Color.Transparent
            };
            _pnlEmpty.Controls.Add(_lblEmptyTitle);

            _lblEmpty = new Label
            {
                Text = "Select a game profile from the list or add one using Browse / Pick Running App.",
                ForeColor = theme.TextSecondary,
                Font = _fontBody,
                AutoSize = false,
                TextAlign = ContentAlignment.TopCenter,
                BackColor = Color.Transparent,
                Name = "lblEmpty"
            };
            _pnlEmpty.Controls.Add(_lblEmpty);

            var scrollEditor = new DarkScrollPanel
            {
                BackColor = theme.FormBg,
                Visible = false,
                AutoScroll = true
            };
            scrollEditor.SetDpiScale(_dpiScale);
            _pnlEditor = scrollEditor;
            Controls.Add(_pnlEditor);

            LayoutOuterControls();
            BuildEditorControls();
            ReflowEditorLayout();
        }

        private void LayoutOuterControls()
        {
            int pad = S(24);
            int contentY = _pnlTitle.Height + pad;
            int bottomPad = pad;
            int listW = S(228);
            int btnAddH = S(34);
            int btnGap = S(8);
            int listBtnGap = S(10);

            _lblAppsHeader.Location = new Point(pad, contentY);
            _lblClose.Location = new Point(ClientSize.Width - pad - _lblClose.PreferredWidth - S(2), S(9));

            int listTop = contentY + S(24);
            int bottomButtonsH = listBtnGap + btnAddH + btnGap + btnAddH;
            int listH = Math.Max(S(120), (ClientSize.Height - bottomPad) - listTop - bottomButtonsH);

            _pnlListBorder.Location = new Point(pad, listTop);
            _pnlListBorder.Size = new Size(listW, listH);

            _btnAdd.Location = new Point(pad, _pnlListBorder.Bottom + listBtnGap);
            _btnAdd.Size = new Size(listW, btnAddH);

            _btnPick.Location = new Point(pad, _btnAdd.Bottom + btnGap);
            _btnPick.Size = new Size(listW, btnAddH);

            int editorX = pad + listW + pad;
            int editorW = Math.Max(S(260), ClientSize.Width - editorX - pad);
            int editorH = Math.Max(S(200), ClientSize.Height - contentY - bottomPad);

            _pnlEmpty.Location = new Point(editorX, contentY);
            _pnlEmpty.Size = new Size(editorW, editorH);

            int emptyTextW = Math.Max(S(180), editorW - S(48));
            int emptyMidY = editorH / 2;
            _lblEmptyTitle.Location = new Point(S(24), Math.Max(0, emptyMidY - S(34)));
            _lblEmptyTitle.Size = new Size(emptyTextW, S(28));
            _lblEmpty.Location = new Point(S(24), emptyMidY + S(2));
            _lblEmpty.Size = new Size(emptyTextW, S(48));

            _pnlEditor.Location = new Point(editorX, contentY);
            _pnlEditor.Size = new Size(editorW, editorH);
        }

        private void BuildEditorControls()
        {
            var theme = ThemeManager.Current;
            int editorInnerW = Math.Max(S(220), _pnlEditor.Width - S(16));

            _lblDisplayNameHdr = MakeSectionLabel(_pnlEditor, "DISPLAY NAME", 0, 0);
            _pnlDisplayNameBorder = new Panel
            {
                Location = new Point(0, 0),
                Size = new Size(editorInnerW, S(32)),
                Padding = new Padding(S(8), S(5), S(8), S(5)),
                BackColor = theme.CardBg
            };
            _pnlDisplayNameBorder.Paint += (s, pe) =>
            {
                using var pen = new Pen(ThemeManager.Current.Border, 1f);
                pe.Graphics.DrawRectangle(pen, 0, 0, _pnlDisplayNameBorder.Width - 1, _pnlDisplayNameBorder.Height - 1);
            };
            _pnlEditor.Controls.Add(_pnlDisplayNameBorder);

            _txtDisplayName = new TextBox
            {
                Dock = DockStyle.Fill,
                BackColor = theme.CardBg,
                ForeColor = theme.TextPrimary,
                Font = _fontBody,
                BorderStyle = BorderStyle.None
            };
            _txtDisplayName.TextChanged += (s, e) => MarkDirty();
            _pnlDisplayNameBorder.Controls.Add(_txtDisplayName);

            _lblExeName = new Label
            {
                Text = "",
                Font = _fontSmall,
                ForeColor = theme.Accent,
                AutoSize = true,
                MaximumSize = new Size(editorInnerW, 0),
                BackColor = Color.Transparent
            };
            _pnlEditor.Controls.Add(_lblExeName);

            _editorSeparator = new Panel
            {
                Size = new Size(editorInnerW, 1),
                BackColor = theme.Separator
            };
            _pnlEditor.Controls.Add(_editorSeparator);

            _lblPowerHdr = MakeSectionLabel(_pnlEditor, "POWER MODE", 0, 0);
            _cboPower = MakeComboIn(_pnlEditor, PowerModeNames, editorInnerW);
            _cboPower.SelectedIndexChanged += (s, e) => MarkDirty();

            _lblFanHdr = MakeSectionLabel(_pnlEditor, "FAN MODE", 0, 0);
            _cboFan = MakeComboIn(_pnlEditor, FanModeNames, editorInnerW);
            _cboFan.SelectedIndexChanged += (s, e) =>
            {
                ReflowEditorLayout();
                MarkDirty();
            };

            _lblCpuFanHdr = MakeSectionLabel(_pnlEditor, $"CPU FAN: {_cpuFanMin}%", 0, 0);
            _lblGpuFanHdr = MakeSectionLabel(_pnlEditor, $"GPU FAN: {_gpuFanMin}%", 0, 0);

            _trkCpuFan = new PredatorSlider
            {
                Size = new Size(S(200), S(28)),
                Minimum = _cpuFanMin,
                Maximum = _cpuFanMax,
                Value = Math.Clamp(50, _cpuFanMin, _cpuFanMax)
            };
            _trkCpuFan.ValueChanged += (s, e) =>
            {
                _lblCpuFanHdr.Text = $"CPU FAN: {_trkCpuFan.Value}%";
                MarkDirty();
            };
            _pnlEditor.Controls.Add(_trkCpuFan);

            _trkGpuFan = new PredatorSlider
            {
                Size = new Size(S(200), S(28)),
                Minimum = _gpuFanMin,
                Maximum = _gpuFanMax,
                Value = Math.Clamp(50, _gpuFanMin, _gpuFanMax)
            };
            _trkGpuFan.ValueChanged += (s, e) =>
            {
                _lblGpuFanHdr.Text = $"GPU FAN: {_trkGpuFan.Value}%";
                MarkDirty();
            };
            _pnlEditor.Controls.Add(_trkGpuFan);

            _lblRefreshHdr = MakeSectionLabel(_pnlEditor, "REFRESH RATE", 0, 0);
            var refreshOptions = _maxHz > 60
                ? new[] { "Don't Change", "60 Hz", $"{_maxHz} Hz (Max)" }
                : new[] { "Don't Change", "60 Hz" };
            _cboRefresh = MakeComboIn(_pnlEditor, refreshOptions, editorInnerW);
            _cboRefresh.SelectedIndexChanged += (s, e) => MarkDirty();

            _lblLcdOverdriveHdr = MakeSectionLabel(_pnlEditor, "LCD OVERDRIVE", 0, 0);
            _cboLcdOverdrive = MakeComboIn(_pnlEditor, new[] { "Don't Change", "Enable (3ms Boost)", "Disable" }, editorInnerW);
            _cboLcdOverdrive.Enabled = _capabilities.SupportsLcdOverdrive;
            _cboLcdOverdrive.SelectedIndexChanged += (s, e) => MarkDirty();

            _lblWinKeyHdr = MakeSectionLabel(_pnlEditor, "WINDOWS & MENU KEYS", 0, 0);
            _cboWinKey = MakeComboIn(_pnlEditor, new[] { "Don't Change", "Lock During Game", "Keep Unlocked" }, editorInnerW);
            _cboWinKey.SelectedIndexChanged += (s, e) => MarkDirty();

            _lblBatteryHdr = MakeSectionLabel(_pnlEditor, "BATTERY CHARGE LIMIT", 0, 0);
            _cboBattery = MakeComboIn(_pnlEditor, new[] { "Don't Change", "Full Charge (100%)", "Limit to 80% (Health)" }, editorInnerW);
            _cboBattery.Enabled = _capabilities.SupportsBatteryControl;
            _cboBattery.SelectedIndexChanged += (s, e) => MarkDirty();

            _lblRgbModeHdr = MakeSectionLabel(_pnlEditor, "RGB KEYBOARD", 0, 0);
            _cboRgbMode = MakeComboIn(_pnlEditor, RgbModeNames, editorInnerW);
            _cboRgbMode.SelectedIndexChanged += (s, e) =>
            {
                ReflowEditorLayout();
                MarkDirty();
            };

            _lblRgbProfileHdr = MakeSectionLabel(_pnlEditor, "SAVED 4-ZONE PROFILE", 0, 0);
            _cboRgbProfile = MakeComboIn(_pnlEditor, new[] { CustomSingleColorText }, editorInnerW);
            _cboRgbProfile.SelectedIndexChanged += (s, e) =>
            {
                ReflowEditorLayout();
                MarkDirty();
            };

            _lblBrightHdr = MakeSectionLabel(_pnlEditor, "BRIGHTNESS", 0, 0);
            _lblBrightVal = MakeValueLabel(_pnlEditor, "100%");
            _trkBrightness = MakeSliderIn(_pnlEditor, 0, 100, 100);
            _trkBrightness.ValueChanged += (s, e) =>
            {
                _lblBrightVal.Text = $"{_trkBrightness.Value}%";
                MarkDirty();
            };

            _lblSpeedHdr = MakeSectionLabel(_pnlEditor, "EFFECT SPEED", 0, 0);
            _lblSpeedVal = MakeValueLabel(_pnlEditor, "50%");
            _trkSpeed = MakeSliderIn(_pnlEditor, 1, 100, 50);
            _trkSpeed.ValueChanged += (s, e) =>
            {
                _lblSpeedVal.Text = $"{_trkSpeed.Value}%";
                MarkDirty();
            };

            _lblColorHdr = MakeSectionLabel(_pnlEditor, "COLOR CUSTOMIZATION", 0, 0);
            _btnColorPick = new PredatorButton
            {
                Text = "    Choose Custom Color",
                Size = new Size(editorInnerW, S(36))
            };
            _btnColorPick.Paint += (s, pe) =>
            {
                var g = pe.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int cy = _btnColorPick.Height / 2;
                int textW = TextRenderer.MeasureText("Choose Custom Color", _btnColorPick.Font).Width;
                int cx = Math.Max(S(18), (_btnColorPick.Width - textW) / 2 - S(12));
                int glowR = S(8);
                int dotR = S(6);
                using var glowBrush = new SolidBrush(Color.FromArgb(100, _selectedColor));
                g.FillEllipse(glowBrush, cx - glowR, cy - glowR, glowR * 2, glowR * 2);
                using var brush = new SolidBrush(_selectedColor);
                g.FillEllipse(brush, cx - dotR, cy - dotR, dotR * 2, dotR * 2);
            };
            _btnColorPick.Click += (s, ev) =>
            {
                _colorPicker.Color = _selectedColor;
                if (_colorPicker.ShowDialog(this) == DialogResult.OK)
                {
                    _selectedColor = _colorPicker.Color;
                    _btnColorPick.Invalidate();
                    MarkDirty();
                }
            };
            _pnlEditor.Controls.Add(_btnColorPick);

            _btnSave = new PredatorButton { Text = DefaultSaveButtonText, Size = new Size(S(120), S(38)) };
            _btnSave.Click += BtnSave_Click;
            _pnlEditor.Controls.Add(_btnSave);

            _btnRemove = new PredatorButton { Text = "🗑  Remove", Size = new Size(S(120), S(38)) };
            _btnRemove.Click += BtnRemove_Click;
            _pnlEditor.Controls.Add(_btnRemove);
        }

        private void ReflowEditorLayout()
        {
            _pnlEditor.SuspendLayout();
            try
            {
                int editorInnerW = Math.Max(S(220), _pnlEditor.Width - S(16));
                int labelGap = S(22);
                int controlGap = S(16);
                int comboH = S(34);
                int sliderH = S(28);
                int scrollY = Math.Max(0, -_pnlEditor.AutoScrollPosition.Y);
                _pnlEditor.AutoScrollPosition = new Point(0, 0);

                int ey = 0;

                // Header: Display Name + Executable
                _lblDisplayNameHdr.Location = new Point(0, ey);
                ey += labelGap;

                _pnlDisplayNameBorder.Location = new Point(0, ey);
                _pnlDisplayNameBorder.Size = new Size(editorInnerW, S(32));
                ey += _pnlDisplayNameBorder.Height + S(6);

                _lblExeName.Location = new Point(0, ey);
                _lblExeName.MaximumSize = new Size(editorInnerW, 0);
                ey += Math.Max(S(18), _lblExeName.PreferredHeight) + S(10);

                _editorSeparator.Location = new Point(0, ey);
                _editorSeparator.Size = new Size(editorInnerW, 1);
                ey += S(16);

                // Power Mode
                PlaceSection(_lblPowerHdr, _cboPower, editorInnerW, comboH, labelGap, controlGap, ref ey);

                // Fan Mode + optional Custom Sliders
                PlaceSection(_lblFanHdr, _cboFan, editorInnerW, comboH, labelGap, controlGap, ref ey);

                bool isCustomFan = IsCustomFanSelected();
                SetControlVisible(_lblCpuFanHdr, isCustomFan);
                SetControlVisible(_lblGpuFanHdr, isCustomFan);
                SetControlVisible(_trkCpuFan, isCustomFan);
                SetControlVisible(_trkGpuFan, isCustomFan);

                if (isCustomFan)
                {
                    int sliderGap = S(12);
                    int sliderW = Math.Max(S(80), (editorInnerW - sliderGap) / 2);

                    _lblCpuFanHdr.Location = new Point(0, ey);
                    _lblGpuFanHdr.Location = new Point(sliderW + sliderGap, ey);
                    ey += labelGap;

                    _trkCpuFan.Location = new Point(0, ey);
                    _trkCpuFan.Size = new Size(sliderW, sliderH);
                    _trkGpuFan.Location = new Point(sliderW + sliderGap, ey);
                    _trkGpuFan.Size = new Size(sliderW, sliderH);
                    ey += sliderH + controlGap;
                }

                // Display / Hardware Toggles
                PlaceSection(_lblRefreshHdr, _cboRefresh, editorInnerW, comboH, labelGap, controlGap, ref ey);
                PlaceSection(_lblLcdOverdriveHdr, _cboLcdOverdrive, editorInnerW, comboH, labelGap, controlGap, ref ey);
                PlaceSection(_lblWinKeyHdr, _cboWinKey, editorInnerW, comboH, labelGap, controlGap, ref ey);
                PlaceSection(_lblBatteryHdr, _cboBattery, editorInnerW, comboH, labelGap, controlGap, ref ey);

                // RGB Keyboard Section
                int selectedRgbMode = GetSelectedRgbMode();
                bool showRgb = _supportsRgb;
                SetControlVisible(_lblRgbModeHdr, showRgb);
                SetControlVisible(_cboRgbMode, showRgb);

                bool showRgbProfile = showRgb && selectedRgbMode == 0;
                SetControlVisible(_lblRgbProfileHdr, showRgbProfile);
                SetControlVisible(_cboRgbProfile, showRgbProfile);

                bool showBrightness = showRgb && selectedRgbMode >= 0 && selectedRgbMode != 8 && _capabilities.Keyboard.SupportsBrightness;
                bool showSpeed = showRgb && selectedRgbMode is >= 1 and <= 7 && _capabilities.Keyboard.SupportsEffectSpeed;

                SetControlVisible(_lblBrightHdr, showBrightness);
                SetControlVisible(_lblBrightVal, showBrightness);
                SetControlVisible(_trkBrightness, showBrightness);

                SetControlVisible(_lblSpeedHdr, showSpeed);
                SetControlVisible(_lblSpeedVal, showSpeed);
                SetControlVisible(_trkSpeed, showSpeed);

                bool showColorPicker = showRgb && (selectedRgbMode == 0
                    ? _cboRgbProfile.SelectedIndex <= 0
                    : selectedRgbMode is 1 or 4 or 6 or 7);

                SetControlVisible(_lblColorHdr, showColorPicker);
                SetControlVisible(_btnColorPick, showColorPicker);

                if (showRgb)
                {
                    PlaceSection(_lblRgbModeHdr, _cboRgbMode, editorInnerW, comboH, labelGap, controlGap, ref ey);

                    if (showRgbProfile)
                        PlaceSection(_lblRgbProfileHdr, _cboRgbProfile, editorInnerW, comboH, labelGap, controlGap, ref ey);

                    if (showBrightness && showSpeed)
                    {
                        int colGap = S(20);
                        int halfW = Math.Max(S(80), (editorInnerW - colGap) / 2);

                        _lblBrightHdr.Location = new Point(0, ey);
                        _lblBrightVal.Location = new Point(halfW - _lblBrightVal.PreferredWidth, ey);
                        _lblSpeedHdr.Location = new Point(halfW + colGap, ey);
                        _lblSpeedVal.Location = new Point(editorInnerW - _lblSpeedVal.PreferredWidth, ey);
                        ey += labelGap;

                        _trkBrightness.Location = new Point(0, ey);
                        _trkBrightness.Size = new Size(halfW, sliderH);
                        _trkSpeed.Location = new Point(halfW + colGap, ey);
                        _trkSpeed.Size = new Size(halfW, sliderH);
                        ey += sliderH + controlGap;
                    }
                    else if (showBrightness)
                    {
                        _lblBrightHdr.Location = new Point(0, ey);
                        _lblBrightVal.Location = new Point(editorInnerW - _lblBrightVal.PreferredWidth, ey);
                        ey += labelGap;

                        _trkBrightness.Location = new Point(0, ey);
                        _trkBrightness.Size = new Size(editorInnerW, sliderH);
                        ey += sliderH + controlGap;
                    }
                    else if (showSpeed)
                    {
                        _lblSpeedHdr.Location = new Point(0, ey);
                        _lblSpeedVal.Location = new Point(editorInnerW - _lblSpeedVal.PreferredWidth, ey);
                        ey += labelGap;

                        _trkSpeed.Location = new Point(0, ey);
                        _trkSpeed.Size = new Size(editorInnerW, sliderH);
                        ey += sliderH + controlGap;
                    }

                    if (showColorPicker)
                    {
                        _lblColorHdr.Location = new Point(0, ey);
                        ey += labelGap;

                        _btnColorPick.Location = new Point(0, ey);
                        _btnColorPick.Size = new Size(editorInnerW, S(36));
                        ey += _btnColorPick.Height + controlGap;
                    }
                }

                // Action Buttons
                ey += S(4);
                int btnGap = S(12);
                int btnW = Math.Max(S(90), (editorInnerW - btnGap) / 2);
                int btnH = S(38);
                _btnSave.Location = new Point(0, ey);
                _btnSave.Size = new Size(btnW, btnH);
                _btnRemove.Location = new Point(btnW + btnGap, ey);
                _btnRemove.Size = new Size(btnW, btnH);

                int totalH = ey + btnH + S(12);
                _pnlEditor.AutoScrollMinSize = new Size(0, totalH);
                int maxScroll = Math.Max(0, totalH - _pnlEditor.ClientSize.Height);
                _pnlEditor.AutoScrollPosition = new Point(0, Math.Min(scrollY, maxScroll));
            }
            finally
            {
                _pnlEditor.ResumeLayout(true);
            }
        }

        private void PlaceSection(Label header, PredatorDropDown combo, int width, int comboH, int labelGap, int controlGap, ref int ey)
        {
            header.Location = new Point(0, ey);
            ey += labelGap;
            combo.Location = new Point(0, ey);
            combo.Size = new Size(width, comboH);
            ey += comboH + controlGap;
        }

        private static void SetControlVisible(Control control, bool visible)
        {
            if (!visible)
            {
                control.Visible = false;
                control.Location = Point.Empty;
            }
            else
            {
                control.Visible = true;
            }
        }

        private bool IsCustomFanSelected() =>
            _capabilities.CanWrite(HardwareFeature.FanManual) &&
            _cboFan.SelectedIndex >= 0 &&
            _cboFan.SelectedIndex < FanModeValues.Length &&
            FanModeValues[_cboFan.SelectedIndex] == 3;

        private int GetSelectedRgbMode()
        {
            if (!_supportsRgb) return -1;
            if (_cboRgbMode.SelectedIndex >= 0 && _cboRgbMode.SelectedIndex < _rgbValues.Length)
                return _rgbValues[_cboRgbMode.SelectedIndex];
            return _editingProfile?.RgbMode ?? -1;
        }

        private void ApplyTheme()
        {
            var theme = ThemeManager.Current;
            BackColor = theme.FormBg;
            ForeColor = theme.TextPrimary;

            _pnlTitle.BackColor = theme.TitleBarBg;
            _pnlTitleSep.BackColor = theme.Separator;
            _lblTitle.ForeColor = theme.TextPrimary;

            _pnlListBorder.BackColor = theme.Border;
            _lstProfiles.BackColor = theme.CardBg;
            _lstProfiles.ForeColor = theme.TextPrimary;
            _lstProfiles.Invalidate();

            _pnlEmpty.BackColor = theme.FormBg;
            _lblEmptyTitle.ForeColor = theme.TextPrimary;
            _lblEmpty.ForeColor = theme.TextSecondary;

            _pnlEditor.BackColor = theme.FormBg;
            _pnlDisplayNameBorder.BackColor = theme.CardBg;
            _txtDisplayName.BackColor = theme.CardBg;
            _txtDisplayName.ForeColor = theme.TextPrimary;
            _lblExeName.ForeColor = theme.Accent;
            _editorSeparator.BackColor = theme.Separator;

            foreach (var lbl in _sectionLabels)
                lbl.ForeColor = theme.TextSecondary;
            foreach (var lbl in _valueLabels)
                lbl.ForeColor = theme.TextSecondary;

            Invalidate(true);
        }

        #endregion

        #region UI Helpers

        private Label MakeSectionLabel(Control parent, string text, int x, int y)
        {
            var lbl = new Label
            {
                Text = text,
                Location = new Point(x, y),
                AutoSize = true,
                Font = _fontSection,
                ForeColor = ThemeManager.Current.TextSecondary,
                BackColor = Color.Transparent
            };
            parent.Controls.Add(lbl);
            _sectionLabels.Add(lbl);
            return lbl;
        }

        private Label MakeValueLabel(Control parent, string text)
        {
            var lbl = new Label
            {
                Text = text,
                AutoSize = true,
                Font = _fontBody,
                ForeColor = ThemeManager.Current.TextSecondary,
                BackColor = Color.Transparent
            };
            parent.Controls.Add(lbl);
            _valueLabels.Add(lbl);
            return lbl;
        }

        private static PredatorDropDown MakeComboIn(Panel parent, string[] items, int width)
        {
            var dd = new PredatorDropDown
            {
                Size = new Size(width, 34)
            };
            foreach (var item in items) dd.Items.Add(item);
            if (dd.Items.Count > 0) dd.SelectedIndex = 0;
            parent.Controls.Add(dd);
            return dd;
        }

        private static PredatorSlider MakeSliderIn(Panel parent, int min, int max, int val)
        {
            var slider = new PredatorSlider
            {
                Minimum = min,
                Maximum = max,
                Value = val
            };
            parent.Controls.Add(slider);
            return slider;
        }

        #endregion

        #region List Drawing

        private void LstProfiles_DrawItem(object? sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _displayedProfiles.Count) return;
            var theme = ThemeManager.Current;
            var profile = _displayedProfiles[e.Index];

            bool selected = (e.State & DrawItemState.Selected) != 0;
            bool isActive = !string.IsNullOrEmpty(_controller.ActiveGameExe) &&
                            string.Equals(_controller.ActiveGameExe, profile.ExecutableName, StringComparison.OrdinalIgnoreCase);

            using (var bgBrush = new SolidBrush(selected ? theme.CardActive : theme.CardBg))
                e.Graphics.FillRectangle(bgBrush, e.Bounds);

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            if (selected)
            {
                using var accentBrush = new SolidBrush(theme.Accent);
                e.Graphics.FillRectangle(accentBrush, e.Bounds.X, e.Bounds.Y + S(4), S(3), Math.Max(4, e.Bounds.Height - S(8)));
            }

            int rightPad = S(10);
            int badgeSpace = 0;
            if (isActive)
            {
                const string badgeText = "Active now";
                var badgeTextSize = TextRenderer.MeasureText(e.Graphics, badgeText, _fontSmallBold, Size.Empty, TextFormatFlags.NoPadding);
                int dotSize = S(6);
                int pillPadX = S(7);
                int pillH = S(18);
                int pillW = dotSize + S(5) + badgeTextSize.Width + pillPadX * 2;
                int pillX = e.Bounds.Right - rightPad - pillW;
                int pillY = e.Bounds.Y + (e.Bounds.Height - pillH) / 2;
                var pillRect = new Rectangle(pillX, pillY, pillW, pillH);

                using (var pillPath = RoundedRect(pillRect, pillH / 2))
                using (var pillBrush = new SolidBrush(Color.FromArgb(36, theme.Accent)))
                using (var pillPen = new Pen(Color.FromArgb(110, theme.Accent), 1f))
                {
                    e.Graphics.FillPath(pillBrush, pillPath);
                    e.Graphics.DrawPath(pillPen, pillPath);
                }

                int dotX = pillX + pillPadX;
                int dotY = pillY + (pillH - dotSize) / 2;
                using (var dotBrush = new SolidBrush(theme.Accent))
                    e.Graphics.FillEllipse(dotBrush, dotX, dotY, dotSize, dotSize);

                var badgeRect = new Rectangle(dotX + dotSize + S(4), pillY, badgeTextSize.Width + S(2), pillH);
                TextRenderer.DrawText(e.Graphics, badgeText, _fontSmallBold, badgeRect, theme.Accent,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

                badgeSpace = pillW + S(8);
            }

            int textX = e.Bounds.X + S(12);
            int textW = Math.Max(S(40), e.Bounds.Right - rightPad - badgeSpace - textX);
            string displayName = string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.ExecutableName : profile.DisplayName;

            var nameRect = new Rectangle(textX, e.Bounds.Y + S(5), textW, S(20));
            TextRenderer.DrawText(e.Graphics, displayName, (selected || isActive) ? _fontBodyBold : _fontBody,
                nameRect, selected ? theme.Accent : theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            var exeRect = new Rectangle(textX, e.Bounds.Y + S(24), textW, S(15));
            TextRenderer.DrawText(e.Graphics, profile.ExecutableName, _fontSmall,
                exeRect, theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            using var sepPen = new Pen(theme.Separator, 1f);
            e.Graphics.DrawLine(sepPen, e.Bounds.X + S(8), e.Bounds.Bottom - 1, e.Bounds.Right - S(8), e.Bounds.Bottom - 1);
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            int d = Math.Max(2, radius * 2);
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        #endregion

        #region Populate & Select

        private void PopulateList()
        {
            _displayedProfiles.Clear();
            _lstProfiles.Items.Clear();
            foreach (var p in _controller.Profiles)
            {
                _displayedProfiles.Add(p);
                _lstProfiles.Items.Add(string.IsNullOrEmpty(p.DisplayName) ? p.ExecutableName : p.DisplayName);
            }
        }

        private void UpdateEmptyStateVisibility()
        {
            bool hasEditor = _editingProfile != null && _pnlEditor.Visible;
            _pnlEmpty.Visible = !hasEditor;
        }

        private void LstProfiles_SelectedIndexChanged(object? sender, EventArgs e)
        {
            if (_suppressSelectionChanged) return;

            int idx = _lstProfiles.SelectedIndex;
            if (idx >= 0 && idx < _displayedProfiles.Count &&
                _editingProfile != null &&
                string.Equals(_displayedProfiles[idx].ExecutableName, _editingProfile.ExecutableName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!ConfirmLeaveDirtyProfile())
            {
                if (_editingProfile != null)
                {
                    int restoreIdx = _displayedProfiles.FindIndex(p =>
                        string.Equals(p.ExecutableName, _editingProfile.ExecutableName, StringComparison.OrdinalIgnoreCase));
                    _suppressSelectionChanged = true;
                    try { _lstProfiles.SelectedIndex = restoreIdx; }
                    finally { _suppressSelectionChanged = false; }
                }
                return;
            }

            if (idx < 0 || idx >= _displayedProfiles.Count)
            {
                _pnlEditor.Visible = false;
                _editingProfile = null;
                _isDirty = false;
                UpdateEmptyStateVisibility();
                return;
            }

            _editingProfile = _displayedProfiles[idx];
            LoadProfileToEditor(_editingProfile);
            _pnlEditor.Visible = true;
            UpdateEmptyStateVisibility();
        }

        private bool ConfirmLeaveDirtyProfile()
        {
            if (!_isDirty || _editingProfile == null) return true;

            string label = string.IsNullOrWhiteSpace(_editingProfile.DisplayName)
                ? _editingProfile.ExecutableName
                : _editingProfile.DisplayName;

            var res = MessageBox.Show(this,
                $"Save changes to \"{label}\" before switching?",
                "Unsaved Changes",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);

            if (res == DialogResult.Cancel) return false;
            if (res == DialogResult.Yes)
                SaveCurrentProfile(showFeedback: false);
            else
                _isDirty = false;

            return true;
        }

        private void LoadProfileToEditor(GameProfile p)
        {
            _isLoadingProfile = true;
            try
            {
                ResetSaveFeedback();

                _txtDisplayName.Text = string.IsNullOrEmpty(p.DisplayName)
                    ? Path.GetFileNameWithoutExtension(p.ExecutableName)
                    : p.DisplayName;
                _lblExeName.Text = p.ExecutableName;

                PopulateModeCombo(_cboPower, PowerModeNames, Array.IndexOf(PowerModeValues, p.PowerMode));
                PopulateModeCombo(_cboFan, FanModeNames, Array.IndexOf(FanModeValues, p.FanMode));

                _trkCpuFan.Minimum = _cpuFanMin;
                _trkCpuFan.Maximum = _cpuFanMax;
                _trkCpuFan.Value = p.CpuFanSpeed >= 10
                    ? Math.Clamp(p.CpuFanSpeed, _cpuFanMin, _cpuFanMax)
                    : Math.Clamp(50, _cpuFanMin, _cpuFanMax);

                _trkGpuFan.Minimum = _gpuFanMin;
                _trkGpuFan.Maximum = _gpuFanMax;
                _trkGpuFan.Value = p.GpuFanSpeed >= 10
                    ? Math.Clamp(p.GpuFanSpeed, _gpuFanMin, _gpuFanMax)
                    : Math.Clamp(50, _gpuFanMin, _gpuFanMax);

                _lblCpuFanHdr.Text = $"CPU FAN: {_trkCpuFan.Value}%";
                _lblGpuFanHdr.Text = $"GPU FAN: {_trkGpuFan.Value}%";

                if (p.RefreshRate <= 0) _cboRefresh.SelectedIndex = 0;
                else if (p.RefreshRate <= 60 || _maxHz <= 60) _cboRefresh.SelectedIndex = 1;
                else _cboRefresh.SelectedIndex = 2;

                if (p.LcdOverdrive < 0) _cboLcdOverdrive.SelectedIndex = 0;
                else if (p.LcdOverdrive == 1) _cboLcdOverdrive.SelectedIndex = 1;
                else _cboLcdOverdrive.SelectedIndex = 2;

                if (p.LockWinKey < 0) _cboWinKey.SelectedIndex = 0;
                else if (p.LockWinKey == 1) _cboWinKey.SelectedIndex = 1;
                else _cboWinKey.SelectedIndex = 2;

                if (p.BatteryLimit < 0) _cboBattery.SelectedIndex = 0;
                else if (p.BatteryLimit == 0) _cboBattery.SelectedIndex = 1;
                else _cboBattery.SelectedIndex = 2;

                int rgbIdx = Array.IndexOf(_rgbValues, p.RgbMode);
                PopulateModeCombo(_cboRgbMode, RgbModeNames, rgbIdx);

                RefreshRgbProfilesCombo(p.RgbProfileName);

                _trkBrightness.Value = p.RgbBrightness >= 0 ? Math.Clamp(p.RgbBrightness, 0, 100) : 100;
                _lblBrightVal.Text = $"{_trkBrightness.Value}%";
                _trkSpeed.Value = p.RgbSpeed >= 0 ? Math.Clamp(p.RgbSpeed, 1, 100) : 50;
                _lblSpeedVal.Text = $"{_trkSpeed.Value}%";

                int r = p.RgbR >= 0 ? Math.Clamp(p.RgbR, 0, 255) : 0;
                int g = p.RgbG >= 0 ? Math.Clamp(p.RgbG, 0, 255) : 200;
                int b = p.RgbB >= 0 ? Math.Clamp(p.RgbB, 0, 255) : 160;
                _selectedColor = Color.FromArgb(r, g, b);
                _btnColorPick.Invalidate();

                ReflowEditorLayout();
                _isDirty = false;
            }
            finally
            {
                _isLoadingProfile = false;
            }
        }

        private static void PopulateModeCombo(PredatorDropDown combo, string[] baseItems, int matchIndex)
        {
            combo.SelectedIndex = -1;
            combo.Items.Clear();
            foreach (var item in baseItems) combo.Items.Add(item);

            if (matchIndex >= 0 && matchIndex < baseItems.Length)
            {
                combo.SelectedIndex = matchIndex;
            }
            else
            {
                combo.Items.Add(UnavailableFallbackText);
                combo.SelectedIndex = combo.Items.Count - 1;
            }
        }

        private void RefreshRgbProfilesCombo(string? selectedProfileName)
        {
            _cboRgbProfile.SelectedIndex = -1;
            _cboRgbProfile.Items.Clear();
            _cboRgbProfile.Items.Add(CustomSingleColorText);

            var profiles = RgbProfileManager.LoadProfiles();
            int matchIdx = 0;
            for (int i = 0; i < profiles.Count; i++)
            {
                string name = profiles[i].Name;
                _cboRgbProfile.Items.Add(name);
                if (!string.IsNullOrWhiteSpace(selectedProfileName) &&
                    string.Equals(name, selectedProfileName, StringComparison.OrdinalIgnoreCase))
                {
                    matchIdx = i + 1;
                }
            }

            _cboRgbProfile.SelectedIndex = matchIdx;
        }

        private GameProfile EditorToProfile()
        {
            string exeName = _editingProfile?.ExecutableName ?? "";
            string trimmedName = _txtDisplayName.Text.Trim();
            string displayName = string.IsNullOrEmpty(trimmedName)
                ? Path.GetFileNameWithoutExtension(exeName)
                : trimmedName;

            var p = new GameProfile
            {
                ExecutableName = exeName,
                DisplayName = displayName,
                PowerMode = _cboPower.SelectedIndex >= 0 && _cboPower.SelectedIndex < PowerModeValues.Length
                    ? PowerModeValues[_cboPower.SelectedIndex]
                    : _editingProfile?.PowerMode ?? GameProfile.DontChangeMode,
                FanMode = _cboFan.SelectedIndex >= 0 && _cboFan.SelectedIndex < FanModeValues.Length
                    ? FanModeValues[_cboFan.SelectedIndex]
                    : _editingProfile?.FanMode ?? GameProfile.DontChangeMode,
                CpuFanSpeed = IsCustomFanSelected() ? _trkCpuFan.Value : (_editingProfile?.CpuFanSpeed ?? -1),
                GpuFanSpeed = IsCustomFanSelected() ? _trkGpuFan.Value : (_editingProfile?.GpuFanSpeed ?? -1),
            };

            p.RefreshRate = _cboRefresh.SelectedIndex switch
            {
                1 => 60,
                2 => _maxHz,
                _ => -1
            };

            p.LcdOverdrive = _capabilities.SupportsLcdOverdrive
                ? _cboLcdOverdrive.SelectedIndex switch { 1 => 1, 2 => 0, _ => -1 }
                : (_editingProfile?.LcdOverdrive ?? -1);

            p.LockWinKey = _cboWinKey.SelectedIndex switch
            {
                1 => 1,
                2 => 0,
                _ => -1
            };

            p.BatteryLimit = _capabilities.SupportsBatteryControl
                ? _cboBattery.SelectedIndex switch { 1 => 0, 2 => 1, _ => -1 }
                : (_editingProfile?.BatteryLimit ?? -1);

            if (_supportsRgb)
            {
                int rgbMode = _cboRgbMode.SelectedIndex >= 0 && _cboRgbMode.SelectedIndex < _rgbValues.Length
                    ? _rgbValues[_cboRgbMode.SelectedIndex]
                    : (_editingProfile?.RgbMode ?? -1);
                p.RgbMode = rgbMode;

                bool usesSavedProfile = rgbMode == 0 && _cboRgbProfile.SelectedIndex > 0;
                p.RgbProfileName = usesSavedProfile ? _cboRgbProfile.SelectedText : "";

                bool hasBrightness = rgbMode >= 0 && rgbMode != 8 && _capabilities.Keyboard.SupportsBrightness;
                bool hasSpeed = rgbMode is >= 1 and <= 7 && _capabilities.Keyboard.SupportsEffectSpeed;
                bool hasSingleColor = rgbMode == 0 ? !usesSavedProfile : rgbMode is 1 or 4 or 6 or 7;

                p.RgbBrightness = hasBrightness ? _trkBrightness.Value : -1;
                p.RgbSpeed = hasSpeed ? _trkSpeed.Value : -1;
                p.RgbR = hasSingleColor ? _selectedColor.R : -1;
                p.RgbG = hasSingleColor ? _selectedColor.G : -1;
                p.RgbB = hasSingleColor ? _selectedColor.B : -1;
            }
            else
            {
                p.RgbMode = _editingProfile?.RgbMode ?? -1;
                p.RgbProfileName = _editingProfile?.RgbProfileName ?? "";
                p.RgbBrightness = _editingProfile?.RgbBrightness ?? -1;
                p.RgbSpeed = _editingProfile?.RgbSpeed ?? -1;
                p.RgbR = _editingProfile?.RgbR ?? -1;
                p.RgbG = _editingProfile?.RgbG ?? -1;
                p.RgbB = _editingProfile?.RgbB ?? -1;
            }

            return p;
        }

        private void MarkDirty()
        {
            if (_isLoadingProfile || _editingProfile == null) return;
            _isDirty = true;
            ResetSaveFeedback();
        }

        #endregion

        #region Actions

        private void BtnAdd_Click(object? sender, EventArgs e)
        {
            if (!ConfirmLeaveDirtyProfile()) return;
            try
            {
                using var ofd = new OpenFileDialog
                {
                    Title = "Select an Application",
                    Filter = "Executables (*.exe)|*.exe",
                    CheckFileExists = true
                };

                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    string exeName = Path.GetFileName(ofd.FileName);
                    string displayName = Path.GetFileNameWithoutExtension(ofd.FileName);
                    TryAddProfile(exeName, displayName);
                }
            }
            catch
            {
                MessageBox.Show(this,
                    "Could not browse to that location.\n\nYou can find the process name in Task Manager while the game is running, and use 'Pick Running App' to add it.",
                    "Browse Failed", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void BtnPickRunning_Click(object? sender, EventArgs e)
        {
            if (!ConfirmLeaveDirtyProfile()) return;

            IReadOnlyList<RunningAppInfo> allRunning;
            try
            {
                allRunning = GameSyncController.ListRunningApps();
            }
            catch
            {
                allRunning = Array.Empty<RunningAppInfo>();
            }

            if (allRunning.Count == 0)
            {
                MessageBox.Show(this, "No running apps found.", "Pick Running App",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var configuredExes = new HashSet<string>(
                _controller.Profiles.Select(p => p.ExecutableName),
                StringComparer.OrdinalIgnoreCase);

            var candidates = allRunning
                .Where(a => !string.IsNullOrWhiteSpace(a.ExeName) && !configuredExes.Contains(a.ExeName))
                .ToList();

            if (candidates.Count == 0)
            {
                MessageBox.Show(this, "All currently detected running apps are already configured in Game Sync.",
                    "Pick Running App", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var picked = ShowRunningAppPickerDialog(candidates);
            if (picked != null)
            {
                string displayName = !string.IsNullOrWhiteSpace(picked.Title)
                    ? picked.Title.Trim()
                    : Path.GetFileNameWithoutExtension(picked.ExeName);
                TryAddProfile(picked.ExeName, displayName);
            }
        }

        private RunningAppInfo? ShowRunningAppPickerDialog(List<RunningAppInfo> candidates)
        {
            var theme = ThemeManager.Current;
            var workArea = Screen.FromControl(this).WorkingArea;

            int dlgW = Math.Min(S(420), Math.Max(S(300), workArea.Width - S(40)));
            int dlgH = Math.Min(S(500), Math.Max(S(320), workArea.Height - S(40)));
            int pad = S(14);
            int titleH = S(40);
            int searchH = S(32);
            int btnH = S(36);

            using var titleFont = new Font("Segoe UI", 10f, FontStyle.Bold);
            using var bodyFont = new Font("Segoe UI", 9.25f);
            using var dlgCloseFont = new Font("Arial", 11f);

            using var dlg = new PickerDialogForm
            {
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(dlgW, dlgH),
                BackColor = theme.FormBg,
                ForeColor = theme.TextPrimary,
                ShowInTaskbar = false,
                KeyPreview = true
            };

            bool dragging = false;
            Point dragStart = Point.Empty;

            var pnlTitle = new Panel { Dock = DockStyle.Top, Height = titleH, BackColor = theme.TitleBarBg };
            MouseEventHandler onMove = (s, ev) =>
            {
                if (dragging)
                    dlg.Location = new Point(dlg.Left + ev.X - dragStart.X, dlg.Top + ev.Y - dragStart.Y);
            };
            MouseEventHandler onUp = (s, ev) => dragging = false;
            MouseEventHandler onDown = (s, ev) =>
            {
                if (ev.Button == MouseButtons.Left) { dragging = true; dragStart = ev.Location; }
            };
            pnlTitle.MouseDown += onDown;
            pnlTitle.MouseMove += onMove;
            pnlTitle.MouseUp += onUp;
            dlg.Controls.Add(pnlTitle);

            var lblTitle = new Label
            {
                Text = "⚡  Pick a Running App",
                Font = titleFont,
                ForeColor = theme.TextPrimary,
                AutoSize = true,
                Location = new Point(pad, S(10)),
                BackColor = Color.Transparent
            };
            lblTitle.MouseDown += onDown;
            lblTitle.MouseMove += onMove;
            lblTitle.MouseUp += onUp;
            pnlTitle.Controls.Add(lblTitle);

            var lblClose = new Label
            {
                Text = "●",
                ForeColor = Color.FromArgb(255, 95, 86),
                Font = dlgCloseFont,
                AutoSize = true,
                Cursor = Cursors.Hand,
                BackColor = Color.Transparent
            };
            lblClose.Location = new Point(dlgW - pad - lblClose.PreferredWidth, S(9));
            lblClose.MouseEnter += (s, ev) => lblClose.ForeColor = Color.FromArgb(255, 125, 115);
            lblClose.MouseLeave += (s, ev) => lblClose.ForeColor = Color.FromArgb(255, 95, 86);
            lblClose.Click += (s, ev) => dlg.Close();
            pnlTitle.Controls.Add(lblClose);

            pnlTitle.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = theme.Separator });

            dlg.Paint += (s, pe) =>
            {
                using var pen = new Pen(theme.Border, 1f);
                pe.Graphics.DrawRectangle(pen, 0, 0, dlg.Width - 1, dlg.Height - 1);
            };

            int innerW = dlgW - pad * 2;
            int searchTop = titleH + pad;
            var pnlSearch = new Panel
            {
                Location = new Point(pad, searchTop),
                Size = new Size(innerW, searchH),
                Padding = new Padding(S(8), S(5), S(8), S(5)),
                BackColor = theme.CardBg
            };
            pnlSearch.Paint += (s, pe) =>
            {
                using var pen = new Pen(theme.Border, 1f);
                pe.Graphics.DrawRectangle(pen, 0, 0, pnlSearch.Width - 1, pnlSearch.Height - 1);
            };
            dlg.Controls.Add(pnlSearch);

            var txtSearch = new TextBox
            {
                Dock = DockStyle.Fill,
                BackColor = theme.CardBg,
                ForeColor = theme.TextPrimary,
                Font = bodyFont,
                BorderStyle = BorderStyle.None,
                PlaceholderText = "Search by app title or executable..."
            };
            pnlSearch.Controls.Add(txtSearch);

            int listTop = pnlSearch.Bottom + S(10);
            int listH = Math.Max(S(120), dlgH - listTop - pad - btnH - S(10));

            var pnlListWrap = new Panel
            {
                Location = new Point(pad, listTop),
                Size = new Size(innerW, listH),
                Padding = new Padding(1),
                BackColor = theme.Border
            };
            dlg.Controls.Add(pnlListWrap);

            var lstProcs = new ListBox
            {
                Dock = DockStyle.Fill,
                BackColor = theme.CardBg,
                ForeColor = theme.TextPrimary,
                Font = bodyFont,
                BorderStyle = BorderStyle.None,
                IntegralHeight = false,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = S(36),
                SelectionMode = SelectionMode.One
            };
            pnlListWrap.Controls.Add(lstProcs);

            var filteredItems = new List<RunningAppInfo>();

            string FormatItem(RunningAppInfo app) =>
                string.IsNullOrWhiteSpace(app.Title)
                    ? app.ExeName
                    : $"{app.Title}  ·  {app.ExeName}";

            lstProcs.DrawItem += (s, pe) =>
            {
                if (pe.Index < 0 || pe.Index >= filteredItems.Count) return;
                bool selected = (pe.State & DrawItemState.Selected) != 0;
                var app = filteredItems[pe.Index];

                using (var bg = new SolidBrush(selected ? theme.CardActive : theme.CardBg))
                    pe.Graphics.FillRectangle(bg, pe.Bounds);

                if (selected)
                {
                    using var bar = new SolidBrush(theme.Accent);
                    pe.Graphics.FillRectangle(bar, pe.Bounds.X, pe.Bounds.Y + S(4), S(3), Math.Max(4, pe.Bounds.Height - S(8)));
                }

                string line = FormatItem(app);
                var rect = new Rectangle(pe.Bounds.X + S(10), pe.Bounds.Y, Math.Max(S(40), pe.Bounds.Width - S(16)), pe.Bounds.Height);
                TextRenderer.DrawText(pe.Graphics, line, bodyFont, rect,
                    selected ? theme.Accent : theme.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

                using var sepPen = new Pen(theme.Separator, 1f);
                pe.Graphics.DrawLine(sepPen, pe.Bounds.X + S(6), pe.Bounds.Bottom - 1, pe.Bounds.Right - S(6), pe.Bounds.Bottom - 1);
            };

            void RefreshList(string filter)
            {
                lstProcs.BeginUpdate();
                lstProcs.Items.Clear();
                filteredItems.Clear();

                IEnumerable<RunningAppInfo> query = candidates;
                if (!string.IsNullOrWhiteSpace(filter))
                {
                    string f = filter.Trim();
                    query = query.Where(a =>
                        a.ExeName.Contains(f, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrWhiteSpace(a.Title) && a.Title.Contains(f, StringComparison.OrdinalIgnoreCase)));
                }

                foreach (var app in query)
                {
                    filteredItems.Add(app);
                    lstProcs.Items.Add(FormatItem(app));
                }

                if (lstProcs.Items.Count > 0)
                    lstProcs.SelectedIndex = 0;

                lstProcs.EndUpdate();
            }

            RefreshList("");
            txtSearch.TextChanged += (s, ev) => RefreshList(txtSearch.Text);

            var btnAddSelected = new PredatorButton
            {
                Text = "Add Selected",
                Location = new Point(pad, pnlListWrap.Bottom + S(10)),
                Size = new Size(innerW, btnH)
            };
            dlg.Controls.Add(btnAddSelected);

            RunningAppInfo? picked = null;
            void DoAdd()
            {
                int idx = lstProcs.SelectedIndex;
                if (idx >= 0 && idx < filteredItems.Count)
                {
                    picked = filteredItems[idx];
                    dlg.DialogResult = DialogResult.OK;
                    dlg.Close();
                }
            }

            btnAddSelected.Click += (s, ev) => DoAdd();
            lstProcs.DoubleClick += (s, ev) => DoAdd();
            txtSearch.KeyDown += (s, ke) =>
            {
                if (ke.KeyCode == Keys.Down && lstProcs.Items.Count > 0)
                {
                    lstProcs.Focus();
                    ke.Handled = true;
                }
                else if (ke.KeyCode == Keys.Enter && lstProcs.Items.Count > 0)
                {
                    ke.SuppressKeyPress = true;
                    DoAdd();
                }
                else if (ke.KeyCode == Keys.Escape)
                {
                    dlg.Close();
                }
            };
            lstProcs.KeyDown += (s, ke) =>
            {
                if (ke.KeyCode == Keys.Enter) { ke.SuppressKeyPress = true; DoAdd(); }
                else if (ke.KeyCode == Keys.Escape) { dlg.Close(); }
            };

            dlg.Load += (s, ev) =>
            {
                int x = Left + (Width - dlg.Width) / 2;
                int y = Top + (Height - dlg.Height) / 2;
                x = Math.Clamp(x, workArea.Left, Math.Max(workArea.Left, workArea.Right - dlg.Width));
                y = Math.Clamp(y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - dlg.Height));
                dlg.Location = new Point(x, y);
            };

            return dlg.ShowDialog(this) == DialogResult.OK ? picked : null;
        }

        private void TryAddProfile(string exeName, string displayName)
        {
            foreach (var existing in _controller.Profiles)
            {
                if (existing.ExecutableName.Equals(exeName, StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this, $"\"{exeName}\" is already configured.", "Duplicate",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
            }

            var profile = new GameProfile
            {
                ExecutableName = exeName,
                DisplayName = displayName,
                PowerMode = GameProfile.DontChangeMode,
                FanMode = GameProfile.DontChangeMode,
                CpuFanSpeed = -1,
                GpuFanSpeed = -1,
                RefreshRate = -1,
                BatteryLimit = -1,
                RgbMode = -1,
                RgbProfileName = "",
                RgbBrightness = -1,
                RgbSpeed = -1,
                RgbR = -1,
                RgbG = -1,
                RgbB = -1,
                LockWinKey = -1,
                LcdOverdrive = -1
            };

            _controller.AddProfile(profile);
            _isDirty = false;
            PopulateList();

            int newIdx = _displayedProfiles.FindIndex(p =>
                string.Equals(p.ExecutableName, exeName, StringComparison.OrdinalIgnoreCase));
            if (newIdx >= 0)
                _lstProfiles.SelectedIndex = newIdx;
        }

        private void BtnSave_Click(object? sender, EventArgs e)
        {
            SaveCurrentProfile(showFeedback: true);
        }

        private void SaveCurrentProfile(bool showFeedback)
        {
            if (_editingProfile == null) return;

            var updated = EditorToProfile();
            _controller.UpdateProfile(updated);
            _editingProfile = updated;
            _isDirty = false;

            _suppressSelectionChanged = true;
            try
            {
                PopulateList();
                int idx = _displayedProfiles.FindIndex(p =>
                    string.Equals(p.ExecutableName, updated.ExecutableName, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0 && idx < _lstProfiles.Items.Count)
                    _lstProfiles.SelectedIndex = idx;
            }
            finally
            {
                _suppressSelectionChanged = false;
            }

            if (showFeedback)
                ShowSaveFeedback();
        }

        private void ShowSaveFeedback()
        {
            if (_saveFeedbackTimer == null)
            {
                _saveFeedbackTimer = new System.Windows.Forms.Timer { Interval = 1600 };
                _saveFeedbackTimer.Tick += (s, e) => ResetSaveFeedback();
            }

            _saveFeedbackTimer.Stop();
            _btnSave.IsActive = true;
            _btnSave.Text = "Saved ✓";
            _saveFeedbackTimer.Start();
        }

        private void ResetSaveFeedback()
        {
            _saveFeedbackTimer?.Stop();
            if (_btnSave != null && !_btnSave.IsDisposed)
            {
                _btnSave.IsActive = false;
                _btnSave.Text = DefaultSaveButtonText;
            }
        }

        private void BtnRemove_Click(object? sender, EventArgs e)
        {
            if (_editingProfile == null) return;

            var result = MessageBox.Show(this,
                $"Remove \"{_editingProfile.ExecutableName}\" from Game Sync?",
                "Confirm Remove", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);

            if (result == DialogResult.Yes)
            {
                _controller.RemoveProfile(_editingProfile.ExecutableName);
                _editingProfile = null;
                _isDirty = false;
                ResetSaveFeedback();
                _pnlEditor.Visible = false;
                _suppressSelectionChanged = true;
                try
                {
                    PopulateList();
                    _lstProfiles.SelectedIndex = -1;
                }
                finally
                {
                    _suppressSelectionChanged = false;
                }
                UpdateEmptyStateVisibility();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ThemeManager.ThemeChanged -= _themeChangedHandler;

                if (_saveFeedbackTimer != null)
                {
                    _saveFeedbackTimer.Stop();
                    _saveFeedbackTimer.Dispose();
                    _saveFeedbackTimer = null;
                }

                _colorPicker.Dispose();

                _ownedIcon?.Dispose();
                _ownedIcon = null;

                foreach (var font in _ownedFonts)
                    font.Dispose();
                _ownedFonts.Clear();
            }
            base.Dispose(disposing);
        }

        private sealed class PickerDialogForm : Form
        {
            public PickerDialogForm() { DoubleBuffered = true; }
        }

        #endregion
    }
}

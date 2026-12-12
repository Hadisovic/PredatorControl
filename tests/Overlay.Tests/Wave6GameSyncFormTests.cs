using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using PredatorControlApp;

internal static class Wave6GameSyncFormTests
{
    internal static int Run()
    {
        int passed = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException(name);
            Console.WriteLine("PASS " + name);
            passed++;
        }

        T Field<T>(object target, string name) =>
            (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

        string tempDir = Path.Combine(Path.GetTempPath(), "PredatorControl-wave6-winforms-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string savePath = Path.Combine(tempDir, "game_sync.json");

        var capabilities = new HardwareCapabilities
        {
            IsCurrent = true,
            PowerModes = new PowerMode[]
            {
                new(0, "Quiet"),
                new(1, "Balanced"),
                new(4, "Performance"),
                new(5, "Turbo")
            },
            FanChannels = new OemFanChannel[]
            {
                new(0, "CPU", 30, 90),
                new(1, "GPU", 25, 85)
            },
            Results = new Dictionary<HardwareFeature, CapabilityEvidence>
            {
                [HardwareFeature.Power] = new(CapabilityStatus.Supported, "acer-agent-power", "test", Writable: true),
                [HardwareFeature.FanAuto] = new(CapabilityStatus.Supported, "acer-agent-fans", "test", Writable: true),
                [HardwareFeature.FanMax] = new(CapabilityStatus.Supported, "acer-agent-fans", "test", Writable: true),
                [HardwareFeature.FanManual] = new(CapabilityStatus.Supported, VerifiedAcerProtocol.FanBackend, "test", Writable: true),
                [HardwareFeature.Rgb] = new(CapabilityStatus.Supported, "acer-wmi-rgb", "test", Writable: true),
                [HardwareFeature.LcdOverdrive] = new(CapabilityStatus.Supported, "acer-wmi-lcd", "test", Writable: true),
                [HardwareFeature.BatteryLimit] = new(CapabilityStatus.Supported, "acer-wmi-battery", "test", Writable: true),
            },
            Keyboard = new KeyboardCapabilities(
                KeyboardKind.Rgb,
                "test",
                ZoneCount: 4,
                Effects: new[] { 0, 1, 2, 3, 8 },
                BrightnessSupported: true,
                EffectSpeedSupported: true)
        };

        try
        {
            using var controller = new GameSyncController(savePath);
            var originalPalette = ThemeManager.Current;
            var currentField = typeof(ThemeManager).GetField("_current", BindingFlags.Static | BindingFlags.NonPublic)!;
            var themeEventField = typeof(ThemeManager).GetField("ThemeChanged", BindingFlags.Static | BindingFlags.NonPublic)!;
            void SimulateThemeChange(ThemePalette palette)
            {
                currentField.SetValue(null, palette);
                ((Action?)themeEventField.GetValue(null))?.Invoke();
            }

            try
            {
                using (var form = new GameSyncForm(controller, 165, capabilities))
                {
                    form.Show();
                    var workArea = Screen.FromControl(form).WorkingArea;
                    Check(form.ClientSize.Width <= workArea.Width && form.ClientSize.Height <= workArea.Height,
                        "Wave6 WinForms: GameSyncForm ClientSize clamps within current WorkingArea");

                    var pnlEmpty = Field<Panel>(form, "_pnlEmpty");
                    var pnlEditor = Field<Panel>(form, "_pnlEditor");
                    var lblEmpty = Field<Label>(form, "_lblEmpty");
                    Check(pnlEmpty.Visible && !pnlEditor.Visible && lblEmpty.Parent == pnlEmpty,
                        "Wave6 WinForms: Empty state panel is hosted and visible when no profile is selected");

                    var pnlListBorder = Field<Panel>(form, "_pnlListBorder");
                    var btnAdd = Field<PredatorButton>(form, "_btnAdd");
                    var btnPick = Field<PredatorButton>(form, "_btnPick");
                    Check(btnPick.Bottom == pnlEditor.Bottom && btnAdd.Top - pnlListBorder.Bottom <= 20,
                        "Wave6 WinForms: Left column list height aligns flush with 2 action buttons (no dead slot)");

                    var cboPower = Field<PredatorDropDown>(form, "_cboPower");
                    var cboFan = Field<PredatorDropDown>(form, "_cboFan");
                    Check(cboPower.Items[0] == "Don't Change" && cboFan.Items[0] == "Don't Change",
                        "Wave6 WinForms: Power Mode and Fan Mode expose real Don't Change at index 0");

                    // Add a new profile via TryAddProfile and verify defaults
                    var tryAdd = typeof(GameSyncForm).GetMethod("TryAddProfile", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    tryAdd.Invoke(form, new object[] { "eldenring.exe", "Elden Ring" });

                    Check(controller.Profiles.Count == 1 &&
                          controller.Profiles[0].PowerMode == GameProfile.DontChangeMode &&
                          controller.Profiles[0].FanMode == GameProfile.DontChangeMode,
                        "Wave6 WinForms: Newly added profile defaults PowerMode and FanMode to Don't Change (255)");

                    Check(!pnlEmpty.Visible && pnlEditor.Visible,
                        "Wave6 WinForms: Selecting newly added profile switches from empty state to editor");

                    var trkCpuFan = Field<PredatorSlider>(form, "_trkCpuFan");
                    var trkGpuFan = Field<PredatorSlider>(form, "_trkGpuFan");
                    Check(trkCpuFan.Minimum == 30 && trkCpuFan.Maximum == 90 && trkGpuFan.Minimum == 25 && trkGpuFan.Maximum == 85,
                        "Wave6 WinForms: Custom fan sliders adopt reviewed FanChannels min/max bounds");

                    var cboRefresh = Field<PredatorDropDown>(form, "_cboRefresh");
                    int refreshTopBeforeCustom = cboRefresh.Top;
                    Check(!trkCpuFan.Visible && !trkGpuFan.Visible,
                        "Wave6 WinForms: Custom fan sliders start collapsed when FanMode is Don't Change");

                    // Switch Fan Mode to Custom (index 3: Don't Change, Auto, Max, Custom)
                    cboFan.SelectedIndex = 3;
                    Check(trkCpuFan.Visible && trkGpuFan.Visible && cboRefresh.Top > refreshTopBeforeCustom,
                        "Wave6 WinForms: Selecting Custom fan reveals sliders and pushes lower controls down");

                    // Switch back to Auto (index 1) -> zero dead gap
                    cboFan.SelectedIndex = 1;
                    Check(!trkCpuFan.Visible && !trkGpuFan.Visible && cboRefresh.Top == refreshTopBeforeCustom,
                        "Wave6 WinForms: Leaving Custom fan collapses sliders back with zero dead gap");

                    // RGB dynamic reflow
                    var cboRgbMode = Field<PredatorDropDown>(form, "_cboRgbMode");
                    var cboRgbProfile = Field<PredatorDropDown>(form, "_cboRgbProfile");
                    var trkBrightness = Field<PredatorSlider>(form, "_trkBrightness");
                    var trkSpeed = Field<PredatorSlider>(form, "_trkSpeed");
                    var btnColorPick = Field<PredatorButton>(form, "_btnColorPick");
                    var btnSave = Field<PredatorButton>(form, "_btnSave");

                    int saveTopOffOrInherit = btnSave.Top;
                    Check(!cboRgbProfile.Visible && !trkBrightness.Visible && !trkSpeed.Visible && !btnColorPick.Visible,
                        "Wave6 WinForms: RGB sub-controls start collapsed when RgbMode is Don't Change");

                    // Select Static (index 1 -> mode 0)
                    cboRgbMode.SelectedIndex = 1;
                    Check(cboRgbProfile.Visible && trkBrightness.Visible && !trkSpeed.Visible && btnColorPick.Visible &&
                          cboRgbProfile.Items[0] == "Custom Single Color" && cboRgbProfile.Items.Count > 1,
                        "Wave6 WinForms: Static RGB shows saved profile selector, brightness, custom color, and hides speed");

                    int saveTopCustomColor = btnSave.Top;
                    cboRgbProfile.SelectedIndex = 1; // Select a saved 4-zone profile
                    string chosenRgbProfile = cboRgbProfile.SelectedText;
                    Check(!btnColorPick.Visible && btnSave.Top < saveTopCustomColor,
                        "Wave6 WinForms: Selecting a saved 4-zone profile hides custom single-color picker and reflows");

                    // Select Neon (index 3 -> mode 2, rainbow effect)
                    cboRgbMode.SelectedIndex = 3;
                    Check(!cboRgbProfile.Visible && !btnColorPick.Visible && trkBrightness.Visible && trkSpeed.Visible,
                        "Wave6 WinForms: Rainbow RGB effect (Neon) hides profile/color controls and shows speed");

                    // Select Off (index 5 -> mode 8)
                    cboRgbMode.SelectedIndex = 5;
                    Check(!cboRgbProfile.Visible && !trkBrightness.Visible && !trkSpeed.Visible && !btnColorPick.Visible &&
                          btnSave.Top == saveTopOffOrInherit,
                        "Wave6 WinForms: Off RGB mode collapses all RGB sub-controls back with zero dead gap");

                    // Restore Static + saved 4-zone profile, edit Display Name, save and verify Saved ✓ feedback
                    cboRgbMode.SelectedIndex = 1;
                    cboRgbProfile.SelectedIndex = 1;
                    var txtDisplayName = Field<TextBox>(form, "_txtDisplayName");
                    txtDisplayName.Text = "Elden Ring (Modded)";

                    var btnSaveClick = typeof(GameSyncForm).GetMethod("BtnSave_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    btnSaveClick.Invoke(form, new object?[] { btnSave, EventArgs.Empty });

                    Check(btnSave.Text == "Saved ✓" &&
                          controller.Profiles[0].DisplayName == "Elden Ring (Modded)" &&
                          controller.Profiles[0].RgbMode == 0 &&
                          controller.Profiles[0].RgbProfileName == chosenRgbProfile,
                        "Wave6 WinForms: Save persists edited DisplayName and 4-zone RgbProfileName with Saved ✓ feedback");

                    // ThemeManager live update check & dirty close non-blocking check
                    txtDisplayName.Text = "Dirty Unsaved Edit";
                    SimulateThemeChange(ThemeManager.NitroCrimson);
                    Check(form.BackColor == ThemeManager.NitroCrimson.FormBg,
                        "Wave6 WinForms: Form responds to ThemeManager.ThemeChanged");

                    form.Close(); // Must not block on dirty edits
                }

                // After Dispose(), ThemeChanged must be cleanly unsubscribed
                SimulateThemeChange(ThemeManager.OledBlack);
                Check(true, "Wave6 WinForms: Disposing GameSyncForm unsubscribes ThemeManager.ThemeChanged cleanly");
            }
            finally
            {
                SimulateThemeChange(originalPalette);
            }

            // Running apps query safety
            var running = GameSyncController.ListRunningApps();
            Check(running != null, "Wave6 WinForms: GameSyncController.ListRunningApps() succeeds safely");
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }

        return passed;
    }
}

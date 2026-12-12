// ====================================================================================================
// PREDATOR CONTROL · OEM SERVICE NETWORK & NAMED PIPE IPC CLIENT
// File: src/AcerAgentClient.cs
//
// 📖 C++ / SYSTEMS DEVELOPER ROSETTA STONE:
// - C++ Equivalent : A native Winsock2 TCP client (`SOCKET` on `127.0.0.1:46933`) with Named Pipe fallback.
// - Subsystem Role : Dispatches hardware commands directly to Acer's background service (`AASSvc`).
// - Protocol Format: Binary frame: [4 Bytes Magic "ACER"] + [4 Bytes CMD_ID uint32] + [JSON Payload UTF-8].
//
// 🔄 C# -> C++ TYPE TRANSLATION REFERENCE:
// - TcpClient / NetworkStream        => SOCKET (Win32 Winsock API connect/send/recv)
// - NamedPipeClientStream            => CreateFile("\\\\.\\pipe\\...", GENERIC_READ | GENERIC_WRITE)
// - SemaphoreSlim(1, 1)              => std::mutex / CreateSemaphore(1, 1)
// - CancellationTokenSource          => std::atomic<bool> cancel_flag / event handle
// - Task<T>                          => std::future<T> running on worker thread pool
// ====================================================================================================

using System;
using System.Drawing;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace PredatorControlApp
{
    /// <summary>
    /// Lightweight, asynchronous IPC client for Acer OEM hardware services:
    /// - Primary: AcerAgentService TCP socket at 127.0.0.1:46933
    /// - Fallback: Named pipe \\.\pipe\predatorsense_agent_service_
    ///
    /// Dispatches hardware commands:
    /// - OPERATING_MODE: Quiet (0), Balanced (1), Performance (4), Turbo (5), Eco (6)
    /// - FAN_CONTROL: Auto (0), Max (1), Custom (2)
    /// - GPU_MODE: Optimus (0), Discrete (1), Auto (2)
    /// - LCD_OVERDRIVE: Enable (1), Disable (0)
    /// - BACKLIGHT_30S: Enable (1), Disable (0)
    /// - BOOT_SOUND: Enable (1), Disable (0)
    /// - WIN_KEY: Lock (1), Unlock (0)
    /// - COOL_BOOST: Enable (1), Disable (0)
    /// </summary>
    public static partial class AcerAgentClient
    {
        private const string Host = "127.0.0.1";
        private const int TcpPort = 46933;
        private static readonly string[] AgentPipes =
        {
            "predatorsense_agent_service_",
            "nitrosense_agent_service_"
        };
        private static readonly byte[] MagicBytes = Encoding.ASCII.GetBytes("ACER");

        public const uint CMD_INITIALIZATION = 0;
        public const uint CMD_GET_MONITOR_DATA = 10;
        public const uint CMD_GET_UPDATED_DATA = 20;
        public const uint CMD_GET_CONNECTED_DEVICE = 30;
        public const uint CMD_SET_DEVICE_DATA = 100;

        public const int GPU_MODE_OPTIMUS = 0;
        public const int GPU_MODE_DISCRETE = 1;
        public const int GPU_MODE_AUTO = 2;

        private static readonly SemaphoreSlim _sendLock = new(1, 1);

        private static bool IsAuthorizedWrite(string? function = null) => function switch
        {
            "GPU_MODE" => HardwareWriteGate.InScope(HardwareFeature.GpuMux, "acer-agent"),
            "WIN_KEY" => HardwareWriteGate.InScope(HardwareFeature.WinKey, "acer-wmi-winkey"),
            "OPERATING_MODE" => HardwareWriteGate.InScope(HardwareFeature.Power, "acer-wmi-profile") || HardwareWriteGate.InScope(HardwareFeature.Power, VerifiedAcerProtocol.PowerBackend),
            "FAN_CONTROL" => HardwareWriteGate.InScope(HardwareFeature.FanAuto, VerifiedAcerProtocol.FanBackend) || HardwareWriteGate.InScope(HardwareFeature.FanMax, VerifiedAcerProtocol.FanBackend) ||
                             HardwareWriteGate.InScope(HardwareFeature.FanManual, VerifiedAcerProtocol.FanBackend) ||
                             HardwareWriteGate.InScope(HardwareFeature.AuxFan, VerifiedAcerProtocol.FanBackend) ||
                             HardwareWriteGate.InScope(HardwareFeature.FanAuto, "acer-wmi-fans") ||
                             HardwareWriteGate.InScope(HardwareFeature.FanMax, "acer-wmi-fans") ||
                             HardwareWriteGate.InScope(HardwareFeature.FanManual, "acer-wmi-fans") ||
                             HardwareWriteGate.InScope(HardwareFeature.AuxFan, "acer-wmi-fans"),
            "LCD_OVERDRIVE" => HardwareWriteGate.InScope(HardwareFeature.LcdOverdrive, "acer-wmi-lcd"),
            "BOOT_SOUND" or "CUSTOM_BOOT_LOGO" => HardwareWriteGate.InScope(HardwareFeature.BootSound, "acer-wmi-misc"),
            "COOL_BOOST" => HardwareWriteGate.InScope(HardwareFeature.CoolBoost, VerifiedAcerProtocol.CoolBoostBackend),
            "STICKY_KEY" => HardwareWriteGate.InScope(HardwareFeature.StickyKey, "acer-agent-stickykey"),
            "LIGHTING" => HardwareWriteGate.InScope(HardwareFeature.Rgb, "acer-agent") || HardwareWriteGate.InScope(HardwareFeature.Rgb, "acer-wmi-rgb"),
            "BACKLIGHT_30S" => HardwareWriteGate.InScope(HardwareFeature.KeyboardTimeout, "acer-agent") || HardwareWriteGate.InScope(HardwareFeature.KeyboardTimeout, "apge-keyboard"),
            null => HardwareWriteGate.InScope(HardwareFeature.GpuMux, "acer-agent") ||
                    HardwareWriteGate.InScope(HardwareFeature.Power, VerifiedAcerProtocol.PowerBackend) ||
                    HardwareWriteGate.InScope(HardwareFeature.FanAuto, VerifiedAcerProtocol.FanBackend) || HardwareWriteGate.InScope(HardwareFeature.FanMax, VerifiedAcerProtocol.FanBackend) ||
                    HardwareWriteGate.InScope(HardwareFeature.FanManual, VerifiedAcerProtocol.FanBackend) ||
                    HardwareWriteGate.InScope(HardwareFeature.AuxFan, VerifiedAcerProtocol.FanBackend) ||
                    HardwareWriteGate.InScope(HardwareFeature.CoolBoost, VerifiedAcerProtocol.CoolBoostBackend) ||
                    HardwareWriteGate.InScope(HardwareFeature.StickyKey, "acer-agent-stickykey") ||
                    HardwareWriteGate.InScope(HardwareFeature.Rgb, "acer-agent") || HardwareWriteGate.InScope(HardwareFeature.Rgb, "acer-wmi-rgb") ||
                    HardwareWriteGate.InScope(HardwareFeature.KeyboardTimeout, "acer-agent") || HardwareWriteGate.InScope(HardwareFeature.KeyboardTimeout, "apge-keyboard") ||
                    HardwareWriteGate.InScope(HardwareFeature.WinKey, "acer-wmi-winkey") ||
                    HardwareWriteGate.InScope(HardwareFeature.Power, "acer-wmi-profile") ||
                    HardwareWriteGate.InScope(HardwareFeature.FanAuto, "acer-wmi-fans") ||
                    HardwareWriteGate.InScope(HardwareFeature.FanMax, "acer-wmi-fans") ||
                    HardwareWriteGate.InScope(HardwareFeature.FanManual, "acer-wmi-fans") ||
                    HardwareWriteGate.InScope(HardwareFeature.AuxFan, "acer-wmi-fans") ||
                    HardwareWriteGate.InScope(HardwareFeature.LcdOverdrive, "acer-wmi-lcd") ||
                    HardwareWriteGate.InScope(HardwareFeature.BootSound, "acer-wmi-misc"),
            _ => false
        };

        private static int? ReadIntProperty(string? json, string propertyName)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("data", out var dataProp) &&
                    dataProp.TryGetProperty(propertyName, out var nested) &&
                    nested.ValueKind == JsonValueKind.Number)
                {
                    return nested.GetInt32();
                }
                if (doc.RootElement.TryGetProperty(propertyName, out var direct) &&
                    direct.ValueKind == JsonValueKind.Number)
                {
                    return direct.GetInt32();
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Sends a command to Acer OEM Services (AcerAgentService / NitroSenseService) and returns response.
        /// Resilient: gracefully handles disconnected service without exceptions.
        /// </summary>
        public static async Task<string?> SendCommandAsync(uint packetId, string jsonPayload, int timeoutMs = 350)
        {
            bool write = packetId == CMD_SET_DEVICE_DATA;
            if (write && !IsAuthorizedWrite()) return null;
            if (write && (HardwareWriteGate.InScope(HardwareFeature.Power, VerifiedAcerProtocol.PowerBackend) ||
                HardwareWriteGate.InScope(HardwareFeature.FanAuto, VerifiedAcerProtocol.FanBackend) || HardwareWriteGate.InScope(HardwareFeature.FanMax, VerifiedAcerProtocol.FanBackend) ||
                HardwareWriteGate.InScope(HardwareFeature.FanManual, VerifiedAcerProtocol.FanBackend) || HardwareWriteGate.InScope(HardwareFeature.AuxFan, VerifiedAcerProtocol.FanBackend)) &&
                !VerifiedAcerProtocol.AuthorizedWritePayload(jsonPayload)) return null;
            if (!write && packetId is not (CMD_INITIALIZATION or CMD_GET_MONITOR_DATA or CMD_GET_UPDATED_DATA or CMD_GET_CONNECTED_DEVICE)) return null;
            int effectiveTimeout = Math.Max(timeoutMs, 2000);
            if (!await _sendLock.WaitAsync(effectiveTimeout).ConfigureAwait(false)) return null;
            try
            {
                var service = OemServiceManager.ReadServiceEvidence("AASSvc");
                if (!VerifiedAcerProtocol.ReviewedService(service))
                    return null;
                return await SendReviewedSessionAsync(packetId, jsonPayload, service, effectiveTimeout).ConfigureAwait(false);
            }
            catch { /* Failure, cancellation or ambiguous acknowledgement must never cause a second write. */ }
            finally { _sendLock.Release(); }
            return null;
        }

        #region High-Level Hardware Commands

        internal static Task<string?> QueryCapabilityAsync(string function) => function is
            "SUPPORT_OPERATING_MODE_CAPABILITY" or "SUPPORT_KEYBOARD_INFO" or "SUPPORT_FAN_CONTROL" or "SUPPORT_GPU_MODE_CAPABILITY"
            ? SendCommandAsync(CMD_INITIALIZATION, JsonSerializer.Serialize(new { Function = function }))
            : Task.FromResult<string?>(null);

        internal static async Task<HardwareOperationResult> SetReviewedOperatingModeAsync(byte mode)
        {
            if (!HardwareWriteGate.InScope(HardwareFeature.Power, VerifiedAcerProtocol.PowerBackend) || mode is not (0 or 1 or 4 or 5 or 6))
                return new("failed", "Operating mode is not authorized.", "unverified-command");
            var liveModes = VerifiedAcerProtocol.ParseModes(await QueryCapabilityAsync("SUPPORT_OPERATING_MODE_CAPABILITY").ConfigureAwait(false));
            bool onAc = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
            var selected = liveModes.FirstOrDefault(m => m.Value == mode);
            if (selected == null || !(onAc ? selected.OnAc : selected.OnBattery))
                return new("failed", "Firmware mode support or the power source changed; refresh compatibility.", "stale-capabilities");
            if (mode is 4 or 5 && (!onAc ||
                VerifiedAcerProtocol.ParseStatus(await GetDeviceDataAsync("BATTERY_BOOST").ConfigureAwait(false), "BATTERY_BOOST") == false ||
                VerifiedAcerProtocol.ParseStatus(await GetDeviceDataAsync("ADAPTOR_STATUS").ConfigureAwait(false), "ADAPTOR_STATUS") == false))
                return new("failed", "Firmware has not confirmed sufficient battery and adaptor power for this mode.", "power-unavailable");
            // One selected protocol and one write. A missing acknowledgement must never
            // cause retransmission on another transport or through a WMI fallback.
            string? reply = await SendCommandAsync(CMD_SET_DEVICE_DATA,
                JsonSerializer.Serialize(new { Function = "OPERATING_MODE", Parameter = new { mode } })).ConfigureAwait(false);
            byte? actual = VerifiedAcerProtocol.ParseCurrentMode(await GetDeviceDataAsync("OPERATING_MODE").ConfigureAwait(false));
            if (reply == null)
                return new("failed", "The performance-mode command was not acknowledged by the OEM service.",
                    actual.HasValue && actual.Value != mode ? "readback-mismatch" : "readback-unavailable");
            return actual == mode ? new("confirmed", "Performance mode confirmed by the reviewed OEM service.")
                : actual.HasValue ? new("failed", "OEM performance-mode readback differs from the requested state.", "readback-mismatch")
                : new("unverified", "OEM service responded; performance-mode readback is unavailable.", "readback-unavailable");
        }

        internal static async Task<HardwareOperationResult> SetReviewedFanModeAsync(byte mode, IReadOnlyList<OemFanChannel> fans,
            byte? cpuSpeed = null, byte? gpuSpeed = null)
        {
            HardwareFeature feature = mode switch { 0 => HardwareFeature.FanAuto, 1 => HardwareFeature.FanMax, 2 => HardwareFeature.FanManual, _ => (HardwareFeature)(-1) };
            if (feature == (HardwareFeature)(-1) || !HardwareWriteGate.InScope(feature, VerifiedAcerProtocol.FanBackend))
                return new("failed", "Fan mode is not authorized.", "unverified-command", feature);
            var liveFans = VerifiedAcerProtocol.ParseFans(await QueryCapabilityAsync("SUPPORT_FAN_CONTROL").ConfigureAwait(false));
            if (!liveFans.SequenceEqual(fans)) return new("failed", "Fan interfaces changed; refresh compatibility. No command was sent.", "stale-capabilities");
            var current = VerifiedAcerProtocol.ParseFanState(await GetDeviceDataAsync("FAN_CONTROL").ConfigureAwait(false), fans);
            if (!current.HasValue) return new("failed", "Current fan configuration is unavailable; no command was sent.", "readback-unavailable");

            object customData = current.Value.CustomData;
            if (mode == 2)
            {
                if (!cpuSpeed.HasValue || !gpuSpeed.HasValue ||
                    !VerifiedAcerProtocol.TryGetCpuGpuFans(fans, out var cpuFan, out var gpuFan) ||
                    cpuSpeed.Value is < 10 or > 100 || gpuSpeed.Value is < 10 or > 100 ||
                    cpuSpeed.Value < cpuFan.Minimum || cpuSpeed.Value > cpuFan.Maximum ||
                    gpuSpeed.Value < gpuFan.Minimum || gpuSpeed.Value > gpuFan.Maximum)
                    return new("failed", "The live CPU/GPU fan channels or requested speeds are outside their verified ranges.", "invalid-parameter", feature);

                var records = JsonNode.Parse(current.Value.CustomData.GetRawText())?.AsArray();
                if (records == null || records.Count != fans.Count) return new("failed", "Current fan records could not be updated safely.", "readback-failed", feature);
                bool foundCpu = false, foundGpu = false;
                foreach (var node in records)
                {
                    if (node is not JsonObject record || record["fan_name"] is not JsonValue nameNode || !nameNode.TryGetValue<string>(out var name) ||
                        record["fan_index"] is not JsonValue indexNode || !indexNode.TryGetValue<int>(out int index))
                        return new("failed", "The current fan records changed shape; no command was sent.", "readback-failed", feature);
                    if (index == cpuFan.Index && string.Equals(name, cpuFan.Name, StringComparison.Ordinal))
                    {
                        record["fan_custom_speed"] = cpuSpeed.Value;
                        record["fan_custom_auto"] = 0;
                        foundCpu = true;
                    }
                    else if (index == gpuFan.Index && string.Equals(name, gpuFan.Name, StringComparison.Ordinal))
                    {
                        record["fan_custom_speed"] = gpuSpeed.Value;
                        record["fan_custom_auto"] = 0;
                        foundGpu = true;
                    }
                    else if (fans.Any(f => f.Index == index && string.Equals(f.Name, name, StringComparison.Ordinal)))
                    {
                        // Preserve additional validated channels (e.g., SYS/AUX/GPU2).
                    }
                    else return new("failed", "An unrecognized fan record prevents custom mode.", "invalid-parameter", feature);
                }
                if (!foundCpu || !foundGpu) return new("failed", "The live fan list does not match the CPU/GPU sliders.", "invalid-parameter", feature);
                customData = records;
            }

            string? reply = await SendCommandAsync(CMD_SET_DEVICE_DATA, JsonSerializer.Serialize(new
                { Function = "FAN_CONTROL", Parameter = new { mode, custom_fan_data = customData } })).ConfigureAwait(false);
            var actual = VerifiedAcerProtocol.ParseFanState(await GetDeviceDataAsync("FAN_CONTROL").ConfigureAwait(false), fans);
            if (actual?.Mode != mode) return new("failed", reply == null ? "The fan command was not acknowledged or its readback is unavailable." : "Fan mode readback differs from the requested state.",
                actual.HasValue ? "readback-mismatch" : "readback-unavailable", feature);
            if (mode == 2 && (!VerifiedAcerProtocol.FanSpeedMatches(actual.Value.CustomData, fans, cpuSpeed!.Value, gpuSpeed!.Value) ||
                !VerifiedAcerProtocol.AllFansManual(actual.Value.CustomData, fans)))
                return new("failed", "Custom fan speed or manual-state readback differs from the requested setting.", "readback-mismatch", feature);
            return new("confirmed", "Fan mode confirmed by the reviewed OEM service.", null, feature);
        }

        internal static async Task<HardwareOperationResult> SetReviewedAuxFanSpeedAsync(IReadOnlyList<OemFanChannel> fans, byte auxSpeed)
        {
            if (!HardwareWriteGate.InScope(HardwareFeature.AuxFan, VerifiedAcerProtocol.FanBackend))
                return new("failed", "Auxiliary fan mode is not authorized.", "unverified-command", HardwareFeature.AuxFan);
            if (!VerifiedAcerProtocol.TryGetAuxOrGpu2Fan(fans, out var auxFan) ||
                auxSpeed is < 10 or > 100 || auxSpeed < auxFan.Minimum || auxSpeed > auxFan.Maximum)
                return new("failed", "The live auxiliary fan channel or requested speed is outside its verified range.", "invalid-parameter", HardwareFeature.AuxFan);

            var liveFans = VerifiedAcerProtocol.ParseFans(await QueryCapabilityAsync("SUPPORT_FAN_CONTROL").ConfigureAwait(false));
            if (!liveFans.SequenceEqual(fans)) return new("failed", "Fan interfaces changed; refresh compatibility. No command was sent.", "stale-capabilities", HardwareFeature.AuxFan);
            var current = VerifiedAcerProtocol.ParseFanState(await GetDeviceDataAsync("FAN_CONTROL").ConfigureAwait(false), fans);
            if (!current.HasValue) return new("failed", "Current fan configuration is unavailable; no command was sent.", "readback-unavailable", HardwareFeature.AuxFan);

            var records = JsonNode.Parse(current.Value.CustomData.GetRawText())?.AsArray();
            if (records == null || records.Count != fans.Count) return new("failed", "Current fan records could not be updated safely.", "readback-failed", HardwareFeature.AuxFan);
            bool foundAux = false;
            foreach (var node in records)
            {
                if (node is not JsonObject record || record["fan_name"] is not JsonValue nameNode || !nameNode.TryGetValue<string>(out var name) ||
                    record["fan_index"] is not JsonValue indexNode || !indexNode.TryGetValue<int>(out int index))
                    return new("failed", "The current fan records changed shape; no command was sent.", "readback-failed", HardwareFeature.AuxFan);
                if (index == auxFan.Index && string.Equals(name, auxFan.Name, StringComparison.Ordinal))
                {
                    record["fan_custom_speed"] = auxSpeed;
                    record["fan_custom_auto"] = 0;
                    foundAux = true;
                }
                else if (!fans.Any(f => f.Index == index && string.Equals(f.Name, name, StringComparison.Ordinal)))
                {
                    return new("failed", "An unrecognized fan record prevents auxiliary fan mode.", "invalid-parameter", HardwareFeature.AuxFan);
                }
            }
            if (!foundAux) return new("failed", "The live fan list does not match the auxiliary fan channel.", "invalid-parameter", HardwareFeature.AuxFan);

            string? reply = await SendCommandAsync(CMD_SET_DEVICE_DATA, JsonSerializer.Serialize(new
                { Function = "FAN_CONTROL", Parameter = new { mode = (byte)2, custom_fan_data = records } })).ConfigureAwait(false);
            var actual = VerifiedAcerProtocol.ParseFanState(await GetDeviceDataAsync("FAN_CONTROL").ConfigureAwait(false), fans);
            if (actual?.Mode != 2) return new("failed", reply == null ? "The auxiliary fan command was not acknowledged or its readback is unavailable." : "Fan mode readback differs from the requested state.",
                actual.HasValue ? "readback-mismatch" : "readback-unavailable", HardwareFeature.AuxFan);

            bool auxMatched = actual.Value.CustomData.ValueKind == JsonValueKind.Array && actual.Value.CustomData.EnumerateArray().Any(item =>
                item.TryGetProperty("fan_index", out var idx) && idx.TryGetInt32(out int i) && i == auxFan.Index &&
                item.TryGetProperty("fan_name", out var nm) && nm.ValueKind == JsonValueKind.String && nm.GetString() == auxFan.Name &&
                item.TryGetProperty("fan_custom_speed", out var sp) && sp.TryGetInt32(out int s) && s == auxSpeed &&
                item.TryGetProperty("fan_custom_auto", out var au) && au.TryGetInt32(out int a) && a == 0);
            if (!auxMatched)
                return new("failed", "Auxiliary fan speed or manual-state readback differs from the requested setting.", "readback-mismatch", HardwareFeature.AuxFan);
            return new("confirmed", "Auxiliary fan speed confirmed by the reviewed OEM service.", null, HardwareFeature.AuxFan);
        }

        /// <summary>
        /// Sets device data via SET_DEVICE_DATA (Packet 100).
        /// Validates return code "result": "0" from OEM service.
        /// </summary>
        public static async Task<bool> SetDeviceDataAsync(string function, object parameter)
        {
            if (!IsAuthorizedWrite(function)) return false;
            string json = JsonSerializer.Serialize(new { Function = function, Parameter = parameter });
            string? resp = await SendCommandAsync(CMD_SET_DEVICE_DATA, json).ConfigureAwait(false);
            if (string.IsNullOrEmpty(resp)) return false;

            try
            {
                using var doc = JsonDocument.Parse(resp);
                if (doc.RootElement.TryGetProperty("result", out var resProp))
                {
                    return (resProp.ValueKind == JsonValueKind.String && resProp.GetString() == "0") ||
                           (resProp.ValueKind == JsonValueKind.Number && resProp.GetInt32() == 0);
                }
            }
            catch { }

            return false;
        }

        /// <summary>
        /// Queries supported GPU MUX capabilities bitmask from AcerAgentService:
        /// Bit 0 (1): Optimus
        /// Bit 1 (2): Discrete GPU
        /// Bit 2 (4): Auto / Advanced Optimus
        /// Returns e.g. 7 (all 3 supported) or 3 (Optimus + Discrete).
        /// </summary>
        public static async Task<int> GetGpuModeCapabilityAsync() =>
            VerifiedAcerProtocol.ParseGpuMask(await QueryCapabilityAsync("SUPPORT_GPU_MODE_CAPABILITY").ConfigureAwait(false));

        /// <summary>
        /// Queries device data via GET_UPDATED_DATA (Packet 20).
        /// </summary>
        public static async Task<string?> GetDeviceDataAsync(string function)
        {
            var payloadObj = new { Function = function };
            string json = JsonSerializer.Serialize(payloadObj);
            return await SendCommandAsync(CMD_GET_UPDATED_DATA, json).ConfigureAwait(false);
        }

        /// <summary>
        /// Sets Operating Power Mode in Acer OEM Service:
        /// 0 = Quiet
        /// 1 = Balanced (Default)
        /// 4 = Performance (Extreme)
        /// 5 = Turbo
        /// 6 = Eco
        /// </summary>
        public static async Task<bool> SetOperatingModeAsync(int mode)
        {
            return await SetDeviceDataAsync("OPERATING_MODE", new { mode }).ConfigureAwait(false);
        }

        /// <summary>
        /// Queries current Operating Power Mode from Acer OEM Service.
        /// </summary>
        public static async Task<int?> GetOperatingModeAsync() =>
            ReadIntProperty(await GetDeviceDataAsync("OPERATING_MODE").ConfigureAwait(false), "mode");

        /// <summary>
        /// Sets Fan Mode in Acer OEM Service:
        /// 0 = Auto
        /// 1 = Max (100% full speed)
        /// 2 = Custom
        /// </summary>
        public static async Task<bool> SetFanModeAsync(int mode)
        {
            return await SetDeviceDataAsync("FAN_CONTROL", new { mode }).ConfigureAwait(false);
        }

        /// <summary>
        /// Sets Custom Fan Speeds in Acer OEM Service.
        /// </summary>
        public static async Task<bool> SetCustomFanSpeedAsync(int cpuSpeed, int gpuSpeed)
        {
            var param = new
            {
                mode = 2,
                custom_fan_data = new object[]
                {
                    new { fan_name = "CPU", fan_index = 0, fan_custom_auto = 0, fan_custom_speed = cpuSpeed },
                    new { fan_name = "GPU", fan_index = 0, fan_custom_auto = 0, fan_custom_speed = gpuSpeed }
                }
            };
            return await SetDeviceDataAsync("FAN_CONTROL", param).ConfigureAwait(false);
        }

        /// <summary>
        /// Queries current Fan Control state from Acer OEM Service.
        /// </summary>
        public static async Task<string?> GetFanControlAsync()
        {
            return await GetDeviceDataAsync("FAN_CONTROL").ConfigureAwait(false);
        }

        /// <summary>
        /// Sets GPU MUX working mode:
        /// 0 = Optimus (Dynamic switching / Hybrid)
        /// 1 = Discrete (NVIDIA GPU Only / Direct display connection)
        /// 2 = Automatic (Advanced Optimus)
        /// </summary>
        public static async Task<bool> SetGpuModeAsync(int mode)
        {
            return await SetDeviceDataAsync("GPU_MODE", new { mode }).ConfigureAwait(false);
        }

        /// <summary>
        /// Queries the current GPU MUX working mode.
        /// </summary>
        public static async Task<int?> GetGpuModeAsync() =>
            ReadIntProperty(await GetDeviceDataAsync("GPU_MODE").ConfigureAwait(false), "mode");

        /// <summary>
        /// Sets LCD panel overdrive (response time acceleration).
        /// </summary>
        public static async Task<bool> SetLcdOverdriveAsync(bool enable)
        {
            return await SetDeviceDataAsync("LCD_OVERDRIVE", new { status = enable ? 1 : 0 }).ConfigureAwait(false);
        }

        /// <summary>
        /// Queries LCD overdrive status.
        /// </summary>
        public static async Task<bool?> GetLcdOverdriveAsync() =>
            ReadIntProperty(await GetDeviceDataAsync("LCD_OVERDRIVE").ConfigureAwait(false), "status") is int s ? s == 1 : null;

        /// <summary>
        /// Sets Keyboard Backlight 30-Second Idle Sleep timeout.
        /// </summary>
        public static async Task<bool> SetBacklight30sAsync(bool enable)
        {
            return await SetDeviceDataAsync("BACKLIGHT_30S", new { status = enable ? 1 : 0 }).ConfigureAwait(false);
        }

        /// <summary>
        /// Queries Keyboard Backlight 30-Second Idle Sleep status.
        /// </summary>
        public static async Task<bool?> GetBacklight30sAsync() =>
            ReadIntProperty(await GetDeviceDataAsync("BACKLIGHT_30S").ConfigureAwait(false), "status") is int s ? s == 1 : null;

        /// <summary>
        /// Sets BIOS Boot Sound (Startup Chime).
        /// </summary>
        public static async Task<bool> SetBootSoundAsync(bool enable)
        {
            return await SetDeviceDataAsync("BOOT_SOUND", new { status = enable ? 1 : 0 }).ConfigureAwait(false);
        }

        /// <summary>
        /// Queries BIOS Boot Sound status.
        /// </summary>
        public static async Task<bool?> GetBootSoundAsync() =>
            ReadIntProperty(await GetDeviceDataAsync("BOOT_SOUND").ConfigureAwait(false), "status") is int s ? s == 1 : null;

        /// <summary>
        /// Sets BIOS boot startup animation / logo.
        /// </summary>
        public static async Task<bool> SetBootAnimationAsync(bool enable)
        {
            string img = "";
            if (enable)
            {
                const string logoPath = @"C:\ProgramData\oem\AcerAgentService\BIOSLogo\AcerLogo.gif";
                if (!File.Exists(logoPath) || !SecureLaunch.IsAdminOnly(logoPath)) return false;
                img = logoPath;
            }
            return await SetDeviceDataAsync("CUSTOM_BOOT_LOGO", new { imageSource = img }).ConfigureAwait(false);
        }

        /// <summary>
        /// Queries BIOS boot startup animation / logo status.
        /// </summary>
        public static async Task<bool?> GetBootAnimationAsync()
        {
            string? resp = await GetDeviceDataAsync("CUSTOM_BOOT_LOGO").ConfigureAwait(false);
            if (string.IsNullOrEmpty(resp)) return null;

            try
            {
                using var doc = JsonDocument.Parse(resp);
                if (doc.RootElement.TryGetProperty("data", out var dataProp) &&
                    dataProp.TryGetProperty("imageSource", out var imgProp))
                {
                    string? src = imgProp.GetString();
                    return !string.IsNullOrEmpty(src);
                }
            }
            catch { }

            return null;
        }

        /// <summary>
        /// Sets Windows and Menu Key Lock status in OEM service.
        /// </summary>
        public static async Task<bool> SetWinKeyLockAsync(bool lockKeys)
        {
            // Verified against AcerAgentService PSSocket::Set_Win_Key:
            // status 0 = Windows & Menu keys disabled (locked), status 1 = enabled (unlocked)
            return await SetDeviceDataAsync("WIN_KEY", new { status = lockKeys ? 0 : 1 }).ConfigureAwait(false);
        }

        /// <summary>
        /// Queries Windows and Menu Key Lock status from OEM service.
        /// </summary>
        public static async Task<bool?> GetWinKeyLockAsync() =>
            ReadIntProperty(await GetDeviceDataAsync("WIN_KEY").ConfigureAwait(false), "status") is int s ? s == 0 : null;

        /// <summary>
        /// Sets CoolBoost™ Fan Ceiling Boost.
        /// </summary>
        public static async Task<bool> SetCoolBoostAsync(bool enable)
        {
            return await SetDeviceDataAsync("COOL_BOOST", new { status = enable ? 1 : 0 }).ConfigureAwait(false);
        }

        /// <summary>
        /// Queries CoolBoost™ status from OEM service.
        /// </summary>
        public static async Task<bool?> GetCoolBoostAsync() =>
            ReadIntProperty(await GetDeviceDataAsync("COOL_BOOST").ConfigureAwait(false), "status") is int s ? s == 1 : null;

        /// <summary>
        /// Sets 4-zone static keyboard RGB lighting via OEM Agent Service LIGHTING command.
        /// </summary>
        public static async Task<bool> Set4ZoneLightingAsync(Color[] zones, byte brightness = 100)
        {
            if (zones == null || zones.Length == 0) return false;
            var leds = new object[Math.Min(4, zones.Length)];
            for (int i = 0; i < leds.Length; i++)
            {
                string hex = $"#{zones[i].R:X2}{zones[i].G:X2}{zones[i].B:X2}";
                leds[i] = new { LED_id = i, color = hex, status = 1 };
            }

            int bVal = Math.Clamp((int)Math.Round(brightness * 5.0 / 100.0), 0, 5);
            string hexPrimary = $"#{zones[0].R:X2}{zones[0].G:X2}{zones[0].B:X2}";
            var param = new
            {
                device = 0,
                effect = "STATIC",
                color = hexPrimary,
                brightness = bVal,
                speed = 5,
                direction = 0,
                LEDs = leds
            };

            return await SetDeviceDataAsync("LIGHTING", param).ConfigureAwait(false);
        }

        /// <summary>
        /// Sets animated or mode-based keyboard RGB lighting via OEM Agent Service LIGHTING command.
        /// </summary>
        public static async Task<bool> SetRgbEffectAsync(int mode, Color c, byte brightness, byte speed, byte direction)
        {
            string effectName = mode switch
            {
                0 => "STATIC",
                1 => "BREATHING",
                2 => "NEON",
                3 => "WAVE",
                4 => "SHIFTING",
                5 => "ZOOM",
                6 => "METEOR",
                7 => "TWINKLING",
                _ => "STATIC"
            };

            int bVal = Math.Clamp((int)Math.Round(brightness * 5.0 / 100.0), 0, 5);
            int sVal = speed > 9 ? Math.Clamp((int)Math.Round(speed * 9.0 / 100.0), 1, 9) : Math.Clamp((int)speed, 1, 9);
            string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";

            var param = new
            {
                device = 0,
                effect = effectName,
                color = hex,
                brightness = bVal,
                speed = sVal,
                direction = direction
            };

            return await SetDeviceDataAsync("LIGHTING", param).ConfigureAwait(false);
        }

        #endregion
    }
}

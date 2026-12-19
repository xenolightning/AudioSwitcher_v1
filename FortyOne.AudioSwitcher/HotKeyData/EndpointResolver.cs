using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;

namespace FortyOne.AudioSwitcher.HotKeyData
{
    public class EndpointSignature
    {
        public string Flow { get; set; }
        public string Description { get; set; }
        public string InterfaceName { get; set; }
        public string PnpPath { get; set; }

        public bool IsValid
        {
            get
            {
                return !string.IsNullOrWhiteSpace(Flow) &&
                       (!string.IsNullOrWhiteSpace(Description) || !string.IsNullOrWhiteSpace(InterfaceName));
            }
        }
    }

    public static class EndpointResolver
    {
        private const string MMDEVICES_BASE_KEY = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio";
        private const string PROP_DEVICE_DESCRIPTION = "{a45c254e-df1c-4efd-8020-67d146a850e0},2";
        private const string PROP_INTERFACE_NAME = "{b3f8fa53-0004-438e-9003-51a46e139bfc},6";
        private const string PROP_PNP_PATH = "{b3f8fa53-0004-438e-9003-51a46e139bfc},2";
        private const string PROP_PREVIOUS_ENDPOINTS = "{4b416b7d-8501-40c1-acfd-97aa9bdc17c8},1";

        private const int DEVICE_STATE_ACTIVE = 1;
        private const int DEVICE_STATE_NOTPRESENT = 4;

        private sealed class EndpointEntry
        {
            public Guid Id;
            public string Flow;
            public int State;
            public string Description;
            public string InterfaceName;
            public string PnpPath;
            public string[] PreviousIds;
        }

        private static List<EndpointEntry> ReadAllEndpoints()
        {
            var results = new List<EndpointEntry>();

            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                {
                    foreach (var flow in new[] { "Render", "Capture" })
                    {
                        using (var flowKey = hklm.OpenSubKey(MMDEVICES_BASE_KEY + "\\" + flow, false))
                        {
                            if (flowKey == null)
                                continue;

                            foreach (var subKeyName in flowKey.GetSubKeyNames())
                            {
                                Guid endpointId;
                                if (!Guid.TryParse(subKeyName, out endpointId))
                                    continue;

                                using (var devKey = flowKey.OpenSubKey(subKeyName, false))
                                {
                                    if (devKey == null)
                                        continue;

                                    var stateObj = devKey.GetValue("DeviceState");
                                    var state = 0;
                                    if (stateObj is int)
                                        state = (int)stateObj;
                                    else if (stateObj != null)
                                        int.TryParse(stateObj.ToString(), out state);

                                    string desc = null;
                                    string iface = null;
                                    string pnpPath = null;
                                    string[] prevIds = null;

                                    using (var propsKey = devKey.OpenSubKey("Properties", false))
                                    {
                                        if (propsKey != null)
                                        {
                                            desc = propsKey.GetValue(PROP_DEVICE_DESCRIPTION) as string;
                                            iface = propsKey.GetValue(PROP_INTERFACE_NAME) as string;
                                            pnpPath = propsKey.GetValue(PROP_PNP_PATH) as string;
                                            prevIds = propsKey.GetValue(PROP_PREVIOUS_ENDPOINTS) as string[];
                                        }
                                    }

                                    results.Add(new EndpointEntry
                                    {
                                        Id = endpointId,
                                        Flow = flow,
                                        State = state,
                                        Description = desc,
                                        InterfaceName = iface,
                                        PnpPath = pnpPath,
                                        PreviousIds = prevIds
                                    });
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                // Registry read failure should never crash the app; fall back to existing GUID.
            }

            return results;
        }

        public static bool EndpointExists(Guid deviceId)
        {
            if (deviceId == Guid.Empty)
                return false;

            var endpoints = ReadAllEndpoints();
            return endpoints.Any(e => e.Id == deviceId);
        }

        public static EndpointSignature GetSignature(Guid deviceId)
        {
            if (deviceId == Guid.Empty)
                return null;

            var entry = ReadAllEndpoints().FirstOrDefault(e => e.Id == deviceId);
            if (entry == null)
                return null;

            var sig = new EndpointSignature
            {
                Flow = entry.Flow,
                Description = entry.Description,
                InterfaceName = entry.InterfaceName,
                PnpPath = entry.PnpPath
            };

            return sig.IsValid ? sig : null;
        }

        public static bool TryResolveDeviceId(Guid currentDeviceId, EndpointSignature savedSignature, out Guid resolvedDeviceId)
        {
            resolvedDeviceId = currentDeviceId;
            if (currentDeviceId == Guid.Empty)
                return false;

            var endpoints = ReadAllEndpoints();
            if (endpoints.Count == 0)
                return false;

            var exact = endpoints.FirstOrDefault(e => e.Id == currentDeviceId);
            if (exact != null && exact.State == DEVICE_STATE_ACTIVE)
                return false;

            // Strategy 1: If missing or NotPresent, follow Windows' own previous-endpoint history.
            if (exact == null || exact.State == DEVICE_STATE_NOTPRESENT)
            {
                var needle = currentDeviceId.ToString("D");
                var historyMatches = endpoints
                    .Where(e => e.Id != currentDeviceId &&
                                e.PreviousIds != null &&
                                e.PreviousIds.Any(p => p != null && p.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0))
                    .ToList();

                var historyTarget = PickBestCandidate(historyMatches);
                if (historyTarget != null)
                {
                    resolvedDeviceId = historyTarget.Id;
                    return true;
                }
            }

            // If the exact endpoint key still exists in Windows (e.g. Disabled, Unplugged, or NotPresent without history),
            // do not guess a replacement by name to avoid overwriting a temporarily disconnected device.
            if (exact != null)
                return false;

            // Strategy 2: Only when the endpoint GUID was completely removed from Windows,
            // fall back to the saved device signature (prefer exact PnP path match, then Description+Interface).
            if (savedSignature != null && savedSignature.IsValid)
            {
                var sameFlow = endpoints
                    .Where(e => string.Equals(e.Flow, savedSignature.Flow, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (!string.IsNullOrWhiteSpace(savedSignature.PnpPath))
                {
                    var pnpMatches = sameFlow
                        .Where(e => string.Equals(e.PnpPath, savedSignature.PnpPath, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    var pnpTarget = PickUniqueBestCandidate(pnpMatches);
                    if (pnpTarget != null)
                    {
                        resolvedDeviceId = pnpTarget.Id;
                        return true;
                    }
                }

                var nameMatches = sameFlow
                    .Where(e => string.Equals(e.Description, savedSignature.Description, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(e.InterfaceName, savedSignature.InterfaceName, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                var nameTarget = PickUniqueBestCandidate(nameMatches);
                if (nameTarget != null)
                {
                    resolvedDeviceId = nameTarget.Id;
                    return true;
                }
            }

            return false;
        }

        private static EndpointEntry PickBestCandidate(List<EndpointEntry> candidates)
        {
            if (candidates == null || candidates.Count == 0)
                return null;

            var active = candidates.FirstOrDefault(e => e.State == DEVICE_STATE_ACTIVE);
            if (active != null)
                return active;

            var present = candidates.FirstOrDefault(e => e.State != DEVICE_STATE_NOTPRESENT);
            if (present != null)
                return present;

            return null;
        }

        private static EndpointEntry PickUniqueBestCandidate(List<EndpointEntry> candidates)
        {
            if (candidates == null || candidates.Count == 0)
                return null;

            var active = candidates.Where(e => e.State == DEVICE_STATE_ACTIVE).ToList();
            if (active.Count == 1)
                return active[0];
            if (active.Count > 1)
                return null;

            var present = candidates.Where(e => e.State != DEVICE_STATE_NOTPRESENT).ToList();
            if (present.Count == 1)
                return present[0];

            return null;
        }
    }
}

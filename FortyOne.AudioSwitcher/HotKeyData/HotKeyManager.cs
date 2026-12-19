using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using fastJSON;
using FortyOne.AudioSwitcher.Configuration;

namespace FortyOne.AudioSwitcher.HotKeyData
{
    public static class HotKeyManager
    {
        private static readonly object _sync = new object();
        private static readonly List<HotKey> _hotkeys = new List<HotKey>();
        private static Dictionary<string, EndpointSignature> _deviceSignatures = new Dictionary<string, EndpointSignature>();
        private static bool _isHealing;
        private static bool _isRefreshing;
        public static BindingList<HotKey> HotKeys = new BindingList<HotKey>();

        static HotKeyManager()
        {
            LoadHotKeys();
            RefreshHotkeys();
        }

        public static event EventHandler HotKeyPressed;

        private static string GetComboKey(HotKey hk)
        {
            return (int)hk.Key + "," + (int)hk.Modifiers;
        }

        private static void LoadDeviceSignatures()
        {
            try
            {
                var raw = Program.Settings.HotKeyDeviceMap;
                if (string.IsNullOrWhiteSpace(raw))
                {
                    _deviceSignatures = new Dictionary<string, EndpointSignature>();
                    return;
                }

                var parsed = JSON.ToObject<Dictionary<string, EndpointSignature>>(raw);
                _deviceSignatures = parsed ?? new Dictionary<string, EndpointSignature>();
            }
            catch
            {
                _deviceSignatures = new Dictionary<string, EndpointSignature>();
            }
        }

        private static void SaveDeviceSignatures()
        {
            try
            {
                var activeKeys = new HashSet<string>(_hotkeys.Select(GetComboKey));
                var staleKeys = _deviceSignatures.Keys.Where(k => !activeKeys.Contains(k)).ToList();
                foreach (var k in staleKeys)
                    _deviceSignatures.Remove(k);

                Program.Settings.HotKeyDeviceMap = _deviceSignatures.Count > 0
                    ? JSON.ToJSON(_deviceSignatures, new JSONParameters { UseExtensions = false })
                    : "";
            }
            catch
            {
                // Non-fatal; HotKeys setting remains intact.
            }
        }

        private static void CaptureSignature(HotKey hk)
        {
            if (hk == null || hk.DeviceId == Guid.Empty || hk.Key == Keys.None)
                return;

            var sig = EndpointResolver.GetSignature(hk.DeviceId);
            if (sig != null && sig.IsValid)
                _deviceSignatures[GetComboKey(hk)] = sig;
        }

        private static void PersistHotKeys()
        {
            var hotkeydata = "";
            foreach (var hk in _hotkeys.ToList())
            {
                CaptureSignature(hk);
                hotkeydata += "[" + (int)hk.Key + "," + (int)hk.Modifiers + "," + hk.DeviceId + "]";
            }
            Program.Settings.HotKeys = hotkeydata;
            SaveDeviceSignatures();
        }

        public static bool TryHealHotKey(HotKey hk)
        {
            if (hk == null || hk.DeviceId == Guid.Empty)
                return false;

            bool healed = false;
            lock (_sync)
            {
                if (_isHealing)
                    return false;

                _isHealing = true;
                try
                {
                    EndpointSignature savedSig;
                    _deviceSignatures.TryGetValue(GetComboKey(hk), out savedSig);

                    Guid resolvedId;
                    if (EndpointResolver.TryResolveDeviceId(hk.DeviceId, savedSig, out resolvedId) &&
                        resolvedId != hk.DeviceId)
                    {
                        hk.DeviceId = resolvedId;
                        CaptureSignature(hk);
                        healed = true;
                    }
                    else if (savedSig == null)
                    {
                        CaptureSignature(hk);
                    }
                }
                finally
                {
                    _isHealing = false;
                }
            }

            if (healed && _hotkeys.Contains(hk))
            {
                if (_isRefreshing)
                    PersistHotKeys();
                else
                    SaveHotKeys();
            }

            return healed;
        }

        public static void ReconcileHotKeys()
        {
            bool changed = false;
            bool signaturesChanged = false;

            lock (_sync)
            {
                if (_isHealing)
                    return;

                _isHealing = true;
                try
                {
                    foreach (var hk in _hotkeys.ToList())
                    {
                        var comboKey = GetComboKey(hk);
                        EndpointSignature savedSig;
                        _deviceSignatures.TryGetValue(comboKey, out savedSig);

                        Guid resolvedId;
                        if (EndpointResolver.TryResolveDeviceId(hk.DeviceId, savedSig, out resolvedId) &&
                            resolvedId != hk.DeviceId)
                        {
                            hk.DeviceId = resolvedId;
                            CaptureSignature(hk);
                            changed = true;
                        }
                        else if (savedSig == null)
                        {
                            var sig = EndpointResolver.GetSignature(hk.DeviceId);
                            if (sig != null && sig.IsValid)
                            {
                                _deviceSignatures[comboKey] = sig;
                                signaturesChanged = true;
                            }
                        }
                    }
                }
                finally
                {
                    _isHealing = false;
                }
            }

            if (changed)
            {
                SaveHotKeys();
            }
            else if (signaturesChanged)
            {
                SaveDeviceSignatures();
            }
        }

        public static void ClearAll()
        {
            foreach (var hk in _hotkeys)
            {
                hk.UnregisterHotkey();
            }

            _deviceSignatures.Clear();
            Program.Settings.HotKeys = "";
            Program.Settings.HotKeyDeviceMap = "";
            LoadHotKeys();
            RefreshHotkeys();
        }

        public static void LoadHotKeys()
        {
            try
            {
                foreach (var hk in _hotkeys)
                {
                    hk.UnregisterHotkey();
                }

                _hotkeys.Clear();
                LoadDeviceSignatures();

                var hotkeydata = Program.Settings.HotKeys;
                if (string.IsNullOrEmpty(hotkeydata))
                {
                    RefreshHotkeys();
                    return;
                }

                var entries = hotkeydata.Split(new[] { ",", "[", "]" }, StringSplitOptions.RemoveEmptyEntries);
                var anyHealed = false;
                var anySignatureAdded = false;

                for (var i = 0; i < entries.Length; i++)
                {
                    var key = int.Parse(entries[i++]);
                    var modifiers = int.Parse(entries[i++]);
                    var hk = new HotKey();

                    var r = new Regex(ConfigurationSettings.GUID_REGEX);
                    var matches = r.Matches(entries[i]);
                    if (matches.Count == 0)
                        continue;

                    hk.DeviceId = new Guid(matches[0].ToString());
                    hk.Modifiers = (Modifiers)modifiers;
                    hk.Key = (Keys)key;

                    var comboKey = GetComboKey(hk);
                    EndpointSignature savedSig;
                    _deviceSignatures.TryGetValue(comboKey, out savedSig);

                    var itemHealed = false;
                    Guid resolvedId;
                    if (EndpointResolver.TryResolveDeviceId(hk.DeviceId, savedSig, out resolvedId) &&
                        resolvedId != hk.DeviceId)
                    {
                        hk.DeviceId = resolvedId;
                        itemHealed = true;
                        anyHealed = true;
                    }

                    var currentSig = EndpointResolver.GetSignature(hk.DeviceId);
                    if (currentSig != null && currentSig.IsValid && (savedSig == null || itemHealed))
                    {
                        _deviceSignatures[comboKey] = currentSig;
                        if (savedSig == null)
                            anySignatureAdded = true;
                    }

                    _hotkeys.Add(hk);
                    hk.HotKeyPressed += hk_HotKeyPressed;
                    hk.RegisterHotkey();
                }

                if (anyHealed)
                    SaveHotKeys();
                else if (anySignatureAdded)
                    SaveDeviceSignatures();
            }
            catch
            {
                Program.Settings.HotKeys = "";
            }
        }

        private static void hk_HotKeyPressed(object sender, EventArgs e)
        {
            if (HotKeyPressed != null)
                HotKeyPressed(sender, e);
        }

        public static void SaveHotKeys()
        {
            PersistHotKeys();
            RefreshHotkeys();
        }

        public static bool AddHotKey(HotKey hk)
        {
            //Check that there is no duplicate
            var conflict = GetDuplicateHotKey(hk);
            if (conflict != null)
                return false;

            hk.HotKeyPressed += hk_HotKeyPressed;
            hk.RegisterHotkey();

            if (!hk.IsRegistered)
                return false;

            _hotkeys.Add(hk);
            CaptureSignature(hk);

            SaveHotKeys();
            return true;
        }

        public static void RefreshHotkeys()
        {
            if (_isRefreshing)
                return;

            _isRefreshing = true;
            try
            {
                HotKeys.Clear();
                var filterInvalid = !Program.Settings.ShowUnknownDevicesInHotkeyList;
                var snapshot = _hotkeys.ToList();
                IEnumerable<HotKey> hotkeyList = snapshot;
                if (filterInvalid)
                    hotkeyList = hotkeyList.Where(x => x.Device != null);

                foreach (var k in hotkeyList)
                {
                    HotKeys.Add(k);
                }
            }
            finally
            {
                _isRefreshing = false;
            }
        }

        public static HotKey GetDuplicateHotKey(HotKey hk)
        {
            return _hotkeys.FirstOrDefault(k => hk.Key == k.Key && hk.Modifiers == k.Modifiers);
        }

        public static bool DuplicateHotKey(HotKey hk)
        {
            return GetDuplicateHotKey(hk) != null;
        }

        public static void DeleteHotKey(HotKey hk)
        {
            //Ensure its unregistered
            hk.UnregisterHotkey();
            _hotkeys.Remove(hk);
            _deviceSignatures.Remove(GetComboKey(hk));
            SaveHotKeys();
        }
    }
}
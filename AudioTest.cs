// AudioTest.cs - self-test harness (console). Reuses the REAL AudioService /
// IPolicyConfig interop from AudioSwitcher.cs. Switches the default device to a
// second device, confirms it changed, then restores the ORIGINAL default on all
// three roles so the live system is left exactly as found.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace AudioSwitcher
{
    internal static class TestProgram
    {
        private static readonly PROPERTYKEY PK_Name =
            new PROPERTYKEY(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);

        private static string StateText(uint s)
        {
            switch (s)
            {
                case 1: return "ATIVO";
                case 2: return "DESABILITADO";
                case 4: return "AUSENTE";
                case 8: return "DESCONECTADO";
                default: return "0x" + s.ToString("X");
            }
        }

        private static string ReadName(IMMDevice d)
        {
            IPropertyStore ps = null;
            try
            {
                int hr = d.OpenPropertyStore(0, out ps);
                if (hr != 0 || ps == null) { return ""; }
                PROPERTYKEY k = PK_Name;
                PROPVARIANT pv = new PROPVARIANT();
                hr = ps.GetValue(ref k, out pv);
                if (hr != 0) { return ""; }
                try { string n = pv.GetLpwstr(); return n != null ? n : ""; }
                finally { Ole32.PropVariantClear(ref pv); }
            }
            catch (Exception) { return ""; }
            finally { if (ps != null) { Marshal.ReleaseComObject(ps); } }
        }

        private static void ListAll()
        {
            MMDeviceEnumerator eo = null;
            IMMDeviceEnumerator en = null;
            IMMDeviceCollection col = null;
            try
            {
                eo = new MMDeviceEnumerator();
                en = (IMMDeviceEnumerator)eo;
                uint mask = DeviceState.ACTIVE | DeviceState.UNPLUGGED
                          | DeviceState.NOTPRESENT | DeviceState.DISABLED;
                int hr = en.EnumAudioEndpoints(EDataFlow.eRender, mask, out col);
                if (hr != 0 || col == null) { return; }
                uint c;
                col.GetCount(out c);
                Console.WriteLine("All render endpoints (any state): " + c);
                for (uint i = 0; i < c; i++)
                {
                    IMMDevice d = null;
                    try
                    {
                        col.Item(i, out d);
                        if (d == null) { continue; }
                        string id;
                        d.GetId(out id);
                        uint st;
                        d.GetState(out st);
                        Console.WriteLine("  - " + ReadName(d) + "  [" + StateText(st) + "]");
                    }
                    finally { if (d != null) { Marshal.ReleaseComObject(d); } }
                }
            }
            finally
            {
                if (col != null) { Marshal.ReleaseComObject(col); }
                if (eo != null) { Marshal.ReleaseComObject(eo); }
            }
        }

        private static void SetRole(string id, ERole role)
        {
            if (string.IsNullOrEmpty(id)) { return; }
            object o = null;
            IPolicyConfig pc = null;
            try
            {
                o = new CPolicyConfigClient();
                pc = (IPolicyConfig)o;
                int hr = pc.SetDefaultEndpoint(id, role);
                Marshal.ThrowExceptionForHR(hr);
            }
            finally
            {
                if (pc != null && Marshal.IsComObject(pc)) { Marshal.ReleaseComObject(pc); }
            }
        }

        [STAThread]
        public static void Main()
        {
            Console.WriteLine("== AudioSwitcher self-test ==");

            ListAll();
            Console.WriteLine("---");

            List<AudioEndpointInfo> all = AudioService.ListActiveRenderEndpoints();
            Console.WriteLine("Active render endpoints: " + all.Count);
            for (int i = 0; i < all.Count; i++)
            {
                Console.WriteLine("  [" + i + "] " + all[i].FriendlyName);
            }

            string origConsole = AudioService.GetDefaultRenderEndpointId(ERole.eConsole);
            string origMulti = AudioService.GetDefaultRenderEndpointId(ERole.eMultimedia);
            string origComm = AudioService.GetDefaultRenderEndpointId(ERole.eCommunications);
            string origName = AudioService.GetDefaultFriendlyName();
            Console.WriteLine("Original default (multimedia): " + origName);

            if (all.Count < 2)
            {
                Console.WriteLine("RESULT: SKIP (need 2+ active devices to test switching)");
                return;
            }

            string target = null;
            for (int i = 0; i < all.Count; i++)
            {
                if (!string.Equals(all[i].Id, origMulti, StringComparison.OrdinalIgnoreCase))
                {
                    target = all[i].Id;
                    break;
                }
            }

            string targetName = "";
            for (int i = 0; i < all.Count; i++)
            {
                if (string.Equals(all[i].Id, target, StringComparison.OrdinalIgnoreCase))
                {
                    targetName = all[i].FriendlyName;
                }
            }

            Console.WriteLine("Switching default -> " + targetName);
            bool switched = false;
            try
            {
                AudioService.SetDefault(target, true);
                System.Threading.Thread.Sleep(500);
                string afterMulti = AudioService.GetDefaultRenderEndpointId(ERole.eMultimedia);
                string afterComm = AudioService.GetDefaultRenderEndpointId(ERole.eCommunications);
                switched = string.Equals(afterMulti, target, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(afterComm, target, StringComparison.OrdinalIgnoreCase);
                Console.WriteLine("After switch, default = " + AudioService.GetDefaultFriendlyName()
                    + " (multimedia+communication moved: " + switched + ")");
            }
            catch (Exception ex)
            {
                Console.WriteLine("SWITCH ERROR: " + ex.Message);
            }

            // Restore the exact original default on every role.
            Console.WriteLine("Restoring original default -> " + origName);
            try
            {
                SetRole(origConsole, ERole.eConsole);
                SetRole(origMulti, ERole.eMultimedia);
                SetRole(origComm, ERole.eCommunications);
                System.Threading.Thread.Sleep(300);
            }
            catch (Exception ex)
            {
                Console.WriteLine("RESTORE ERROR: " + ex.Message);
            }

            string restored = AudioService.GetDefaultRenderEndpointId(ERole.eMultimedia);
            bool ok = string.Equals(restored, origMulti, StringComparison.OrdinalIgnoreCase);
            Console.WriteLine("Default now = " + AudioService.GetDefaultFriendlyName()
                + " (restored to original: " + ok + ")");

            Console.WriteLine("RESULT: " + ((switched && ok) ? "PASS" : "CHECK") );
        }
    }
}

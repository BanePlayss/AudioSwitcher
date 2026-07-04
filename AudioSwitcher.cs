// AudioSwitcher.cs
// Bandeja do Windows 11 para alternar rapidamente o dispositivo de saida padrao.
//
// Compile (compilador legado in-box, C# 5):
//   C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe ^
//     /target:winexe ^
//     /out:AudioSwitcher.exe ^
//     /reference:System.dll /reference:System.Drawing.dll ^
//     /reference:System.Windows.Forms.dll /reference:System.Core.dll ^
//     AudioSwitcher.cs
//
// ESTRITAMENTE C# 5. Sem interpolacao de string, sem ?. / ??, sem nameof,
// sem membros com =>, sem inicializador de auto-property, sem using static,
// sem out-var, sem tuplas.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AudioSwitcher
{
    // ====================================================================
    //  ENUMS
    // ====================================================================
    internal enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }
    internal enum ERole { eConsole = 0, eMultimedia = 1, eCommunications = 2 }

    internal static class DeviceState
    {
        public const uint ACTIVE = 0x00000001;
        public const uint DISABLED = 0x00000002;
        public const uint NOTPRESENT = 0x00000004;
        public const uint UNPLUGGED = 0x00000008;
        public const uint MASK_ALL = 0x0000000F;
    }

    internal static class Stgm
    {
        public const uint STGM_READ = 0x00000000;
    }

    // ====================================================================
    //  CORE AUDIO INTEROP (MMDevice API) â€” enumerate active render endpoints
    // ====================================================================
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
        public PROPERTYKEY(Guid formatId, uint propertyId)
        {
            this.fmtid = formatId;
            this.pid = propertyId;
        }
    }

    // Layout manual. So lemos um VT_LPWSTR (vt == 31): o ponteiro fica no
    // offset 8 tanto em x86 quanto x64. O campo precisa ser IntPtr.
    [StructLayout(LayoutKind.Explicit)]
    internal struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(2)] public ushort wReserved1;
        [FieldOffset(4)] public ushort wReserved2;
        [FieldOffset(6)] public ushort wReserved3;
        [FieldOffset(8)] public IntPtr pointerValue; // pwszVal para VT_LPWSTR
        [FieldOffset(8)] public long longValue;       // ancora de padding

        public const ushort VT_EMPTY = 0;
        public const ushort VT_LPWSTR = 31;

        public string GetLpwstr()
        {
            if (this.vt == VT_LPWSTR && this.pointerValue != IntPtr.Zero)
            {
                return Marshal.PtrToStringUni(this.pointerValue);
            }
            return null;
        }
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint cProps);

        [PreserveSig]
        int GetAt(uint iProp, out PROPERTYKEY pkey);

        [PreserveSig]
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);

        [PreserveSig]
        int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);

        [PreserveSig]
        int Commit();
    }

    // IID D666063F-... ; ordem do vtable: Activate, OpenPropertyStore, GetId, GetState.
    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig]
        int Activate(
            ref Guid iid,
            uint dwClsCtx,
            IntPtr pActivationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);

        [PreserveSig]
        int OpenPropertyStore(uint stgmAccess, out IPropertyStore propertyStore);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);

        [PreserveSig]
        int GetState(out uint pdwState);
    }

    // IID 0BD7A1BE-... (NAO D666063F â€” esse e o IMMDevice).
    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out uint cDevices);

        [PreserveSig]
        int Item(uint nDevice, out IMMDevice device);
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(
            EDataFlow dataFlow,
            uint dwStateMask,
            out IMMDeviceCollection devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(
            EDataFlow dataFlow,
            ERole role,
            out IMMDevice endpoint);

        [PreserveSig]
        int GetDevice(
            [MarshalAs(UnmanagedType.LPWStr)] string pwstrId,
            out IMMDevice device);

        // Declarados para manter o vtable fiel mesmo sem uso.
        [PreserveSig]
        int RegisterEndpointNotificationCallback(IntPtr client);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumerator
    {
    }

    internal static class Ole32
    {
        [DllImport("ole32.dll")]
        public static extern int PropVariantClear(ref PROPVARIANT pvar);
    }

    // ====================================================================
    //  IPolicyConfig INTEROP â€” define o endpoint de saida padrao
    // ====================================================================
    [ComImport]
    [Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    internal class CPolicyConfigClient
    {
    }

    // IID f8679f50-... (layout Win7..Win11 canonico). ResetDeviceFormat EXISTE e
    // ocupa o slot 3 -- removê-lo desalinha o vtable e faz SetDefaultEndpoint cair
    // em SetPropertyValue (HRESULT 0x800706F4). Vtable apos IUnknown:
    //   (1)GetMixFormat (2)GetDeviceFormat (3)ResetDeviceFormat (4)SetDeviceFormat
    //   (5)GetProcessingPeriod (6)SetProcessingPeriod (7)GetShareMode (8)SetShareMode
    //   (9)GetPropertyValue (10)SetPropertyValue (11)SetDefaultEndpoint
    //   (12)SetEndpointVisibility.
    [ComImport]
    [Guid("f8679f50-850a-41cf-9c72-430f290290c8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPolicyConfig
    {
        [PreserveSig]
        int GetMixFormat(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceId,
            IntPtr ppFormat);

        [PreserveSig]
        int GetDeviceFormat(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceId,
            [MarshalAs(UnmanagedType.Bool)] bool bDefault,
            IntPtr ppFormat);

        // CRITICO: ResetDeviceFormat E um metodo REAL do vtable do IPolicyConfig
        // (IID f8679f50-...). Remove-lo desloca SetDefaultEndpoint um slot para
        // cima -> a chamada cai em SetPropertyValue, que espera um ponteiro
        // nao-nulo -> HRESULT 0x800706F4 (RPC_X_NULL_REF_POINTER). NAO REMOVER.
        [PreserveSig]
        int ResetDeviceFormat(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceId);

        [PreserveSig]
        int SetDeviceFormat(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceId,
            IntPtr pEndpointFormat,
            IntPtr pMixFormat);

        [PreserveSig]
        int GetProcessingPeriod(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceId,
            [MarshalAs(UnmanagedType.Bool)] bool bDefault,
            IntPtr pmftDefaultPeriod,
            IntPtr pmftMinimumPeriod);

        [PreserveSig]
        int SetProcessingPeriod(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceId,
            IntPtr pmftPeriod);

        [PreserveSig]
        int GetShareMode(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceId,
            IntPtr pMode);

        [PreserveSig]
        int SetShareMode(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceId,
            IntPtr mode);

        [PreserveSig]
        int GetPropertyValue(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceId,
            [MarshalAs(UnmanagedType.Bool)] bool bFxStore,
            IntPtr key,
            IntPtr pv);

        [PreserveSig]
        int SetPropertyValue(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceId,
            [MarshalAs(UnmanagedType.Bool)] bool bFxStore,
            IntPtr key,
            IntPtr pv);

        // SetDefaultEndpoint = 11o metodo do vtable (10 metodos antes dele:
        // GetMixFormat, GetDeviceFormat, ResetDeviceFormat, SetDeviceFormat,
        // GetProcessingPeriod, SetProcessingPeriod, GetShareMode, SetShareMode,
        // GetPropertyValue, SetPropertyValue).
        [PreserveSig]
        int SetDefaultEndpoint(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceId,
            ERole role);

        [PreserveSig]
        int SetEndpointVisibility(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceId,
            [MarshalAs(UnmanagedType.Bool)] bool bVisible);
    }

    // ====================================================================
    //  REGISTRO DE ENDPOINT (id + nome amigavel)
    // ====================================================================
    internal sealed class AudioEndpointInfo
    {
        private readonly string _id;
        private readonly string _friendlyName;

        public AudioEndpointInfo(string id, string friendlyName)
        {
            _id = id;
            _friendlyName = friendlyName;
        }

        public string Id { get { return _id; } }
        public string FriendlyName { get { return _friendlyName; } }

        public override string ToString()
        {
            return string.Format("{0}  [{1}]", _friendlyName, _id);
        }
    }

    // ====================================================================
    //  CAMADA DE AUDIO â€” enumeracao, padrao atual e troca
    // ====================================================================
    internal static class AudioService
    {
        private static readonly PROPERTYKEY PKEY_Device_FriendlyName =
            new PROPERTYKEY(
                new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);

        // Lista todos os endpoints de saida (render) ATIVOS.
        public static List<AudioEndpointInfo> ListActiveRenderEndpoints()
        {
            List<AudioEndpointInfo> result = new List<AudioEndpointInfo>();

            MMDeviceEnumerator enumObj = null;
            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection collection = null;
            try
            {
                enumObj = new MMDeviceEnumerator();
                enumerator = (IMMDeviceEnumerator)enumObj;

                int hr = enumerator.EnumAudioEndpoints(
                    EDataFlow.eRender, DeviceState.ACTIVE, out collection);
                if (hr != 0 || collection == null)
                {
                    return result;
                }

                uint count;
                hr = collection.GetCount(out count);
                if (hr != 0)
                {
                    return result;
                }

                for (uint i = 0; i < count; i++)
                {
                    IMMDevice device = null;
                    try
                    {
                        hr = collection.Item(i, out device);
                        if (hr != 0 || device == null)
                        {
                            continue;
                        }

                        string id = ReadDeviceId(device);
                        if (string.IsNullOrEmpty(id))
                        {
                            continue;
                        }
                        string name = ReadFriendlyName(device);
                        if (string.IsNullOrEmpty(name))
                        {
                            name = id;
                        }
                        result.Add(new AudioEndpointInfo(id, name));
                    }
                    finally
                    {
                        if (device != null)
                        {
                            Marshal.ReleaseComObject(device);
                        }
                    }
                }
            }
            finally
            {
                if (collection != null)
                {
                    Marshal.ReleaseComObject(collection);
                }
                if (enumObj != null)
                {
                    Marshal.ReleaseComObject(enumObj);
                }
            }

            return result;
        }

        // Id do endpoint de saida padrao para a role dada. null se nao houver.
        public static string GetDefaultRenderEndpointId(ERole role)
        {
            MMDeviceEnumerator enumObj = null;
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            try
            {
                enumObj = new MMDeviceEnumerator();
                enumerator = (IMMDeviceEnumerator)enumObj;

                int hr = enumerator.GetDefaultAudioEndpoint(
                    EDataFlow.eRender, role, out device);

                const int ERROR_NOT_FOUND_HR = unchecked((int)0x80070490);
                if (hr == ERROR_NOT_FOUND_HR)
                {
                    return null;
                }
                if (hr != 0 || device == null)
                {
                    return null;
                }
                return ReadDeviceId(device);
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                if (device != null)
                {
                    Marshal.ReleaseComObject(device);
                }
                if (enumObj != null)
                {
                    Marshal.ReleaseComObject(enumObj);
                }
            }
        }

        // Nome amigavel do padrao atual (eMultimedia). String vazia se nao houver.
        public static string GetDefaultFriendlyName()
        {
            string id = GetDefaultRenderEndpointId(ERole.eMultimedia);
            if (string.IsNullOrEmpty(id))
            {
                return "";
            }
            List<AudioEndpointInfo> all = ListActiveRenderEndpoints();
            for (int i = 0; i < all.Count; i++)
            {
                if (string.Equals(all[i].Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    return all[i].FriendlyName;
                }
            }
            return "";
        }

        // Define o endpoint como padrao. Console+Multimedia sempre; Comunicacao
        // tambem quando allRoles == true.
        public static void SetDefault(string deviceId, bool allRoles)
        {
            if (string.IsNullOrEmpty(deviceId))
            {
                throw new ArgumentException("deviceId vazio.", "deviceId");
            }

            object comObject = null;
            IPolicyConfig policyConfig = null;
            try
            {
                comObject = new CPolicyConfigClient();
                policyConfig = (IPolicyConfig)comObject;

                int hr;

                hr = policyConfig.SetDefaultEndpoint(deviceId, ERole.eConsole);
                Marshal.ThrowExceptionForHR(hr);

                hr = policyConfig.SetDefaultEndpoint(deviceId, ERole.eMultimedia);
                Marshal.ThrowExceptionForHR(hr);

                if (allRoles)
                {
                    hr = policyConfig.SetDefaultEndpoint(deviceId, ERole.eCommunications);
                    Marshal.ThrowExceptionForHR(hr);
                }
            }
            finally
            {
                if (policyConfig != null && Marshal.IsComObject(policyConfig))
                {
                    Marshal.ReleaseComObject(policyConfig);
                }
                if (comObject != null
                    && !object.ReferenceEquals(comObject, policyConfig)
                    && Marshal.IsComObject(comObject))
                {
                    Marshal.ReleaseComObject(comObject);
                }
            }
        }

        // --- internos ---------------------------------------------------

        private static string ReadDeviceId(IMMDevice device)
        {
            string id;
            int hr = device.GetId(out id);
            if (hr != 0)
            {
                return null;
            }
            return id;
        }

        private static string ReadFriendlyName(IMMDevice device)
        {
            IPropertyStore store = null;
            try
            {
                int hr = device.OpenPropertyStore(Stgm.STGM_READ, out store);
                if (hr != 0 || store == null)
                {
                    return string.Empty;
                }

                PROPERTYKEY key = PKEY_Device_FriendlyName;
                PROPVARIANT pv = new PROPVARIANT();
                hr = store.GetValue(ref key, out pv);
                if (hr != 0)
                {
                    return string.Empty;
                }

                try
                {
                    string name = pv.GetLpwstr();
                    return name != null ? name : string.Empty;
                }
                finally
                {
                    Ole32.PropVariantClear(ref pv);
                }
            }
            catch (Exception)
            {
                return string.Empty;
            }
            finally
            {
                if (store != null)
                {
                    Marshal.ReleaseComObject(store);
                }
            }
        }
    }

    // ====================================================================
    //  1. ENTRY POINT + MUTEX DE INSTANCIA UNICA
    // ====================================================================
    internal static class Program
    {
        private const string MutexName =
            "Local\\AudioSwitcher_{8E1F4C7A-2B19-44D2-9C3A-7F5E0D6A1B22}";

        private static Mutex _mutex;

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            _mutex = new Mutex(true, MutexName, out createdNew);

            if (!createdNew)
            {
                // Ja ha uma instancia: sai em silencio.
                return;
            }

            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                using (TrayContext ctx = new TrayContext())
                {
                    Application.Run(ctx);
                }
            }
            finally
            {
                if (_mutex != null)
                {
                    try { _mutex.ReleaseMutex(); }
                    catch (ApplicationException) { }
                    _mutex.Dispose();
                    _mutex = null;
                }
            }
        }
    }

    // ====================================================================
    //  2 + 4 + 5 + 6 + 7. CONTEXTO DA BANDEJA
    // ====================================================================
    internal sealed class TrayContext : ApplicationContext
    {
        private readonly HiddenMessageForm _form;
        private readonly NotifyIcon _notify;
        private readonly Config _config;

        private Icon _trayIcon;
        private IntPtr _trayIconHandle;

        // Reflete em qual lado a ultima troca caiu, so para colorir o icone.
        private bool _onDeviceA = true;

        // Indica se o atalho global Ctrl+Alt+S esta registrado neste momento.
        private bool _hotkeyAvailable = true;

        public TrayContext()
        {
            _config = Config.Load();

            _form = new HiddenMessageForm();
            _form.HotkeyPressed += new EventHandler(OnHotkeyPressed);
            _form.HotkeyUnavailable += new EventHandler(OnHotkeyUnavailable);

            _notify = new NotifyIcon();
            _notify.Text = "AudioSwitcher";
            _notify.Visible = true;
            _notify.MouseClick += new MouseEventHandler(OnTrayMouseClick);

            // Menu reconstruido a cada abertura para refletir o estado vivo.
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Opening += new System.ComponentModel.CancelEventHandler(OnMenuOpening);
            _notify.ContextMenuStrip = menu;

            RebuildIcon();

            // Aplica preferencia persistida de autostart (sincroniza o registro,
            // curando o path se o exe foi movido/renomeado desde o ultimo logon).
            if (_config.StartWithWindows)
            {
                AutostartManager.Enable();
            }

            EnsureConfiguredPair();

            _form.EnsureHandle();
        }

        // â”€â”€ par de troca: auto-escolhe os dois primeiros se vazio â”€â”€â”€â”€â”€â”€â”€â”€
        private void EnsureConfiguredPair()
        {
            try
            {
                List<AudioEndpointInfo> all = AudioService.ListActiveRenderEndpoints();

                bool aValid = !string.IsNullOrEmpty(_config.DeviceAId)
                    && ContainsId(all, _config.DeviceAId);
                bool bValid = !string.IsNullOrEmpty(_config.DeviceBId)
                    && ContainsId(all, _config.DeviceBId);

                bool changed = false;

                if (!aValid)
                {
                    string pick = FirstIdNot(all, _config.DeviceBId);
                    if (pick != null)
                    {
                        _config.DeviceAId = pick;
                        changed = true;
                        aValid = true;
                    }
                }
                if (!bValid)
                {
                    string pick = FirstIdNot(all, _config.DeviceAId);
                    if (pick != null)
                    {
                        _config.DeviceBId = pick;
                        changed = true;
                    }
                }

                if (changed)
                {
                    _config.Save();
                }
            }
            catch (Exception)
            {
                // Enumeracao transiente pode falhar; ignora sem quebrar a bandeja.
            }
        }

        private static bool ContainsId(List<AudioEndpointInfo> list, string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return false;
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static string FirstIdNot(List<AudioEndpointInfo> list, string excludeId)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.IsNullOrEmpty(excludeId)
                    || !string.Equals(list[i].Id, excludeId, StringComparison.OrdinalIgnoreCase))
                {
                    return list[i].Id;
                }
            }
            return null;
        }

        private static string NameForId(List<AudioEndpointInfo> list, string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return "";
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    return list[i].FriendlyName;
                }
            }
            return "";
        }

        // â”€â”€ icone desenhado em runtime â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
        private void RebuildIcon()
        {
            DisposeTrayIcon();

            Bitmap bmp = new Bitmap(32, 32);
            try
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);

                    Color tone1 = _onDeviceA
                        ? Color.FromArgb(255, 215, 100, 20)   // laranja = A
                        : Color.FromArgb(255, 60, 140, 220);  // azul = B
                    Color tone2 = Color.FromArgb(255, 40, 32, 28);

                    using (SolidBrush body = new SolidBrush(tone2))
                    using (SolidBrush cone = new SolidBrush(tone1))
                    using (Pen wave = new Pen(tone1, 2f))
                    {
                        g.FillRectangle(body, 6, 12, 6, 8);
                        Point[] tri = new Point[3];
                        tri[0] = new Point(12, 12);
                        tri[1] = new Point(20, 6);
                        tri[2] = new Point(20, 26);
                        g.FillPolygon(cone, tri);
                        g.DrawArc(wave, 18, 8, 8, 16, -60, 120);
                        g.DrawArc(wave, 20, 4, 12, 24, -55, 110);
                    }
                }

                _trayIconHandle = bmp.GetHicon();
                _trayIcon = Icon.FromHandle(_trayIconHandle);
                _notify.Icon = _trayIcon;
            }
            finally
            {
                bmp.Dispose();
            }

            UpdateTrayTooltip();
        }

        // Tooltip reflete disponibilidade do atalho (fallback descobrivel).
        private void UpdateTrayTooltip()
        {
            if (_notify == null)
            {
                return;
            }
            // NotifyIcon.Text tem limite de 63 chars; mantemos curto.
            _notify.Text = _hotkeyAvailable
                ? "AudioSwitcher (Ctrl+Alt+S)"
                : "AudioSwitcher - atalho indisponivel; clique aqui";
        }

        private void DisposeTrayIcon()
        {
            if (_notify != null)
            {
                _notify.Icon = null;
            }
            if (_trayIcon != null)
            {
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            if (_trayIconHandle != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(_trayIconHandle);
                _trayIconHandle = IntPtr.Zero;
            }
        }

        // â”€â”€ menu dinamico (requisito 7) â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
        private void OnMenuOpening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            ContextMenuStrip menu = _notify.ContextMenuStrip;
            if (menu == null)
            {
                e.Cancel = true;
                return;
            }

            menu.Items.Clear();

            List<AudioEndpointInfo> all;
            try
            {
                all = AudioService.ListActiveRenderEndpoints();
            }
            catch (Exception)
            {
                all = new List<AudioEndpointInfo>();
            }

            string defId = AudioService.GetDefaultRenderEndpointId(ERole.eMultimedia);
            string defName = NameForId(all, defId);
            if (string.IsNullOrEmpty(defName))
            {
                defName = "(nenhum)";
            }

            // Cabecalho desabilitado com o padrao atual.
            ToolStripMenuItem header = new ToolStripMenuItem("Padrao: " + defName);
            header.Enabled = false;
            menu.Items.Add(header);

            // Aviso quando o atalho global esta indisponivel.
            if (!_hotkeyAvailable)
            {
                ToolStripMenuItem hkWarn = new ToolStripMenuItem(
                    "Atalho Ctrl+Alt+S indisponivel (use o clique no icone)");
                hkWarn.Enabled = false;
                menu.Items.Add(hkWarn);
            }

            menu.Items.Add(new ToolStripSeparator());

            // Um item clicavel por dispositivo ativo (marcado = padrao atual).
            for (int i = 0; i < all.Count; i++)
            {
                AudioEndpointInfo ep = all[i];
                ToolStripMenuItem devItem = new ToolStripMenuItem(ep.FriendlyName);
                devItem.Tag = ep.Id;
                devItem.Checked = !string.IsNullOrEmpty(defId)
                    && string.Equals(ep.Id, defId, StringComparison.OrdinalIgnoreCase);
                devItem.Click += new EventHandler(OnDeviceItemClicked);
                menu.Items.Add(devItem);
            }

            menu.Items.Add(new ToolStripSeparator());

            // Submenu do par de troca rapida.
            ToolStripMenuItem pairMenu =
                new ToolStripMenuItem("Par de troca rapida (Ctrl+Alt+S)");

            ToolStripMenuItem subA = new ToolStripMenuItem("Dispositivo A");
            ToolStripMenuItem subB = new ToolStripMenuItem("Dispositivo B");

            for (int i = 0; i < all.Count; i++)
            {
                AudioEndpointInfo ep = all[i];

                ToolStripMenuItem ia = new ToolStripMenuItem(ep.FriendlyName);
                ia.Tag = ep.Id;
                ia.Checked = string.Equals(ep.Id, _config.DeviceAId,
                    StringComparison.OrdinalIgnoreCase);
                ia.Click += new EventHandler(OnSelectDeviceA);
                subA.DropDownItems.Add(ia);

                ToolStripMenuItem ib = new ToolStripMenuItem(ep.FriendlyName);
                ib.Tag = ep.Id;
                ib.Checked = string.Equals(ep.Id, _config.DeviceBId,
                    StringComparison.OrdinalIgnoreCase);
                ib.Click += new EventHandler(OnSelectDeviceB);
                subB.DropDownItems.Add(ib);
            }

            pairMenu.DropDownItems.Add(subA);
            pairMenu.DropDownItems.Add(subB);
            menu.Items.Add(pairMenu);

            // Trocar tambem comunicacao.
            ToolStripMenuItem commItem =
                new ToolStripMenuItem("Trocar tambem comunicacao (Discord/voz)");
            commItem.Checked = _config.SwitchAllRoles;
            commItem.CheckOnClick = true;
            commItem.Click += new EventHandler(OnToggleAllRoles);
            menu.Items.Add(commItem);

            // Som por app.
            ToolStripMenuItem appVol =
                new ToolStripMenuItem("Som por app (Discord no fone)...");
            appVol.Click += new EventHandler(OnOpenSoundPage);
            menu.Items.Add(appVol);

            // Iniciar com o Windows.
            ToolStripMenuItem startupItem =
                new ToolStripMenuItem("Iniciar com o Windows");
            startupItem.Checked = AutostartManager.IsEnabled();
            startupItem.CheckOnClick = true;
            startupItem.Click += new EventHandler(OnToggleAutostart);
            menu.Items.Add(startupItem);

            menu.Items.Add(new ToolStripSeparator());

            // Ajuda.
            ToolStripMenuItem helpItem = new ToolStripMenuItem("Ajuda");
            helpItem.Click += new EventHandler(OnHelp);
            menu.Items.Add(helpItem);

            // Sair.
            ToolStripMenuItem exitItem = new ToolStripMenuItem("Sair");
            exitItem.Click += new EventHandler(OnExitClicked);
            menu.Items.Add(exitItem);

            e.Cancel = false;
        }

        // â”€â”€ handlers â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
        private void OnHotkeyPressed(object sender, EventArgs e)
        {
            DoToggle();
        }

        private void OnHotkeyUnavailable(object sender, EventArgs e)
        {
            _hotkeyAvailable = false;
            UpdateTrayTooltip();
            ShowBalloon("AudioSwitcher",
                "Atalho Ctrl+Alt+S indisponivel (em uso por outro app). "
                + "Use o clique no icone ou o menu.");
        }

        private void OnTrayMouseClick(object sender, MouseEventArgs e)
        {
            // Clique esquerdo alterna; direito deixa o ContextMenuStrip abrir.
            if (e.Button == MouseButtons.Left)
            {
                DoToggle();
            }
        }

        private void OnDeviceItemClicked(object sender, EventArgs e)
        {
            ToolStripMenuItem item = sender as ToolStripMenuItem;
            if (item == null)
            {
                return;
            }
            string id = item.Tag as string;
            ApplyDefault(id);
        }

        private void OnSelectDeviceA(object sender, EventArgs e)
        {
            ToolStripMenuItem item = sender as ToolStripMenuItem;
            if (item == null)
            {
                return;
            }
            _config.DeviceAId = item.Tag as string;

            // A e B nao podem ser o mesmo dispositivo: empurra B para outro ativo.
            if (!string.IsNullOrEmpty(_config.DeviceAId)
                && string.Equals(_config.DeviceAId, _config.DeviceBId,
                    StringComparison.OrdinalIgnoreCase))
            {
                List<AudioEndpointInfo> all = AudioService.ListActiveRenderEndpoints();
                string other = FirstIdNot(all, _config.DeviceAId);
                if (other != null)
                {
                    _config.DeviceBId = other;
                }
                else
                {
                    _config.DeviceBId = "";
                    ShowBalloon("AudioSwitcher",
                        "A e B nao podem ser o mesmo dispositivo.");
                }
            }

            _config.Save();
        }

        private void OnSelectDeviceB(object sender, EventArgs e)
        {
            ToolStripMenuItem item = sender as ToolStripMenuItem;
            if (item == null)
            {
                return;
            }
            _config.DeviceBId = item.Tag as string;

            // A e B nao podem ser o mesmo dispositivo: empurra A para outro ativo.
            if (!string.IsNullOrEmpty(_config.DeviceBId)
                && string.Equals(_config.DeviceBId, _config.DeviceAId,
                    StringComparison.OrdinalIgnoreCase))
            {
                List<AudioEndpointInfo> all = AudioService.ListActiveRenderEndpoints();
                string other = FirstIdNot(all, _config.DeviceBId);
                if (other != null)
                {
                    _config.DeviceAId = other;
                }
                else
                {
                    _config.DeviceAId = "";
                    ShowBalloon("AudioSwitcher",
                        "A e B nao podem ser o mesmo dispositivo.");
                }
            }

            _config.Save();
        }

        private void OnToggleAllRoles(object sender, EventArgs e)
        {
            ToolStripMenuItem item = sender as ToolStripMenuItem;
            _config.SwitchAllRoles = (item != null) && item.Checked;
            _config.Save();
        }

        // â”€â”€ logica de troca â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
        private void DoToggle()
        {
            try
            {
                List<AudioEndpointInfo> all = AudioService.ListActiveRenderEndpoints();

                // Garante que A/B existem (auto-pick se preciso).
                bool aValid = ContainsId(all, _config.DeviceAId);
                bool bValid = ContainsId(all, _config.DeviceBId);
                if (!aValid)
                {
                    _config.DeviceAId = FirstIdNot(all, _config.DeviceBId);
                    aValid = !string.IsNullOrEmpty(_config.DeviceAId);
                }
                if (!bValid)
                {
                    _config.DeviceBId = FirstIdNot(all, _config.DeviceAId);
                    bValid = !string.IsNullOrEmpty(_config.DeviceBId);
                }

                // Auto-cura: se A==B (config legada), separa para um par util.
                if (aValid && bValid
                    && string.Equals(_config.DeviceAId, _config.DeviceBId,
                        StringComparison.OrdinalIgnoreCase))
                {
                    string other = FirstIdNot(all, _config.DeviceAId);
                    if (other != null)
                    {
                        _config.DeviceBId = other;
                    }
                    else
                    {
                        // So existe um dispositivo ativo: nada a alternar.
                        _config.Save();
                        ApplyDefault(_config.DeviceAId);
                        return;
                    }
                }

                _config.Save();

                if (!aValid && !bValid)
                {
                    ShowBalloon("AudioSwitcher",
                        "Nenhum dispositivo de saida ativo encontrado.");
                    return;
                }
                if (!aValid)
                {
                    ApplyDefault(_config.DeviceBId);
                    return;
                }
                if (!bValid)
                {
                    ApplyDefault(_config.DeviceAId);
                    return;
                }

                string current = AudioService.GetDefaultRenderEndpointId(ERole.eMultimedia);

                // Se padrao atual == A -> vai pra B; senao -> vai pra A.
                string target;
                if (!string.IsNullOrEmpty(current)
                    && string.Equals(current, _config.DeviceAId, StringComparison.OrdinalIgnoreCase))
                {
                    target = _config.DeviceBId;
                }
                else
                {
                    target = _config.DeviceAId;
                }

                ApplyDefault(target);
            }
            catch (Exception ex)
            {
                ShowBalloon("AudioSwitcher", "Falha ao alternar: " + ex.Message);
            }
        }

        private void ApplyDefault(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId))
            {
                ShowBalloon("AudioSwitcher", "Dispositivo invalido.");
                return;
            }

            try
            {
                AudioService.SetDefault(deviceId, _config.SwitchAllRoles);

                // Atualiza a cor do icone conforme caiu em A ou B.
                _onDeviceA = string.Equals(deviceId, _config.DeviceAId,
                    StringComparison.OrdinalIgnoreCase);
                RebuildIcon();

                string name = AudioService.GetDefaultFriendlyName();
                if (string.IsNullOrEmpty(name))
                {
                    List<AudioEndpointInfo> all = AudioService.ListActiveRenderEndpoints();
                    name = NameForId(all, deviceId);
                }
                if (string.IsNullOrEmpty(name))
                {
                    name = deviceId;
                }

                ShowBalloon("AudioSwitcher", "Som agora em: " + name);
            }
            catch (Exception ex)
            {
                ShowBalloon("AudioSwitcher", "Falha ao trocar: " + ex.Message);
            }
        }

        private void ShowBalloon(string title, string text)
        {
            _notify.BalloonTipTitle = title;
            _notify.BalloonTipText = text;
            _notify.BalloonTipIcon = ToolTipIcon.Info;
            _notify.ShowBalloonTip(3000);
        }

        private void OnOpenSoundPage(object sender, EventArgs e)
        {
            try
            {
                System.Diagnostics.ProcessStartInfo psi =
                    new System.Diagnostics.ProcessStartInfo("ms-settings:apps-volume");
                psi.UseShellExecute = true;
                System.Diagnostics.Process.Start(psi);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Nao foi possivel abrir as configuracoes: " + ex.Message,
                    "AudioSwitcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OnToggleAutostart(object sender, EventArgs e)
        {
            ToolStripMenuItem item = sender as ToolStripMenuItem;
            bool wanted = (item != null) && item.Checked;

            if (wanted)
            {
                AutostartManager.Enable();
            }
            else
            {
                AutostartManager.Disable();
            }

            _config.StartWithWindows = wanted;
            _config.Save();
        }

        private void OnHelp(object sender, EventArgs e)
        {
            string msg =
                "AudioSwitcher - troca rapida de saida de som" + Environment.NewLine +
                Environment.NewLine +
                "- Ctrl+Alt+S alterna entre os dois dispositivos do par." + Environment.NewLine +
                "- Clique no icone da bandeja tambem alterna." + Environment.NewLine +
                "- Clique direito escolhe qualquer dispositivo e configura o par." + Environment.NewLine +
                Environment.NewLine +
                "Discord no fone enquanto a musica toca na caixinha:" + Environment.NewLine +
                "deixe a caixinha como padrao e, no Discord em Voz e Video," + Environment.NewLine +
                "escolha o headset como saida. Ou use 'Som por app' para" + Environment.NewLine +
                "direcionar o Discord ao fone sem mexer no resto do sistema.";

            MessageBox.Show(msg, "Ajuda - AudioSwitcher",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void OnExitClicked(object sender, EventArgs e)
        {
            ExitThread();
        }

        // â”€â”€ cleanup â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
        protected override void ExitThreadCore()
        {
            if (_notify != null)
            {
                _notify.Visible = false;
            }
            base.ExitThreadCore();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_notify != null)
                {
                    _notify.Visible = false;
                    if (_notify.ContextMenuStrip != null)
                    {
                        _notify.ContextMenuStrip.Dispose();
                    }
                    _notify.Dispose();
                }
                DisposeTrayIcon();
                if (_form != null)
                {
                    _form.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }

    // ====================================================================
    //  2 + 4. FORM OCULTO: HWND para hotkey global e WM_HOTKEY
    // ====================================================================
    internal sealed class HiddenMessageForm : Form
    {
        private const int HOTKEY_ID = 0xB001;

        // Flag de "registrado contra o handle ATUAL". Cada transicao de handle
        // (HWND recriado por mudanca em CreateParams etc.) re-registra; assim o
        // atalho nao fica preso a um HWND ja destruido.
        private bool _hotkeyRegistered;

        public event EventHandler HotkeyPressed;
        // Emitido quando o registro do atalho falha em definitivo.
        public event EventHandler HotkeyUnavailable;

        public HiddenMessageForm()
        {
            this.FormBorderStyle = FormBorderStyle.None;
            this.ShowInTaskbar = false;
            this.WindowState = FormWindowState.Minimized;
            this.StartPosition = FormStartPosition.Manual;
            this.Location = new Point(-32000, -32000);
            this.Size = new Size(1, 1);
            this.Opacity = 0d;
            this.Visible = false;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle = cp.ExStyle | NativeMethods.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        public void EnsureHandle()
        {
            if (!this.IsHandleCreated)
            {
                this.CreateHandle();
            }
        }

        protected override void SetVisibleCore(bool value)
        {
            base.SetVisibleCore(false);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Sempre re-registra contra o handle atual (sem early-return).
            RegisterChord();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            // Libera o registro ANTES do HWND sumir, contra o handle ainda valido.
            if (_hotkeyRegistered && this.IsHandleCreated)
            {
                NativeMethods.UnregisterHotKey(this.Handle, HOTKEY_ID);
            }
            _hotkeyRegistered = false;
            base.OnHandleDestroyed(e);
        }

        private void RegisterChord()
        {
            // Caso este handle ja tenha um registro (defensivo), solta primeiro.
            if (_hotkeyRegistered)
            {
                NativeMethods.UnregisterHotKey(this.Handle, HOTKEY_ID);
                _hotkeyRegistered = false;
            }

            // Ctrl + Alt + S, sem auto-repeat.
            uint mods = NativeMethods.MOD_CONTROL
                      | NativeMethods.MOD_ALT
                      | NativeMethods.MOD_NOREPEAT;
            uint vk = 0x53; // 'S'

            _hotkeyRegistered =
                NativeMethods.RegisterHotKey(this.Handle, HOTKEY_ID, mods, vk);

            if (!_hotkeyRegistered)
            {
                mods = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT;
                _hotkeyRegistered =
                    NativeMethods.RegisterHotKey(this.Handle, HOTKEY_ID, mods, vk);
            }

            if (!_hotkeyRegistered)
            {
                // Falha definitiva: avisa quem escuta (a bandeja) para dar feedback.
                EventHandler h = this.HotkeyUnavailable;
                if (h != null)
                {
                    h(this, EventArgs.Empty);
                }
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == HOTKEY_ID)
                {
                    EventHandler h = this.HotkeyPressed;
                    if (h != null)
                    {
                        h(this, EventArgs.Empty);
                    }
                    return;
                }
            }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _hotkeyRegistered && this.IsHandleCreated)
            {
                NativeMethods.UnregisterHotKey(this.Handle, HOTKEY_ID);
                _hotkeyRegistered = false;
            }
            base.Dispose(disposing);
        }
    }

    // ====================================================================
    //  AUTOSTART via HKCU\...\Run
    // ====================================================================
    internal static class AutostartManager
    {
        private const string RunKey =
            @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "AudioSwitcher";

        public static void Enable()
        {
            RegistryKey key = null;
            try
            {
                key = Registry.CurrentUser.OpenSubKey(RunKey, true);
                if (key == null)
                {
                    key = Registry.CurrentUser.CreateSubKey(RunKey);
                }
                if (key != null)
                {
                    string path = "\"" + Application.ExecutablePath + "\"";
                    key.SetValue(ValueName, path, RegistryValueKind.String);
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                if (key != null)
                {
                    key.Close();
                }
            }
        }

        public static void Disable()
        {
            RegistryKey key = null;
            try
            {
                key = Registry.CurrentUser.OpenSubKey(RunKey, true);
                if (key != null)
                {
                    object existing = key.GetValue(ValueName);
                    if (existing != null)
                    {
                        key.DeleteValue(ValueName, false);
                    }
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                if (key != null)
                {
                    key.Close();
                }
            }
        }

        // True apenas se o valor Run existe E aponta para o exe atual. Assim o
        // menu reflete a realidade quando o exe foi movido/renomeado.
        public static bool IsEnabled()
        {
            RegistryKey key = null;
            try
            {
                key = Registry.CurrentUser.OpenSubKey(RunKey, false);
                if (key == null)
                {
                    return false;
                }
                object existing = key.GetValue(ValueName);
                if (existing == null)
                {
                    return false;
                }

                string stored = existing.ToString();
                if (stored == null)
                {
                    return false;
                }
                stored = stored.Trim();

                // Remove aspas externas, se houver.
                if (stored.Length >= 2
                    && stored[0] == '"'
                    && stored[stored.Length - 1] == '"')
                {
                    stored = stored.Substring(1, stored.Length - 2);
                }

                return string.Equals(stored, Application.ExecutablePath,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                if (key != null)
                {
                    key.Close();
                }
            }
        }
    }

    // ====================================================================
    //  8. CONFIG: %APPDATA%\AudioSwitcher\config.txt (key=value)
    // ====================================================================
    internal sealed class Config
    {
        public string DeviceAId;
        public string DeviceBId;
        public bool SwitchAllRoles;
        public bool StartWithWindows;

        public Config()
        {
            this.DeviceAId = "";
            this.DeviceBId = "";
            this.SwitchAllRoles = true; // default true: troca total
            this.StartWithWindows = false;
        }

        private static string GetConfigDir()
        {
            string appData =
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "AudioSwitcher");
        }

        private static string GetConfigPath()
        {
            return Path.Combine(GetConfigDir(), "config.txt");
        }

        public static Config Load()
        {
            Config cfg = new Config();
            bool sawSwitchAllRoles = false;
            try
            {
                string path = GetConfigPath();
                if (!File.Exists(path))
                {
                    return cfg;
                }

                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (line == null)
                    {
                        continue;
                    }
                    line = line.Trim();
                    if (line.Length == 0 || line[0] == '#')
                    {
                        continue;
                    }

                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                    {
                        continue;
                    }

                    string keyName = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();

                    if (string.Equals(keyName, "deviceA", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.DeviceAId = val;
                    }
                    else if (string.Equals(keyName, "deviceB", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.DeviceBId = val;
                    }
                    else if (string.Equals(keyName, "switchAllRoles", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.SwitchAllRoles = ParseBool(val);
                        sawSwitchAllRoles = true;
                    }
                    else if (string.Equals(keyName, "startWithWindows", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.StartWithWindows = ParseBool(val);
                    }
                }

                // Mantem default true se a chave nao estava presente.
                if (!sawSwitchAllRoles)
                {
                    cfg.SwitchAllRoles = true;
                }
            }
            catch (Exception)
            {
            }
            return cfg;
        }

        public void Save()
        {
            try
            {
                string dir = GetConfigDir();
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# AudioSwitcher config (key=value)");
                sb.AppendLine("deviceA=" + Safe(this.DeviceAId));
                sb.AppendLine("deviceB=" + Safe(this.DeviceBId));
                sb.AppendLine("switchAllRoles=" + (this.SwitchAllRoles ? "true" : "false"));
                sb.AppendLine("startWithWindows=" + (this.StartWithWindows ? "true" : "false"));

                File.WriteAllText(GetConfigPath(), sb.ToString(), Encoding.UTF8);
            }
            catch (Exception)
            {
            }
        }

        private static string Safe(string s)
        {
            if (s == null)
            {
                return "";
            }
            return s.Replace("\r", " ").Replace("\n", " ");
        }

        private static bool ParseBool(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return false;
            }
            s = s.Trim().ToLower(CultureInfo.InvariantCulture);
            return s == "true" || s == "1" || s == "yes" || s == "on";
        }
    }

    // ====================================================================
    //  P/INVOKE + CONSTANTES
    // ====================================================================
    internal static class NativeMethods
    {
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint MOD_WIN = 0x0008;
        public const uint MOD_NOREPEAT = 0x4000;

        public const int WM_HOTKEY = 0x0312;

        public const int WS_EX_TOOLWINDOW = 0x00000080;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr hIcon);
    }
}
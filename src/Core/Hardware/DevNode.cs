using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace TuneForge.Core.Hardware
{
    /// <summary>The width and speed of a PCI Express connection: what it runs at now and what it could do.</summary>
    public class PcieLink
    {
        public int Gen, Width, MaxGen, MaxWidth;

        /// <summary>True when the device got fewer lanes than it can use. Speed is left out: it drops on purpose when idle.</summary>
        public bool Narrow { get { return Width > 0 && MaxWidth > 0 && Width < MaxWidth; } }

        public static string Text(int gen, int width)
        {
            if (gen <= 0 && width <= 0) return "";
            if (width <= 0) return "PCIe " + gen + ".0";
            return gen <= 0 ? "PCIe x" + width : "PCIe " + gen + ".0 x" + width;
        }
        public string Now { get { return Text(Gen, Width); } }
        public string Best { get { return Text(MaxGen, MaxWidth); } }
    }

    /// <summary>Reads properties of a device in Windows' own device tree. Read-only.</summary>
    public static class DevNode
    {
        [StructLayout(LayoutKind.Sequential)]
        struct PropKey { public Guid Fmt; public uint Pid; }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_Parent(out uint parent, uint node, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_IDW(uint node, StringBuilder buffer, uint length, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_DevNode_PropertyW(uint node, ref PropKey key, out uint type, byte[] buffer, ref uint size, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid cls, string deviceId, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_Interface_ListW(ref Guid cls, string deviceId, char[] buffer, uint length, uint flags);

        static readonly Guid PciFmt = new Guid("3AB22E31-8264-4B4E-9AF5-A8D2D8E33E62");

        public static uint Locate(string instanceId)
        {
            uint node;
            if (string.IsNullOrEmpty(instanceId)) return 0;
            return CM_Locate_DevNodeW(out node, instanceId, 0) == 0 ? node : 0;
        }

        static byte[] Property(uint node, Guid fmt, uint pid)
        {
            PropKey k = new PropKey(); k.Fmt = fmt; k.Pid = pid;
            uint type, size = 0;
            CM_Get_DevNode_PropertyW(node, ref k, out type, null, ref size, 0);
            if (size == 0 || size > 65536) return null;
            byte[] b = new byte[size];
            return CM_Get_DevNode_PropertyW(node, ref k, out type, b, ref size, 0) == 0 ? b : null;
        }

        static int Number(uint node, uint pid)
        {
            byte[] b = Property(node, PciFmt, pid);
            return b != null && b.Length >= 4 ? BitConverter.ToInt32(b, 0) : 0;
        }

        /// <summary>
        /// The PCI Express link of a device, or of the nearest parent that has one (a drive's link belongs
        /// to its controller). Null when it is not a PCI Express device.
        /// </summary>
        public static PcieLink Link(string instanceId)
        {
            uint node = Locate(instanceId);
            for (int up = 0; node != 0 && up < 3; up++)
            {
                StringBuilder id = new StringBuilder(400);
                if (CM_Get_Device_IDW(node, id, 400, 0) == 0 && id.ToString().StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase))
                {
                    PcieLink l = new PcieLink();
                    l.Gen = Number(node, 9); l.Width = Number(node, 10); l.MaxGen = Number(node, 11); l.MaxWidth = Number(node, 12);
                    return l.Width > 0 || l.MaxWidth > 0 ? l : null;
                }
                uint parent;
                node = CM_Get_Parent(out parent, node, 0) == 0 ? parent : 0;
            }
            return null;
        }

        /// <summary>The paths under which present devices of an interface class can be opened.</summary>
        public static List<string> Interfaces(Guid cls)
        {
            List<string> list = new List<string>();
            uint n;
            if (CM_Get_Device_Interface_List_SizeW(out n, ref cls, null, 0) != 0 || n < 2 || n > 1000000) return list;
            char[] buf = new char[n];
            if (CM_Get_Device_Interface_ListW(ref cls, null, buf, n, 0) != 0) return list;
            foreach (string s in new string(buf).Split('\0')) if (s.Length > 0) list.Add(s);
            return list;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace TuneForge.Core.Hardware
{
    /// <summary>The four registers one CPUID call returns.</summary>
    public struct CpuidRegs
    {
        public uint Eax, Ebx, Ecx, Edx;
        public static bool Bit(uint reg, int bit) { return ((reg >> bit) & 1) != 0; }
    }

    /// <summary>
    /// Asks the processor to describe itself with its own CPUID instruction. Any program may use it; it
    /// needs neither administrator rights nor a driver. .NET Framework has no way to issue it, so 24 bytes
    /// of machine code are placed in a page of memory that is made read-and-execute (never writable and
    /// executable at once) before it is called. If that is refused, Available is false and the callers
    /// fall back to what Windows and the firmware report.
    /// </summary>
    public static class CpuId
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void CpuidFn(uint leaf, uint subleaf, [Out] uint[] regs);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool VirtualProtect(IntPtr address, UIntPtr size, uint protect, out uint old);
        [DllImport("kernel32.dll")]
        static extern bool FlushInstructionCache(IntPtr process, IntPtr address, UIntPtr size);
        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        // Windows x64 call: ecx = leaf, edx = subleaf, r8 = uint[4]
        static readonly byte[] Code =
        {
            0x53,                       // push rbx            (rbx must be preserved)
            0x89, 0xC8,                 // mov  eax, ecx
            0x89, 0xD1,                 // mov  ecx, edx
            0x0F, 0xA2,                 // cpuid
            0x41, 0x89, 0x00,           // mov  [r8], eax
            0x41, 0x89, 0x58, 0x04,     // mov  [r8+4], ebx
            0x41, 0x89, 0x48, 0x08,     // mov  [r8+8], ecx
            0x41, 0x89, 0x50, 0x0C,     // mov  [r8+12], edx
            0x5B,                       // pop  rbx
            0xC3                        // ret
        };

        static readonly CpuidFn Fn = Create();

        static CpuidFn Create()
        {
            IntPtr p = LoadCode(Code);
            return p == IntPtr.Zero ? null : (CpuidFn)Marshal.GetDelegateForFunctionPointer(p, typeof(CpuidFn));
        }

        /// <summary>Puts a few instructions of our own where the processor may run them; zero when this is not an x64 PC or it was refused.</summary>
        internal static IntPtr LoadCode(byte[] code)
        {
            try
            {
                if (IntPtr.Size != 8 || code.Length > 4096) return IntPtr.Zero;
                string arch = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "";
                string id = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "";
                if (arch.IndexOf("ARM", StringComparison.OrdinalIgnoreCase) >= 0 || id.StartsWith("ARM", StringComparison.OrdinalIgnoreCase)) return IntPtr.Zero;
                UIntPtr size = new UIntPtr(4096);
                IntPtr p = VirtualAlloc(IntPtr.Zero, size, 0x3000, 0x04);           // commit, read-write
                if (p == IntPtr.Zero) return IntPtr.Zero;
                Marshal.Copy(code, 0, p, code.Length);
                uint old;
                if (!VirtualProtect(p, size, 0x20, out old)) return IntPtr.Zero;           // execute-read
                FlushInstructionCache(GetCurrentProcess(), p, size);
                return p;
            }
            catch { return IntPtr.Zero; }
        }

        public static bool Available { get { return Fn != null; } }

        public static CpuidRegs Query(uint leaf, uint subleaf = 0)
        {
            CpuidRegs r = new CpuidRegs();
            if (Fn == null) return r;
            uint[] a = new uint[4];
            Fn(leaf, subleaf, a);
            r.Eax = a[0]; r.Ebx = a[1]; r.Ecx = a[2]; r.Edx = a[3];
            return r;
        }

        static void Append(StringBuilder sb, uint reg)
        {
            for (int i = 0; i < 4; i++) sb.Append((char)((reg >> (8 * i)) & 0xFF));
        }

        public static string Vendor()
        {
            CpuidRegs r = Query(0);
            StringBuilder sb = new StringBuilder();
            Append(sb, r.Ebx); Append(sb, r.Edx); Append(sb, r.Ecx);
            return sb.ToString().Trim('\0', ' ');
        }

        public static string Brand()
        {
            if (Query(0x80000000).Eax < 0x80000004) return "";
            StringBuilder sb = new StringBuilder();
            for (uint l = 0x80000002; l <= 0x80000004; l++)
            {
                CpuidRegs r = Query(l);
                Append(sb, r.Eax); Append(sb, r.Ebx); Append(sb, r.Ecx); Append(sb, r.Edx);
            }
            return sb.ToString().Trim('\0', ' ');
        }

        /// <summary>
        /// Splits the processor signature (CPUID leaf 1, eax) into the numbers a data sheet uses.
        /// Family and model are the "display" values: extended parts already added in.
        /// </summary>
        public static void DecodeSignature(uint eax, out int family, out int model, out int stepping)
        {
            stepping = (int)(eax & 0xF);
            int baseModel = (int)((eax >> 4) & 0xF), baseFamily = (int)((eax >> 8) & 0xF);
            int extModel = (int)((eax >> 16) & 0xF), extFamily = (int)((eax >> 20) & 0xFF);
            family = baseFamily == 0xF ? baseFamily + extFamily : baseFamily;
            model = (baseFamily == 0x6 || baseFamily == 0xF) ? (extModel << 4) + baseModel : baseModel;
        }

        /// <summary>The instruction sets this processor offers, in the order they appeared.</summary>
        public static List<string> Instructions()
        {
            List<string> l = new List<string>();
            if (!Available) return l;
            uint max = Query(0).Eax;
            CpuidRegs a = Query(1);
            CpuidRegs b = max >= 7 ? Query(7, 0) : new CpuidRegs();
            CpuidRegs b1 = max >= 7 && b.Eax >= 1 ? Query(7, 1) : new CpuidRegs();
            CpuidRegs x = Query(0x80000000).Eax >= 0x80000001 ? Query(0x80000001) : new CpuidRegs();
            Add(l, "MMX", a.Edx, 23); Add(l, "SSE", a.Edx, 25); Add(l, "SSE2", a.Edx, 26); Add(l, "SSE3", a.Ecx, 0);
            Add(l, "SSSE3", a.Ecx, 9); Add(l, "SSE4.1", a.Ecx, 19); Add(l, "SSE4.2", a.Ecx, 20); Add(l, "SSE4a", x.Ecx, 6);
            Add(l, "x86-64", x.Edx, 29);
            Add(l, "AES", a.Ecx, 25); Add(l, "PCLMULQDQ", a.Ecx, 1); Add(l, "SHA", b.Ebx, 29);
            Add(l, "F16C", a.Ecx, 29); Add(l, "FMA3", a.Ecx, 12); Add(l, "AVX", a.Ecx, 28); Add(l, "AVX2", b.Ebx, 5);
            Add(l, "BMI1", b.Ebx, 3); Add(l, "BMI2", b.Ebx, 8); Add(l, "AVX-VNNI", b1.Eax, 4);
            Add(l, "AVX-512F", b.Ebx, 16); Add(l, "AVX-512VNNI", b.Ecx, 11); Add(l, "AVX10", b1.Edx, 19);
            Add(l, "AMX", b.Edx, 24); Add(l, "RDRAND", a.Ecx, 30); Add(l, "RDSEED", b.Ebx, 18);
            // Behind a running hypervisor (Memory integrity, WSL) Windows hides these from programs,
            // so their absence proves nothing; CpuReader words that case differently.
            Add(l, "VT-x", a.Ecx, 5); Add(l, "AMD-V", x.Ecx, 2);
            return l;
        }

        static void Add(List<string> l, string name, uint reg, int bit)
        {
            if (CpuidRegs.Bit(reg, bit)) l.Add(name);
        }
    }

    /// <summary>What a processor signature stands for. Fields are null when it is not in the table.</summary>
    public class CpuGeneration
    {
        public string CodeName, Architecture, Process;
    }

    /// <summary>
    /// Code names and manufacturing processes by processor signature. These are not stored in the
    /// processor, so every tool that shows them, CPU-Z included, carries a table like this one. An
    /// unknown signature returns null and the page says so instead of guessing.
    /// </summary>
    public static class CpuTable
    {
        static CpuGeneration G(string code, string arch, string process)
        {
            CpuGeneration g = new CpuGeneration();
            g.CodeName = code; g.Architecture = arch; g.Process = process;
            return g;
        }

        public static CpuGeneration Find(string vendor, int family, int model, int stepping)
        {
            if (vendor == "GenuineIntel") return family == 6 ? Intel(model, stepping) : null;
            if (vendor == "AuthenticAMD") return Amd(family, model);
            return null;
        }

        static CpuGeneration Intel(int model, int stepping)
        {
            switch (model)
            {
                case 0x1A: case 0x1E: return G("Nehalem", "Nehalem", "45 nm");
                case 0x25: case 0x2C: return G("Westmere", "Westmere", "32 nm");
                case 0x2A: return G("Sandy Bridge", "Sandy Bridge", "32 nm");
                case 0x2D: return G("Sandy Bridge-E", "Sandy Bridge", "32 nm");
                case 0x3A: return G("Ivy Bridge", "Ivy Bridge", "22 nm");
                case 0x3E: return G("Ivy Bridge-E", "Ivy Bridge", "22 nm");
                case 0x3C: case 0x46: return G("Haswell", "Haswell", "22 nm");
                case 0x45: return G("Haswell-ULT", "Haswell", "22 nm");
                case 0x3F: return G("Haswell-E", "Haswell", "22 nm");
                case 0x3D: return G("Broadwell-U", "Broadwell", "14 nm");
                case 0x47: return G("Broadwell-H", "Broadwell", "14 nm");
                case 0x4F: return G("Broadwell-E", "Broadwell", "14 nm");
                case 0x37: return G("Bay Trail", "Silvermont", "22 nm");
                case 0x4C: return G("Braswell / Cherry Trail", "Airmont", "14 nm");
                case 0x5C: return G("Apollo Lake", "Goldmont", "14 nm");
                case 0x7A: return G("Gemini Lake", "Goldmont Plus", "14 nm");
                case 0x96: return G("Elkhart Lake", "Tremont", "10 nm");
                case 0x9C: return G("Jasper Lake", "Tremont", "10 nm");
                case 0x4E: return G("Skylake-U/Y", "Skylake", "14 nm");
                case 0x5E: return G("Skylake", "Skylake", "14 nm");
                case 0x55:
                    if (stepping >= 10) return G("Cooper Lake", "Skylake", "14 nm");
                    if (stepping >= 5) return G("Cascade Lake", "Skylake", "14 nm");
                    return G("Skylake-X", "Skylake", "14 nm");
                case 0x8E:
                    if (stepping <= 9) return G("Kaby Lake-U/Y", "Kaby Lake", "14 nm");
                    if (stepping == 10) return G("Kaby Lake-R", "Kaby Lake", "14 nm");
                    return G("Whiskey Lake / Comet Lake-U", "Kaby Lake", "14 nm");
                case 0x9E:
                    if (stepping <= 9) return G("Kaby Lake", "Kaby Lake", "14 nm");
                    return G(stepping <= 11 ? "Coffee Lake" : "Coffee Lake Refresh", "Coffee Lake", "14 nm");
                case 0xA5: return G("Comet Lake", "Comet Lake", "14 nm");
                case 0xA6: return G("Comet Lake-U", "Comet Lake", "14 nm");
                case 0xA7: return G("Rocket Lake", "Cypress Cove", "14 nm");
                case 0x7D: case 0x7E: return G("Ice Lake", "Sunny Cove", "10 nm");
                case 0x6A: case 0x6C: return G("Ice Lake-SP", "Sunny Cove", "10 nm");
                case 0x8C: return G("Tiger Lake-U", "Willow Cove", "10 nm SuperFin");
                case 0x8D: return G("Tiger Lake-H", "Willow Cove", "10 nm SuperFin");
                case 0x97: return G("Alder Lake-S/HX", "Golden Cove + Gracemont", "Intel 7");
                case 0x9A: return G("Alder Lake-H/P/U", "Golden Cove + Gracemont", "Intel 7");
                case 0xBE: return G("Alder Lake-N", "Gracemont", "Intel 7");
                case 0xB7: return G("Raptor Lake-S/HX", "Raptor Cove + Gracemont", "Intel 7");
                case 0xBF: return G("Raptor Lake-S", "Golden Cove + Gracemont", "Intel 7");
                case 0xBA: return G("Raptor Lake-H/P/U", "Raptor Cove + Gracemont", "Intel 7");
                case 0x8F: return G("Sapphire Rapids", "Golden Cove", "Intel 7");
                case 0xCF: return G("Emerald Rapids", "Raptor Cove", "Intel 7");
                case 0xAA: case 0xAC: return G("Meteor Lake", "Redwood Cove + Crestmont", "Intel 4");
                case 0xB5: return G("Arrow Lake-U", "Redwood Cove + Crestmont", "Intel 3");
                case 0xC5: return G("Arrow Lake-H", "Lion Cove + Skymont", "TSMC N3B");
                case 0xC6: return G("Arrow Lake-S/HX", "Lion Cove + Skymont", "TSMC N3B");
                case 0xBD: return G("Lunar Lake", "Lion Cove + Skymont", "TSMC N3B");
                case 0xCC: return G("Panther Lake", "Cougar Cove + Darkmont", "Intel 18A");
            }
            return null;
        }

        static CpuGeneration Amd(int family, int model)
        {
            if (family == 0x17)
            {
                if (model == 0x01) return G("Summit Ridge", "Zen", "14 nm");
                if (model == 0x08) return G("Pinnacle Ridge", "Zen+", "12 nm");
                if (model == 0x11) return G("Raven Ridge", "Zen", "14 nm");
                if (model == 0x18) return G("Picasso", "Zen+", "12 nm");
                if (model == 0x20) return G("Dali", "Zen", "14 nm");
                if (model == 0x31) return G("Castle Peak / Rome", "Zen 2", "7 nm");
                if (model == 0x60) return G("Renoir", "Zen 2", "7 nm");
                if (model == 0x68) return G("Lucienne", "Zen 2", "7 nm");
                if (model == 0x71) return G("Matisse", "Zen 2", "7 nm");
                if (model == 0x90) return G("Van Gogh", "Zen 2", "7 nm");
                if (model == 0xA0) return G("Mendocino", "Zen 2", "6 nm");
            }
            else if (family == 0x19)
            {
                if (model == 0x01) return G("Milan", "Zen 3", "7 nm");
                if (model == 0x08) return G("Chagall", "Zen 3", "7 nm");
                if (model == 0x21) return G("Vermeer", "Zen 3", "7 nm");
                if (model == 0x44) return G("Rembrandt", "Zen 3+", "6 nm");
                if (model == 0x50) return G("Cezanne", "Zen 3", "7 nm");
                if (model == 0x61) return G("Raphael / Dragon Range", "Zen 4", "5 nm");
                if (model == 0x74 || model == 0x75 || model == 0x78 || model == 0x7C) return G("Phoenix / Hawk Point", "Zen 4", "4 nm");
                if (model == 0x11) return G("Genoa", "Zen 4", "5 nm");
                if (model == 0x18) return G("Storm Peak", "Zen 4", "5 nm");
            }
            else if (family == 0x1A)
            {
                if (model == 0x24) return G("Strix Point", "Zen 5", "4 nm");
                if (model == 0x44) return G("Granite Ridge", "Zen 5", "4 nm");
                if (model == 0x60) return G("Krackan Point", "Zen 5", "4 nm");
                if (model == 0x70) return G("Strix Halo", "Zen 5", "4 nm");
                if (model == 0x02) return G("Turin", "Zen 5", "4 nm");
            }
            return null;
        }
    }
}

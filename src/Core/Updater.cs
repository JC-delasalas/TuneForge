using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace TuneForge.Core
{
    /// <summary>One published version of TuneForge, read from a signed update.json.</summary>
    public class UpdateInfo
    {
        public Version Version;
        public string Released, File, Sha256;
        public long Size;
        public List<string> Notes = new List<string>();
        /// <summary>The update.json exactly as it was read, so the signature can be checked again later.</summary>
        public string Raw;
        public bool IsNewer { get { return Version > Updater.Current; } }
    }

    /// <summary>Something about an update is not right. The message is meant for the user.</summary>
    public class UpdateException : Exception { public UpdateException(string message) : base(message) { } }

    public enum InstallKind { NotInstalled, CurrentUser, AllUsers }

    /// <summary>
    /// Finds, downloads, checks and starts updates of TuneForge itself.
    ///
    /// An update is a program that will run as administrator, so nothing about where it came from is
    /// trusted. update.json carries the version, the size and the SHA-256 of the installer, signed with
    /// a key whose public half is compiled into the app. An older or equal version is never installed.
    /// For an all-users install the check is repeated by the elevated copy, on bytes it then writes to an
    /// administrator-only folder itself, so no other program can swap the file after it was checked.
    /// </summary>
    public static class Updater
    {
        public const string ManifestName = "update.json";
        const int MaxManifest = 64 * 1024;
        const long MaxPackage = 64L * 1024 * 1024;

        public static Version Current { get { return new Version(AppInfo.Version); } }
        public static bool Configured { get { return UpdateSource.Address.Length > 0 && UpdateSource.PublicKey.Length > 0; } }

        /// <summary>Where a downloaded update waits until it is installed (standard mode).</summary>
        public static string DownloadDir { get { return Path.Combine(AppPaths.UserDataDir, "Updates"); } }

        // ------------------------------------------------------------------ the signed description
        /// <summary>Reads update.json. Throws an UpdateException unless the signature is right and every value makes sense.</summary>
        public static UpdateInfo Read(string text, string publicKey)
        {
            byte[] manifest, signature;
            try
            {
                Dictionary<string, object> outer = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text);
                manifest = Convert.FromBase64String((string)outer["manifest"]);
                signature = Convert.FromBase64String((string)outer["signature"]);
            }
            catch (Exception) { throw new UpdateException("The update information could not be read. Nothing was changed."); }

            bool genuine = false;
            try
            {
                using (RSA rsa = new RSACng())
                {
                    rsa.FromXmlString(publicKey);
                    genuine = rsa.KeySize >= 3072 && rsa.VerifyData(manifest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
                }
            }
            catch (Exception) { }
            if (!genuine) throw new UpdateException("The update is not signed by the maker of this copy of TuneForge, so it was refused. Nothing was changed.");

            try
            {
                Dictionary<string, object> d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(manifest));
                UpdateInfo u = new UpdateInfo();
                u.Raw = text;
                string version = (string)d["version"];
                if ((string)d["product"] != AppInfo.Name || !Regex.IsMatch(version, @"^\d{1,4}\.\d{1,4}\.\d{1,4}$")) throw new FormatException();
                u.Version = new Version(version);
                u.Released = (string)d["released"];
                u.File = (string)d["file"];
                u.Sha256 = ((string)d["sha256"]).ToLowerInvariant();
                u.Size = Convert.ToInt64(d["size"]);
                foreach (object n in (IEnumerable)d["notes"]) u.Notes.Add((string)n);
                if (!Regex.IsMatch(u.File, @"^TuneForgeSetup[A-Za-z0-9._-]{0,40}\.exe$") || !Regex.IsMatch(u.Sha256, "^[0-9a-f]{64}$") || u.Size <= 0 || u.Size > MaxPackage) throw new FormatException();
                return u;
            }
            catch (Exception) { throw new UpdateException("The update information is not complete. Nothing was changed."); }
        }

        /// <summary>Throws unless these bytes are exactly the installer the signed description names.</summary>
        public static void VerifyPackage(byte[] package, UpdateInfo u)
        {
            string hash;
            using (SHA256 sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(package)).Replace("-", "").ToLowerInvariant();
            if (package.LongLength != u.Size || hash != u.Sha256)
                throw new UpdateException("The downloaded file is damaged or was changed on the way, so it was refused. Nothing was changed. Try again later.");
        }

        // ------------------------------------------------------------------ fetching
        public static UpdateInfo Check() { return Check(UpdateSource.Address, UpdateSource.PublicKey, CancellationToken.None); }

        public static UpdateInfo Check(string address, string publicKey, CancellationToken cancel)
        {
            return Read(Encoding.UTF8.GetString(Fetch(address, ManifestName, MaxManifest, null, cancel)).TrimStart('\uFEFF'), publicKey);
        }

        /// <summary>Downloads the installer, checks it, and keeps it with its description in the folder.</summary>
        public static void Download(UpdateInfo u, string address, string folder, Action<double> progress, CancellationToken cancel)
        {
            byte[] package = Fetch(address, u.File, u.Size, progress, cancel);
            VerifyPackage(package, u);
            Directory.CreateDirectory(folder);
            Discard(folder);
            File.WriteAllBytes(Path.Combine(folder, u.File), package);
            File.WriteAllText(Path.Combine(folder, ManifestName), u.Raw, new UTF8Encoding(false)); // last: without it the folder holds no update
        }

        /// <summary>The checked, newer update waiting in the folder, or null.</summary>
        public static UpdateInfo Waiting(string folder, string publicKey)
        {
            try
            {
                byte[] package;
                UpdateInfo u = Load(folder, publicKey, out package);
                return u.IsNewer ? u : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Removes a downloaded update: only the description and the installers this class writes.</summary>
        public static void Discard(string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) return;
                foreach (string f in Directory.GetFiles(folder, "TuneForgeSetup*.exe")) File.Delete(f);
                File.Delete(Path.Combine(folder, ManifestName));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static UpdateInfo Load(string folder, string publicKey, out byte[] package)
        {
            UpdateInfo u = Read(Encoding.UTF8.GetString(ReadFile(Path.Combine(folder, ManifestName), MaxManifest, null, CancellationToken.None)), publicKey);
            package = ReadFile(Path.Combine(folder, u.File), u.Size, null, CancellationToken.None);
            VerifyPackage(package, u);
            return u;
        }

        static byte[] Fetch(string address, string name, long max, Action<double> progress, CancellationToken cancel)
        {
            if (Regex.IsMatch(address, @"^[A-Za-z]:\\")) // a folder on this PC; never a network share, which would send the user's sign-in to it
            {
                try { return ReadFile(Path.Combine(address, name), max, progress, cancel); }
                catch (IOException) { throw new UpdateException("No published version was found in " + address + "."); }
                catch (UnauthorizedAccessException) { throw new UpdateException("Windows does not allow reading " + address + "."); }
            }
            Uri at;
            if (!Uri.TryCreate(address.TrimEnd('/') + "/" + name, UriKind.Absolute, out at)) throw new UpdateException("The update address of this copy is not valid.");
            try
            {
                for (int hop = 0; hop < 6; hop++)
                {
                    if (at.Scheme != Uri.UriSchemeHttps) throw new UpdateException("The update address is not a secure one, so it was not used.");
                    HttpWebRequest q = (HttpWebRequest)WebRequest.Create(at);
                    q.AllowAutoRedirect = false; // followed here, so that every step has to be https
                    q.UserAgent = "TuneForge";   // nothing about the PC or the user is sent
                    q.Timeout = 20000; q.ReadWriteTimeout = 30000;
                    q.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
                    using (HttpWebResponse a = (HttpWebResponse)q.GetResponse())
                    {
                        int code = (int)a.StatusCode;
                        if (code >= 300 && code < 400 && a.Headers["Location"] != null) { at = new Uri(at, a.Headers["Location"]); continue; }
                        if (code != 200) throw new UpdateException("The update server answered with error " + code + ". Try again later.");
                        using (Stream s = a.GetResponseStream()) return ReadAll(s, max, progress, cancel);
                    }
                }
                throw new UpdateException("The update server kept forwarding to another address. Try again later.");
            }
            catch (WebException ex)
            {
                HttpWebResponse r = ex.Response as HttpWebResponse;
                if (r != null && r.StatusCode == HttpStatusCode.NotFound) throw new UpdateException("No published version was found at the update address.");
                if (r != null) throw new UpdateException("The update server answered with error " + (int)r.StatusCode + ". Try again later.");
                throw new UpdateException("The update server could not be reached. Check the internet connection and try again.");
            }
            catch (IOException) { throw new UpdateException("The connection was lost during the download. Try again."); }
        }

        static byte[] ReadFile(string path, long max, Action<double> progress, CancellationToken cancel)
        {
            using (FileStream s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) return ReadAll(s, max, progress, cancel);
        }

        static byte[] ReadAll(Stream s, long max, Action<double> progress, CancellationToken cancel)
        {
            using (MemoryStream m = new MemoryStream())
            {
                byte[] buffer = new byte[64 * 1024];
                int n;
                while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (m.Length + n > max) throw new UpdateException("The update is larger than it should be, so it was refused. Nothing was changed.");
                    m.Write(buffer, 0, n);
                    if (progress != null) progress((double)m.Length / max);
                }
                return m.ToArray();
            }
        }

        // ------------------------------------------------------------------ installing
        /// <summary>How the program in this folder was installed, according to what setup registered.</summary>
        public static InstallKind KindOf(string folder)
        {
            if (IsRegistered(RegistryHive.LocalMachine, folder)) return InstallKind.AllUsers;
            return IsRegistered(RegistryHive.CurrentUser, folder) ? InstallKind.CurrentUser : InstallKind.NotInstalled;
        }

        static bool IsRegistered(RegistryHive hive, string folder)
        {
            try
            {
                using (RegistryKey root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                using (RegistryKey k = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\TuneForge"))
                    return k != null && string.Equals(SafePath.Normalize(Convert.ToString(k.GetValue("InstallLocation", ""))), SafePath.Normalize(folder), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// Checks the downloaded update once more and starts its installer. An all-users install must call
        /// this from the elevated copy: the bytes are read once, checked, and only then written to the
        /// administrator-only folder the installer is started from.
        /// </summary>
        public static void Apply(string downloadFolder, string installFolder, string publicKey)
        {
            InstallKind kind = KindOf(installFolder);
            if (kind == InstallKind.NotInstalled) throw new UpdateException("This copy of TuneForge was not installed by its setup program, so it cannot update itself.");
            if (kind == InstallKind.AllUsers && !Elevation.IsElevated) throw new UpdateException("Installing the update needs administrator permission.");

            byte[] package;
            UpdateInfo u;
            try { u = Load(downloadFolder, publicKey, out package); }
            catch (IOException) { throw new UpdateException("The downloaded update is gone. Check for updates again."); }
            if (!u.IsNewer) throw new UpdateException("Version " + u.Version + " is not newer than the installed one, so it was not installed.");

            string folder = downloadFolder;
            if (Elevation.IsElevated)
            {
                if (AppPaths.ElevatedDataDir == null) throw new UpdateException("Windows has no safe folder to install the update from. Run the new setup program yourself.");
                folder = Path.Combine(AppPaths.ElevatedDataDir, "Updates");
                Directory.CreateDirectory(folder);
                if (!SafePath.ResolvesToItself(folder)) throw new UpdateException("Windows has no safe folder to install the update from. Run the new setup program yourself.");
                Discard(folder);
                File.WriteAllBytes(Path.Combine(folder, u.File), package);
            }
            ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(folder, u.File),
                "/update" + (kind == InstallKind.CurrentUser ? " /currentuser" : "") + " \"/dir=" + installFolder.TrimEnd('\\') + "\"");
            psi.UseShellExecute = false;
            psi.WorkingDirectory = folder;
            using (Process p = Process.Start(psi)) { }
            History.Add("Update", "Installing TuneForge " + u.Version + " over " + AppInfo.Version);
        }
    }
}

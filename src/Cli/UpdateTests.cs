using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using TuneForge.Core;

namespace TuneForge.Cli
{
    /// <summary>Updates of TuneForge itself, with a signing key made for this run only. Nothing is installed.</summary>
    static class UpdateTests
    {
        static string Sign(RSA key, string manifest)
        {
            byte[] m = Encoding.UTF8.GetBytes(manifest);
            return Envelope(m, key.SignData(m, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
        }

        static string Envelope(byte[] manifest, byte[] signature)
        {
            return "{\"manifest\":\"" + Convert.ToBase64String(manifest) + "\",\"signature\":\"" + Convert.ToBase64String(signature) + "\"}";
        }

        static string Manifest(string version, byte[] package, string file = "TuneForgeSetup-test.exe", string product = "TuneForge")
        {
            string hash;
            using (SHA256 sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(package)).Replace("-", "");
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["product"] = product; d["version"] = version; d["released"] = "2026-12-26"; d["file"] = file;
            d["size"] = package.Length; d["sha256"] = hash; d["notes"] = new[] { "First change", "Second change" };
            return new JavaScriptSerializer().Serialize(d);
        }

        static string Refusal(Action a)
        {
            try { a(); return null; }
            catch (UpdateException ex) { return ex.Message; }
        }

        static bool Refused(Action a, string because) { string m = Refusal(a); return m != null && m.Contains(because); }

        public static void Run(string sandbox, Action<bool, string> check)
        {
            string site = Path.Combine(sandbox, "update-site"), down = Path.Combine(sandbox, "update-down");
            Directory.CreateDirectory(site);
            byte[] package = new byte[200000];
            new Random(5).NextBytes(package);
            CancellationToken none = CancellationToken.None;

            using (RSACng key = new RSACng(3072))
            using (RSACng other = new RSACng(3072))
            using (RSACng small = new RSACng(2048))
            {
                string pub = key.ToXmlString(false);
                string good = Sign(key, Manifest("999.0.0", package));
                File.WriteAllText(Path.Combine(site, "update.json"), good);
                File.WriteAllBytes(Path.Combine(site, "TuneForgeSetup-test.exe"), package);

                UpdateInfo u = Updater.Check(site, pub, none);
                check(u.IsNewer && u.Version == new Version(999, 0, 0) && u.Notes.Count == 2 && u.Size == package.Length, "a signed newer version is found, with its notes");
                double last = 0;
                Updater.Download(u, site, down, delegate(double p) { last = p; }, none);
                check(last == 1 && Updater.Waiting(down, pub) != null, "it downloads completely and waits, checked, for installing");
                check(Refused(delegate { Updater.Apply(down, sandbox, pub); }, "not installed by its setup"), "a copy that setup did not install refuses to update itself");

                check(!Updater.Read(Sign(key, Manifest(AppInfo.Version, package)), pub).IsNewer, "the same version is not an update");
                check(!Updater.Read(Sign(key, Manifest("0.9.9", package)), pub).IsNewer, "an older version is not an update");
                check(Updater.Read(Sign(key, Manifest("1.10.0", package)), pub).Version > Updater.Read(Sign(key, Manifest("1.9.0", package)), pub).Version, "1.10 counts as newer than 1.9");

                check(Refused(delegate { Updater.Read(Sign(other, Manifest("999.0.0", package)), pub); }, "not signed"), "an update signed with another key is refused");
                check(Refused(delegate { Updater.Read(Sign(small, Manifest("999.0.0", package)), small.ToXmlString(false)); }, "not signed"), "a key that is too short is refused");
                check(Refused(delegate { Updater.Read(good, ""); }, "not signed"), "without a key in the app nothing is accepted");
                byte[] m = Encoding.UTF8.GetBytes(Manifest("999.0.0", package));
                byte[] sig = key.SignData(m, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
                byte[] changed = Encoding.UTF8.GetBytes(Manifest("999.0.1", package));
                check(Refused(delegate { Updater.Read(Envelope(changed, sig), pub); }, "not signed"), "a changed description with the old signature is refused");
                check(Refused(delegate { Updater.Read("<html>Sign in to the Wi-Fi</html>", pub); }, "could not be read"), "a web page instead of an update is refused");
                check(Refused(delegate { Updater.Read(Sign(key, Manifest("999.0.0", package, "..\\TuneForgeSetup.exe")), pub); }, "not complete"), "a file name that leaves the folder is refused");
                check(Refused(delegate { Updater.Read(Sign(key, Manifest("999.0.0", package, "TuneForgeSetup.exe", "Another app")), pub); }, "not complete"), "an update for another program is refused");

                byte[] bad = (byte[])package.Clone(); bad[1000] ^= 1;
                File.WriteAllBytes(Path.Combine(site, "TuneForgeSetup-test.exe"), bad);
                Updater.Discard(down);
                check(Refused(delegate { Updater.Download(u, site, down, null, none); }, "damaged") && Updater.Waiting(down, pub) == null, "an installer with one changed bit is refused and not kept");
                File.WriteAllBytes(Path.Combine(site, "TuneForgeSetup-test.exe"), new byte[package.Length + 1]);
                check(Refused(delegate { Updater.Download(u, site, down, null, none); }, "larger"), "a file larger than promised is stopped");
                File.WriteAllBytes(Path.Combine(site, "TuneForgeSetup-test.exe"), package);

                Updater.Download(u, site, down, null, none);
                File.WriteAllBytes(Path.Combine(down, "TuneForgeSetup-test.exe"), bad);
                check(Updater.Waiting(down, pub) == null, "a waiting installer that is swapped afterwards is not used");
                File.WriteAllText(Path.Combine(down, "keep.txt"), "x");
                Updater.Discard(down);
                check(Directory.GetFiles(down).Length == 1, "clearing a download removes only the update's own files");

                check(Refused(delegate { Updater.Check(Path.Combine(sandbox, "nowhere"), pub, none); }, "No published version"), "an empty update address is explained");
                check(Refused(delegate { Updater.Check("http://localhost:9", pub, none); }, "not a secure one"), "an address without https is refused");
                check(Refused(delegate { Updater.Check("\\\\server\\share", pub, none); }, "not"), "a network share is refused");
                check(Refused(delegate { Updater.Check("https://localhost:9", pub, none); }, "could not be reached"), "no connection is explained");
            }

            bool auto = Settings.AutoUpdate;
            Settings.AutoUpdate = true; Settings.PendingUpdate = "9.9.9"; Settings.LastUpdateCheck = new DateTime(2026, 12, 26, 8, 0, 0, DateTimeKind.Utc);
            Settings.Reload();
            check(!auto && Settings.AutoUpdate && Settings.PendingUpdate == "9.9.9" && Settings.LastUpdateCheck == new DateTime(2026, 12, 26, 8, 0, 0, DateTimeKind.Utc), "automatic updates are off at first, and the choice is remembered");
            Settings.AutoUpdate = false; Settings.PendingUpdate = "";
        }
    }
}

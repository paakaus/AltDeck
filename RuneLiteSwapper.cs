// AltDeck (formerly RuneLite Account Swapper)
// Swaps %USERPROFILE%\.runelite\credentials.properties between saved copies
// (method from https://bald.gg/blog/runelite-credentials-file-guide) and launches RuneLite,
// optionally several accounts in a row, each with its own profile / default world / scale / args.
//
// Build: build.bat (uses the C# compiler that ships with Windows; no SDK needed).
// C# 5 / .NET Framework 4.x only — no $"", ?., nameof, expression-bodied members.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

// Version info shown in Windows (file Properties, Settings > Apps). Bump AppInfo.Version for each release.
[assembly: AssemblyTitle("AltDeck")]
[assembly: AssemblyProduct("AltDeck")]
[assembly: AssemblyDescription("Swap and multi-launch RuneLite accounts from saved credential files")]
[assembly: AssemblyVersion(RuneLiteSwapper.AppInfo.Version + ".0")]
[assembly: AssemblyFileVersion(RuneLiteSwapper.AppInfo.Version + ".0")]
[assembly: AssemblyInformationalVersion(RuneLiteSwapper.AppInfo.Version)]

namespace RuneLiteSwapper
{
    static class AppInfo
    {
        public const string Name = "AltDeck";
        public const string Version = "1.0.18";
    }

    // ------------------------------------------------------------------ updates (GitHub releases)

    // The only network access in the app: one quiet check when it opens, and when the user clicks
    // "Check for updates". It sends nothing but a User-Agent naming the app and its version.
    static class Updater
    {
        public const string Repo = "paakaus/AltDeck";
        static bool FromRepo(string url, string path)
        {
            return url.StartsWith("https://github.com/" + Repo + path, StringComparison.OrdinalIgnoreCase);
        }
        public const string TempPrefix = "RuneLiteSwapper-update-";
        public static string ReleasesPage { get { return "https://github.com/" + Repo + "/releases/latest"; } }

        public class Release { public Version Version; public string Tag, PageUrl, ZipUrl, Sha256; }

        // 1.0.5 and 1.0.5.0 compare as equal; 1.0.5.1 is still newer than 1.0.5
        public static Version Norm(Version v) { return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision)); }

        static System.Net.WebClient Client()
        {
            System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
            var w = new System.Net.WebClient();
            w.Headers[System.Net.HttpRequestHeader.UserAgent] = "AltDeck/" + AppInfo.Version;
            return w;
        }

        // Returns null when the repo has no published release yet.
        public static async Task<Release> Latest()
        {
            string json;
            using (var w = Client())
            {
                w.Headers[System.Net.HttpRequestHeader.Accept] = "application/vnd.github+json";
                try { json = await w.DownloadStringTaskAsync(new Uri("https://api.github.com/repos/" + Repo + "/releases/latest")); }
                catch (System.Net.WebException ex)
                {
                    var resp = ex.Response as System.Net.HttpWebResponse;
                    if (resp != null && resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
                    throw new Exception("couldn't reach GitHub (" + ex.Message + ")");
                }
            }
            var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            var r = new Release();
            r.Tag = Convert.ToString(d["tag_name"]);
            Version v;
            if (!Version.TryParse(r.Tag.TrimStart('v', 'V'), out v)) throw new Exception("the latest release tag \"" + r.Tag + "\" isn't a version number");
            r.Version = Norm(v);
            object o;
            var page = d.TryGetValue("html_url", out o) ? Convert.ToString(o) : null;
            r.PageUrl = page != null && FromRepo(page, "/") ? page : ReleasesPage;
            var body = d.TryGetValue("body", out o) && o != null ? Convert.ToString(o) : "";
            var m = System.Text.RegularExpressions.Regex.Match(body, @"\b[0-9A-Fa-f]{64}\b");
            if (m.Success) r.Sha256 = m.Value.ToUpperInvariant();
            if (d.TryGetValue("assets", out o) && o is IEnumerable)
                foreach (var item in (IEnumerable)o)
                {
                    var a = item as Dictionary<string, object>;
                    if (a == null) continue;
                    var name = Convert.ToString(a["name"]);
                    if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || name.EndsWith("-source.zip", StringComparison.OrdinalIgnoreCase)) continue;
                    var url = Convert.ToString(a["browser_download_url"]);
                    if (!FromRepo(url, "/releases/download/")) continue;
                    r.ZipUrl = url;
                    break;
                }
            return r;
        }

        // Downloads the release zip and returns the path of its exe, only once the exe matches the SHA-256 in the
        // release notes and reports the release's version. Nothing else from the zip is used.
        public static async Task<string> Download(Release r)
        {
            if (r.ZipUrl == null) throw new Exception("the release has no zip attached");
            if (r.Sha256 == null) throw new Exception("the release notes have no SHA-256 checksum, so the download can't be verified");
            var dir = Path.Combine(Path.GetTempPath(), TempPrefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var zip = Path.Combine(dir, "update.zip");
            using (var w = Client()) await w.DownloadFileTaskAsync(new Uri(r.ZipUrl), zip);
            var exe = Path.Combine(dir, "RuneLiteSwapper.exe");
            using (var z = System.IO.Compression.ZipFile.OpenRead(zip))
            {
                var e = z.Entries.FirstOrDefault(x => string.Equals(x.FullName, "RuneLiteSwapper.exe", StringComparison.OrdinalIgnoreCase));
                if (e == null) throw new Exception("the release zip doesn't contain RuneLiteSwapper.exe");
                System.IO.Compression.ZipFileExtensions.ExtractToFile(e, exe);
            }
            string hash;
            using (var s = File.OpenRead(exe))
            using (var sha = System.Security.Cryptography.SHA256.Create())
                hash = BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "");
            if (hash != r.Sha256) throw new Exception("the download doesn't match the SHA-256 in the release notes, so it wasn't installed");
            var fv = FileVersionInfo.GetVersionInfo(exe).ProductVersion;
            Version got;
            if (fv == null || !Version.TryParse(fv, out got) || Norm(got) != r.Version)
                throw new Exception("the downloaded app reports version " + fv + " instead of " + r.Version);
            return exe;
        }

        // Removes downloaded updates from earlier runs.
        public static void CleanupTemp()
        {
            try
            {
                foreach (var d in Directory.GetDirectories(Path.GetTempPath(), TempPrefix + "*"))
                    try { if (DateTime.Now - Directory.GetCreationTime(d) > TimeSpan.FromMinutes(10)) Directory.Delete(d, true); } catch { }
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ paths

    static class Paths
    {
        public static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public static readonly string RuneLiteDir = Path.Combine(Home, ".runelite");
        public static readonly string Active = Path.Combine(RuneLiteDir, "credentials.properties");
        public static readonly string Store = Path.Combine(RuneLiteDir, "accounts");
        public static readonly string ProfilesDir = Path.Combine(RuneLiteDir, "profiles2");
        public static readonly string ProfilesJson = Path.Combine(ProfilesDir, "profiles.json");
        public static readonly string LauncherDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RuneLite");
        public static readonly string LauncherExe = Path.Combine(LauncherDir, "RuneLite.exe");
        public static readonly string LauncherSettings = Path.Combine(LauncherDir, "settings.json");
        public static readonly string AppDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RuneLiteSwapper");
        public static readonly string AppSettings = Path.Combine(AppDir, "settings.json");
        public const string Prefix = "credentials-";
        public const string Ext = ".properties";
        public const string PrevExt = ".prev";   // previous login, kept when Capture replaces a saved one
        public static readonly string PrevDir = Path.Combine(Store, "previous");
        public static readonly string ClientLog = Path.Combine(RuneLiteDir, "logs", "client.log");
        public const string CaptureArg = "--insecure-write-credentials";

        // accounts\credentials-X.properties  ->  accounts\previous\credentials-X.properties.prev
        public static string PrevOf(string accountPath) { return Path.Combine(PrevDir, Path.GetFileName(accountPath) + PrevExt); }

        // A previous login is a working session too, so it isn't kept forever: deleted this many days after it was replaced.
        public const int PrevKeepDays = 14;

        public static void PrunePrevFiles()
        {
            try
            {
                if (!Directory.Exists(PrevDir)) return;
                // .swap: a login set aside by a restore that couldn't finish
                foreach (var f in Directory.GetFiles(PrevDir, "*" + Ext + PrevExt).Concat(Directory.GetFiles(PrevDir, "*" + Ext + PrevExt + ".swap")))
                    try { if (DateTime.Now - File.GetCreationTime(f) > TimeSpan.FromDays(PrevKeepDays)) File.Delete(f); } catch { }
            }
            catch { }
        }

        // Versions before 1.0.9 kept previous logins next to the accounts; move them into the previous folder.
        public static void MovePrevFiles()
        {
            try
            {
                if (!Directory.Exists(Store)) return;
                var old = Directory.GetFiles(Store, "*" + Ext + PrevExt);
                if (old.Length == 0) return;
                Directory.CreateDirectory(PrevDir);
                foreach (var f in old)
                {
                    var dest = Path.Combine(PrevDir, Path.GetFileName(f));
                    try { if (!File.Exists(dest)) File.Move(f, dest); } catch { }
                }
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ .properties helpers

    static class Props
    {
        public static Dictionary<string, string> Parse(string path) { return ParseText(File.ReadAllText(path)); }

        public static Dictionary<string, string> ParseText(string text)
        {
            text = text.TrimStart('\uFEFF');   // a byte-order mark from an editor would otherwise become part of the first key
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == '!') continue;
                int i = line.IndexOf('=');
                if (i < 0) continue;
                d[line.Substring(0, i).Trim()] = Unescape(line.Substring(i + 1).Trim());
            }
            return d;
        }

        // Keys set on more than one line (the last one would silently win in ParseText).
        public static IEnumerable<string> DuplicateKeys(string text)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in text.TrimStart('\uFEFF').Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == '!') continue;
                int i = line.IndexOf('=');
                if (i < 0) continue;
                var k = line.Substring(0, i).Trim();
                if (!seen.Add(k)) yield return k;
            }
        }

        static string Unescape(string s)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length) i++;
                sb.Append(s[i]);
            }
            return sb.ToString();
        }

        // Set (or add) plain key=value pairs, leaving every other line untouched.
        public static void SetKeys(string path, IDictionary<string, string> values)
        {
            var lines = File.ReadAllLines(path).ToList();
            var pending = new Dictionary<string, string>(values);
            for (int i = 0; i < lines.Count; i++)
            {
                var t = lines[i].TrimStart();
                if (t.StartsWith("#") || t.StartsWith("!")) continue;
                int eq = t.IndexOf('=');
                if (eq < 0) continue;
                var key = t.Substring(0, eq).Trim();
                string v;
                if (pending.TryGetValue(key, out v)) { lines[i] = key + "=" + v; pending.Remove(key); }
            }
            foreach (var kv in pending) lines.Add(kv.Key + "=" + kv.Value);
            Files.WriteAtomic(path, string.Join("\n", lines) + "\n");
        }
    }

    static class Files
    {
        public const string TmpExt = ".rlswap";

        // Startup recovery: removes temp files left by a crash or power loss mid-write (one could hold a login,
        // e.g. the plain credentials.properties). Only one copy of the app runs at a time (see Program.Main),
        // so nothing found here can be another copy's write in progress.
        // Note: deleting a file doesn't securely erase it; on an SSD the old blocks can't be reliably overwritten.
        public static void CleanupTemp(params string[] dirs)
        {
            foreach (var d in dirs)
            {
                try
                {
                    if (!Directory.Exists(d)) continue;
                    foreach (var f in Directory.GetFiles(d, "*" + TmpExt))
                        try { File.Delete(f); } catch { }
                }
                catch { }
            }
        }

        public static List<string> Leftovers(params string[] dirs)
        {
            var res = new List<string>();
            foreach (var d in dirs)
                try { if (Directory.Exists(d)) res.AddRange(Directory.GetFiles(d, "*" + TmpExt)); } catch { }
            return res;
        }

        // Fixed temp name on purpose: AppSettings.Load recovers settings.json from it after an interrupted save.
        // Only used for files without logins (app settings, RuneLite profile properties, RuneLite launcher settings).
        // A partly written temp file is removed, never moved into place. If the swap itself is refused (an EFS-encrypted
        // file always refuses File.Replace), the complete temp file is copied over instead.
        public static void WriteAtomic(string path, string content)
        {
            var tmp = path + TmpExt;
            try
            {
                File.WriteAllText(tmp, content, new UTF8Encoding(false));
                try
                {
                    Retry(delegate
                    {
                        if (File.Exists(path)) File.Replace(tmp, path, null);
                        else File.Move(tmp, path);
                    });
                }
                catch (Exception)
                {
                    if (!File.Exists(tmp)) throw;
                    File.Copy(tmp, path, true);
                }
            }
            finally { TryDelete(tmp); }
        }

        // Login files: a unique temp name per write, always removed if the swap fails.
        public static void WriteAtomicBytes(string path, byte[] content)
        {
            var tmp = UniqueTemp(path);
            try
            {
                File.WriteAllBytes(tmp, content);
                Retry(delegate
                {
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                });
            }
            finally { TryDelete(tmp); }   // gone already after a successful swap
        }

        public static void CopyAtomic(string src, string dest)
        {
            var tmp = UniqueTemp(dest);
            try
            {
                File.Copy(src, tmp, true);
                Retry(delegate
                {
                    if (File.Exists(dest)) File.Replace(tmp, dest, null);
                    else File.Move(tmp, dest);
                });
            }
            finally { TryDelete(tmp); }
        }

        static string UniqueTemp(string path) { return path + "." + Guid.NewGuid().ToString("N").Substring(0, 12) + TmpExt; }

        static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }

        public static void Retry(Action a)
        {
            for (int i = 0; ; i++)
            {
                try { a(); return; }
                catch (IOException) { if (i >= 4) throw; Thread.Sleep(150); }
                catch (UnauthorizedAccessException) { if (i >= 4) throw; Thread.Sleep(150); }
            }
        }
    }

    // ------------------------------------------------------------------ encryption at rest

    // Saved account files are encrypted with Windows DPAPI (current user), so a copied file is
    // useless to another Windows user or PC. credentials.properties itself stays plain text,
    // because RuneLite has to read it.
    static class Vault
    {
        const string Magic = "RLSWAP-DPAPI-1";
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RuneLiteAccountSwapper/credentials/v1");

        public static bool IsEncrypted(byte[] data)
        {
            var head = Encoding.ASCII.GetBytes(Magic + "\n");
            if (data.Length < head.Length) return false;
            for (int i = 0; i < head.Length; i++) if (data[i] != head[i]) return false;
            return true;
        }

        // Returns the plain contents, decrypting if needed (plain files pass through untouched).
        public static byte[] Read(string path)
        {
            var data = File.ReadAllBytes(path);
            if (!IsEncrypted(data)) return data;
            var b64 = Encoding.ASCII.GetString(data, Magic.Length + 1, data.Length - Magic.Length - 1).Trim();
            return System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(b64), Entropy,
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
        }

        public static string ReadText(string path) { return Encoding.UTF8.GetString(Read(path)); }

        static byte[] Seal(byte[] plain)
        {
            var enc = System.Security.Cryptography.ProtectedData.Protect(plain, Entropy, System.Security.Cryptography.DataProtectionScope.CurrentUser);
            return Encoding.ASCII.GetBytes(Magic + "\n" + Convert.ToBase64String(enc) + "\n");
        }

        public static void Write(string path, byte[] plain) { Files.WriteAtomicBytes(path, Seal(plain)); }

        // Writes a saved account file encrypted or plain, per the user's choice.
        public static void Store(string path, byte[] plain, bool encrypt)
        {
            if (encrypt) Write(path, plain); else Files.WriteAtomicBytes(path, plain);
        }

        public static bool IsEncryptedFile(string path)
        {
            try { return IsEncrypted(File.ReadAllBytes(path)); } catch { return false; }
        }

        // Turns an encrypted saved file back into plain text, keeping its timestamp.
        public static bool Decrypt(string path)
        {
            var data = File.ReadAllBytes(path);
            if (!IsEncrypted(data)) return false;
            var stamp = File.GetLastWriteTime(path);
            Files.WriteAtomicBytes(path, Read(path));
            File.SetLastWriteTime(path, stamp);
            return true;
        }

        // Encrypts a plain saved file in place, verifying the round trip before replacing it.
        public static bool Migrate(string path)
        {
            var data = File.ReadAllBytes(path);
            if (IsEncrypted(data) || data.Length == 0) return false;
            var stamp = File.GetLastWriteTime(path);   // keep "saved N ago" meaningful
            var sealedBytes = Seal(data);
            var b64 = Encoding.ASCII.GetString(sealedBytes, Magic.Length + 1, sealedBytes.Length - Magic.Length - 1).Trim();
            var back = System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(b64), Entropy,
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
            if (!back.SequenceEqual(data)) throw new Exception("encryption check failed for " + System.IO.Path.GetFileName(path));
            Files.WriteAtomicBytes(path, sealedBytes);
            File.SetLastWriteTime(path, stamp);
            return true;
        }
    }

    // ------------------------------------------------------------------ extra security (Windows Hello)

    [ComImport, Guid("39E050C3-4E74-441A-8DC0-B81104DF949C"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    interface IUserConsentVerifierInterop
    {
        Windows.Foundation.IAsyncOperation<Windows.Security.Credentials.UI.UserConsentVerificationResult> RequestVerificationForWindowAsync(
            IntPtr appWindow, [MarshalAs(UnmanagedType.HString)] string message, [In] ref Guid riid);
    }

    static class Hello
    {
        // IID of IAsyncOperation<UserConsentVerificationResult>
        static Guid AsyncOpIid = new Guid("FD596FFD-2318-558F-9DBE-D21DF43764A5");

        // Polls instead of awaiting directly: the await adapter needs the Windows SDK's union metadata.
        static async Task<T> Wait<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            while (op.Status == Windows.Foundation.AsyncStatus.Started) await Task.Delay(50);
            if (op.Status == Windows.Foundation.AsyncStatus.Completed) return op.GetResults();
            throw new Exception("Windows Hello: " + op.Status);
        }

        public static async Task<bool> IsAvailable()
        {
            try
            {
                var a = await Wait(Windows.Security.Credentials.UI.UserConsentVerifier.CheckAvailabilityAsync());
                return a == Windows.Security.Credentials.UI.UserConsentVerifierAvailability.Available;
            }
            catch { return false; }
        }

        // true = verified, false = cancelled/failed, null = Windows Hello not usable here.
        public static async Task<bool?> Verify(IntPtr owner, string message)
        {
            if (!await IsAvailable()) return null;
            try
            {
                Windows.Foundation.IAsyncOperation<Windows.Security.Credentials.UI.UserConsentVerificationResult> op;
                try
                {
                    // Parented to our window so the prompt appears in front of it.
                    var interop = (IUserConsentVerifierInterop)System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeMarshal
                        .GetActivationFactory(typeof(Windows.Security.Credentials.UI.UserConsentVerifier));
                    op = interop.RequestVerificationForWindowAsync(owner, message, ref AsyncOpIid);
                }
                catch { op = Windows.Security.Credentials.UI.UserConsentVerifier.RequestVerificationAsync(message); }
                var r = await Wait(op);
                return r == Windows.Security.Credentials.UI.UserConsentVerificationResult.Verified;
            }
            catch { return null; }
        }
    }

    static class Passphrase
    {
        const int Iterations = 200000;

        public static void Set(AppSettings s, string pass)
        {
            var salt = new byte[16];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(salt);
            s.PassSalt = Convert.ToBase64String(salt);
            s.PassHash = Convert.ToBase64String(Derive(pass, salt));
        }

        public static bool Check(AppSettings s, string pass)
        {
            if (string.IsNullOrEmpty(s.PassSalt) || string.IsNullOrEmpty(s.PassHash) || pass == null) return false;
            var a = Derive(pass, Convert.FromBase64String(s.PassSalt));
            var b = Convert.FromBase64String(s.PassHash);
            int diff = a.Length ^ b.Length;
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++) diff |= a[i] ^ b[i];   // constant-time compare
            return diff == 0;
        }

        static byte[] Derive(string pass, byte[] salt)
        {
            using (var k = new System.Security.Cryptography.Rfc2898DeriveBytes(pass, salt, Iterations, System.Security.Cryptography.HashAlgorithmName.SHA256))
                return k.GetBytes(32);
        }
    }

    // ------------------------------------------------------------------ credentials

    class Cred
    {
        public string Path, Name, DisplayName, CharacterId;
        public DateTime Modified;

        public static bool IsValid(string path, out string why)
        {
            why = null;
            if (!File.Exists(path)) { why = "file not found"; return false; }
            if (new FileInfo(path).Length == 0) { why = "file is empty"; return false; }
            byte[] plain;
            try { plain = Vault.Read(path); }
            catch (System.Security.Cryptography.CryptographicException) { why = "it can't be decrypted (saved under a different Windows user or PC)"; return false; }
            return IsValidPlain(plain, out why);
        }

        // Checks plain (already decrypted) contents.
        public static bool IsValidPlain(byte[] plain, out string why)
        {
            why = null;
            if (plain.Length == 0) { why = "file is empty"; return false; }
            var text = Encoding.UTF8.GetString(plain);
            var d = Props.ParseText(text);
            if (!d.ContainsKey("JX_SESSION_ID") || !d.ContainsKey("JX_CHARACTER_ID"))
            { why = "it's missing JX_SESSION_ID / JX_CHARACTER_ID"; return false; }
            var dup = Props.DuplicateKeys(text).FirstOrDefault(k => k.StartsWith("JX_", StringComparison.OrdinalIgnoreCase));
            if (dup != null) { why = "it sets " + dup + " more than once"; return false; }
            if (!System.Text.RegularExpressions.Regex.IsMatch(d["JX_CHARACTER_ID"], @"^\d{1,32}$"))
            { why = "JX_CHARACTER_ID isn't a character number"; return false; }
            if (!System.Text.RegularExpressions.Regex.IsMatch(d["JX_SESSION_ID"], @"^[A-Za-z0-9_\-\.]{8,512}$"))
            { why = "JX_SESSION_ID is empty or not a session id"; return false; }
            return true;
        }

        public static Cred Load(string path) { return Load(path, Vault.Read(path)); }

        // From contents already read, so what's shown and what's saved are the same bytes.
        public static Cred Load(string path, byte[] plain)
        {
            var d = Props.ParseText(Encoding.UTF8.GetString(plain));
            var c = new Cred();
            c.Path = path;
            var fn = System.IO.Path.GetFileNameWithoutExtension(path);
            c.Name = fn.StartsWith(Paths.Prefix, StringComparison.OrdinalIgnoreCase) ? fn.Substring(Paths.Prefix.Length) : fn;
            string v;
            c.DisplayName = d.TryGetValue("JX_DISPLAY_NAME", out v) ? v : "";
            c.CharacterId = d.TryGetValue("JX_CHARACTER_ID", out v) ? v : "";
            c.Modified = File.GetLastWriteTime(path);
            return c;
        }

        public static Cred TryActive()
        {
            try { string why; return IsValid(Paths.Active, out why) ? Load(Paths.Active) : null; }
            catch { return null; }
        }
    }

    // ------------------------------------------------------------------ RuneLite profiles

    class ProfileInfo
    {
        public string Name;
        public long Id;
        public bool Active, Sync;
        public string File;

        public static List<ProfileInfo> Load()
        {
            var res = new List<ProfileInfo>();
            try
            {
                var root = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(System.IO.File.ReadAllText(Paths.ProfilesJson));
                object arr;
                if (!root.TryGetValue("profiles", out arr) || !(arr is IEnumerable)) return res;
                foreach (var o in (IEnumerable)arr)
                {
                    var p = o as Dictionary<string, object>;
                    if (p == null) continue;
                    var pi = new ProfileInfo();
                    pi.Name = Convert.ToString(p["name"]);
                    pi.Id = Convert.ToInt64(p["id"]);
                    pi.Active = p.ContainsKey("active") && Convert.ToBoolean(p["active"]);
                    pi.Sync = p.ContainsKey("sync") && Convert.ToBoolean(p["sync"]);
                    if (pi.Id < 0 || pi.Name.StartsWith("$")) continue; // $rsprofile is internal
                    var f = Path.Combine(Paths.ProfilesDir, pi.Name + "-" + pi.Id + ".properties");
                    if (!System.IO.File.Exists(f))
                    {
                        var hits = Directory.GetFiles(Paths.ProfilesDir, "*-" + pi.Id + ".properties");
                        f = hits.Length > 0 ? hits[0] : null;
                    }
                    pi.File = f;
                    res.Add(pi);
                }
            }
            catch { }
            return res;
        }
    }

    // ------------------------------------------------------------------ app settings

    public class LaunchOptions
    {
        public string Profile { get; set; }
        public string World { get; set; }
        public string Scale { get; set; }
        public string ExtraArgs { get; set; }

        public LaunchOptions Clone()
        {
            var o = new LaunchOptions();
            o.Profile = Profile; o.World = World; o.Scale = Scale; o.ExtraArgs = ExtraArgs;
            return o;
        }

        [ScriptIgnore]
        public bool IsEmpty
        {
            get { return Blank(Profile) && Blank(World) && Blank(Scale) && Blank(ExtraArgs); }
        }

        public static bool Blank(string s) { return string.IsNullOrWhiteSpace(s); }
    }

    public class WindowPlace
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public bool Sized { get; set; }       // the user resized it (otherwise the height follows the list)
        public bool Maximized { get; set; }
    }

    public class AppSettings
    {
        public LaunchOptions Defaults { get; set; }
        public Dictionary<string, LaunchOptions> Accounts { get; set; }
        // User-defined list order: account keys (character id, or file name if there's none).
        public List<string> Order { get; set; }
        // How the list is sorted: null = the user's own order (Order, arranged by dragging); "name" = A–Z;
        // "rules" = SortRules first, in their order, then everyone else A–Z.
        public string SortMode { get; set; }
        // Priority rules: account names, top first. * matches anything ("alt *"); a lone * is where
        // accounts no other rule matches go (otherwise they go last).
        public List<string> SortRules { get; set; }
        // Account keys marked "Require authentication" (Windows Hello / passphrase before use).
        public List<string> Secure { get; set; }
        // Fallback passphrase (only used when Windows Hello isn't available): PBKDF2-SHA256.
        public string PassSalt { get; set; }
        public string PassHash { get; set; }
        // Empty credentials.properties once a launched client has read it (default on).
        public bool? WipeActive { get; set; }
        // Encrypt saved account files with DPAPI. On by default; null = not decided yet (a new install).
        public bool? EncryptSaved { get; set; }
        // User chose "Just run" on the install prompt; don't ask again.
        public bool InstallPromptDismissed { get; set; }
        // When Capture mode was last turned on (local DateTime ticks; 0 = unknown). Logins saved since then count as done.
        public long CaptureSince { get; set; }
        // Accounts whose saved login Jagex rejected (401) after a launch: account key -> when (local ticks).
        // Cleared by a later successful launch, or ignored once the saved file is newer (recaptured).
        public Dictionary<string, long> Rejected { get; set; }
        // Where the window was and how big, when it was last closed (null = default: centred, fits the list).
        public WindowPlace Placement { get; set; }
        [ScriptIgnore] public bool Wipe { get { return WipeActive ?? true; } set { WipeActive = value; } }
        // Which game launches start: "rs3" = RuneScape 3 (official client); anything else = Old School via RuneLite.
        public string Game { get; set; }
        // RuneScape.exe chosen by hand, when it couldn't be found automatically.
        public string Rs3Exe { get; set; }
        [ScriptIgnore] public bool IsRs3 { get { return Game == "rs3"; } }
        // The settings file exists but couldn't be read. Starting fresh would silently forget which accounts are
        // set to Require authentication, so instead every account is treated as requiring it and nothing is saved over the file
        // until the user verifies and resets it.
        [ScriptIgnore] public bool Damaged { get; set; }
        public static string DamagedCopy { get { return Paths.AppSettings + ".damaged"; } }

        // A copy of the last settings file that loaded fine, taken at startup before anything is saved.
        public static string BackupCopy { get { return Paths.AppSettings + ".bak"; } }
        static string OldCopy { get { return Paths.AppSettings + ".old"; } }

        static AppSettings Parse(string path)
        {
            try { return new JavaScriptSerializer().Deserialize<AppSettings>(File.ReadAllText(path)); }
            catch { return null; }
        }

        public static AppSettings Load()
        {
            AppSettings s = null;
            var path = Paths.AppSettings;
            bool exists = File.Exists(path);
            if (exists) s = Parse(path);
            if (s != null)
            {
                try { File.Copy(path, BackupCopy, true); } catch { }
            }
            else
            {
                // Missing or unreadable: recover from the newest complete copy a save leaves behind
                // (the new contents, the old file set aside mid-save, or the startup backup), never start empty
                // while one of them can be read.
                foreach (var c in new[] { path + Files.TmpExt, OldCopy, BackupCopy })
                {
                    if (!File.Exists(c)) continue;
                    s = Parse(c);
                    if (s == null) continue;
                    try { if (exists && !File.Exists(DamagedCopy)) File.Copy(path, DamagedCopy); } catch { }
                    try { File.Copy(c, path, true); } catch { }
                    break;
                }
                if (s == null && exists)
                {
                    s = new AppSettings { Damaged = true };
                    try { if (!File.Exists(DamagedCopy)) File.Copy(path, DamagedCopy); } catch { }
                }
            }
            if (s == null) s = new AppSettings();
            if (s.Defaults == null) s.Defaults = new LaunchOptions();
            if (s.Accounts == null) s.Accounts = new Dictionary<string, LaunchOptions>();
            if (s.Order == null) s.Order = new List<string>();
            if (s.SortRules == null) s.SortRules = new List<string>();
            s.SortRules.RemoveAll(string.IsNullOrWhiteSpace);
            if (s.SortMode != ListSort.Name && s.SortMode != ListSort.Rules) s.SortMode = null;
            if (s.Secure == null) s.Secure = new List<string>();
            if (s.Rejected == null) s.Rejected = new Dictionary<string, long>();
            // A hand-edited or damaged file can still be valid JSON: drop entries that would crash later.
            s.Order.RemoveAll(k => k == null);
            s.Secure.RemoveAll(k => k == null);
            foreach (var k in s.Accounts.Where(kv => kv.Key == null || kv.Value == null).Select(kv => kv.Key).ToList()) s.Accounts.Remove(k);
            foreach (var k in s.Rejected.Where(kv => kv.Value < 0 || kv.Value > DateTime.MaxValue.Ticks).Select(kv => kv.Key).ToList()) s.Rejected.Remove(k);
            if (s.CaptureSince < 0 || s.CaptureSince > DateTime.MaxValue.Ticks) s.CaptureSince = 0;
            return s;
        }

        // Returns null on success, otherwise the error message (callers must show it — a silent
        // failure here once left account options only in memory).
        public string Save()
        {
            if (Damaged) return "the settings file couldn't be read, so it isn't being overwritten";
            try
            {
                Directory.CreateDirectory(Paths.AppDir);
                var json = new JavaScriptSerializer().Serialize(this);
                // An EFS-encrypted settings file (e.g. in an encrypted AppData folder) always refuses File.Replace,
                // and trying first cost ~0.65 s of retries on every save, so it goes straight to delete + move.
                bool efs = false;
                try { efs = File.Exists(Paths.AppSettings) && (File.GetAttributes(Paths.AppSettings) & FileAttributes.Encrypted) != 0; }
                catch { }
                if (!efs) { Files.WriteAtomic(Paths.AppSettings, json); return null; }

                // Moves instead of File.Replace keep EFS encryption. The new contents are written completely first, and
                // the old file is only set aside (not deleted) until the new one is in place, so there's always a
                // complete copy on disk: if a move fails the old file goes back, and if the app stops halfway Load()
                // recovers from whichever copy is there.
                var path = Paths.AppSettings;
                var tmp = path + Files.TmpExt;
                try { File.WriteAllText(tmp, json); }
                catch { try { File.Delete(tmp); } catch { } throw; }
                Files.Retry(delegate { if (File.Exists(OldCopy)) File.Delete(OldCopy); File.Move(path, OldCopy); });
                try { Files.Retry(delegate { File.Move(tmp, path); }); }
                catch
                {
                    try { File.Move(OldCopy, path); } catch { }
                    try { File.Delete(tmp); } catch { }
                    throw;
                }
                try { File.Delete(OldCopy); } catch { }
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        public LaunchOptions For(string characterId)
        {
            LaunchOptions o;
            return characterId != null && Accounts.TryGetValue(characterId, out o) ? o : new LaunchOptions();
        }

        // Account value wins over default; extra args are additive.
        public LaunchOptions Effective(string characterId)
        {
            var a = For(characterId);
            var e = new LaunchOptions();
            e.Profile = !LaunchOptions.Blank(a.Profile) ? a.Profile : Defaults.Profile;
            e.World = !LaunchOptions.Blank(a.World) ? a.World : Defaults.World;
            e.Scale = !LaunchOptions.Blank(a.Scale) ? a.Scale : Defaults.Scale;
            e.ExtraArgs = ((Defaults.ExtraArgs ?? "") + " " + (a.ExtraArgs ?? "")).Trim();
            return e;
        }
    }

    // ------------------------------------------------------------------ list sorting

    static class ListSort
    {
        public const string Name = "name", Rules = "rules";

        // "alt 2" before "alt 10": runs of digits compare as numbers, the rest case-insensitively.
        public static readonly IComparer<string> Natural = new NaturalComparer();

        class NaturalComparer : IComparer<string>
        {
            public int Compare(string a, string b)
            {
                a = a ?? ""; b = b ?? "";
                int i = 0, j = 0;
                while (i < a.Length && j < b.Length)
                {
                    if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                    {
                        int si = i, sj = j;
                        while (i < a.Length && char.IsDigit(a[i])) i++;
                        while (j < b.Length && char.IsDigit(b[j])) j++;
                        var na = a.Substring(si, i - si).TrimStart('0');
                        var nb = b.Substring(sj, j - sj).TrimStart('0');
                        int c = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : string.CompareOrdinal(na, nb);
                        if (c != 0) return c;
                    }
                    else
                    {
                        int c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                        if (c != 0) return c;
                        i++; j++;
                    }
                }
                int r = (a.Length - i).CompareTo(b.Length - j);
                return r != 0 ? r : string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            }
        }

        // Rules from the editor: one per line or separated by commas.
        public static List<string> Parse(string text)
        {
            return (text ?? "").Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(r => System.Text.RegularExpressions.Regex.Replace(r.Trim(), @"\s+", " "))
                .Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // Spaces, dashes and underscores are ignored on both sides, so "alt *" also matches "alt2" and "Alt_3".
        static string Squash(string s) { return System.Text.RegularExpressions.Regex.Replace(s ?? "", @"[\s\-_]+", ""); }

        static System.Text.RegularExpressions.Regex Pattern(string rule)
        {
            var rx = "^" + System.Text.RegularExpressions.Regex.Escape(Squash(rule)).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            return new System.Text.RegularExpressions.Regex(rx, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }

        // Matched against the account's name and its character's display name.
        public static bool Matches(string rule, string name, string display)
        {
            var p = Pattern(rule);
            return p.IsMatch(Squash(name)) || (!string.IsNullOrEmpty(display) && p.IsMatch(Squash(display)));
        }

        // Each account goes to the first rule that matches it (a lone * last of all); A–Z within a rule.
        public static List<T> Apply<T>(IEnumerable<T> items, List<string> rules, Func<T, string> name, Func<T, string> display)
        {
            var pats = rules.Select(r => r == "*" ? null : Pattern(r)).ToList();
            int rest = rules.IndexOf("*");
            if (rest < 0) rest = rules.Count;
            Func<T, int> rank = x =>
            {
                string n = Squash(name(x)), d = Squash(display(x));
                for (int i = 0; i < pats.Count; i++)
                    if (pats[i] != null && (pats[i].IsMatch(n) || (d.Length > 0 && pats[i].IsMatch(d)))) return i;
                return rest;
            };
            return items.Select(x => new { x, r = rank(x) }).OrderBy(t => t.r).ThenBy(t => name(t.x), Natural).Select(t => t.x).ToList();
        }
    }

    static class Fmt
    {
        public static string Scale(string s)
        {
            if (LaunchOptions.Blank(s)) return null;
            double d;
            if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d))
                return Math.Round(d * 100) + "%";
            return s;
        }

        public static string Summary(LaunchOptions o, bool forDefaults)
        {
            var parts = new List<string>();
            parts.Add(LaunchOptions.Blank(o.Profile) ? (forDefaults ? "Last-used profile" : "Last-used profile") : o.Profile);
            parts.Add(LaunchOptions.Blank(o.World) ? (forDefaults ? "world unchanged" : null) : "World " + o.World);
            var sc = Scale(o.Scale);
            parts.Add(sc != null ? sc + " scale" : (forDefaults ? "system scale" : null));
            if (!LaunchOptions.Blank(o.ExtraArgs)) parts.Add(o.ExtraArgs.Trim());
            return string.Join("  ·  ", parts.Where(p => p != null));
        }

        public static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalMinutes < 1) return "just now";
            if (d.TotalHours < 1) return (int)d.TotalMinutes + "m ago";
            if (d.TotalDays < 1) return (int)d.TotalHours + "h ago";
            if (d.TotalDays < 30) return (int)d.TotalDays + "d ago";
            return t.ToString("d MMM yyyy");
        }

        public static string When(DateTime t)
        {
            if (t.Date == DateTime.Today) return "Today " + t.ToString("t");
            if (t.Date == DateTime.Today.AddDays(-1)) return "Yesterday " + t.ToString("t");
            return t.Year == DateTime.Today.Year ? t.ToString("d MMM") : t.ToString("d MMM yyyy");
        }
    }

    class SecureFlag { public bool Value; }

    // ------------------------------------------------------------------ view model

    public class AccountVM : INotifyPropertyChanged
    {
        public string Path { get; set; }
        public string Name { get; set; }
        public string DisplayName { get; set; }
        public string CharacterId { get; set; }
        public DateTime Modified { get; set; }

        // When this login was saved or last recaptured (the file's timestamp; encrypting/decrypting keeps it).
        public string ModifiedText { get { return Fmt.When(Modified); } }
        public string ModifiedTip { get { return "Login saved " + Modified.ToString("dddd d MMMM yyyy, ") + Modified.ToString("t"); } }
        string shownWhen;
        public void RefreshWhen()   // "Today" becomes "Yesterday" at midnight
        {
            var t = ModifiedText;
            if (t == shownWhen) return;
            shownWhen = t;
            Notify("ModifiedText"); Notify("ModifiedTip");
        }
        // Saved since Capture mode was turned on (shown in green).
        bool fresh;
        public bool IsFresh { get { return fresh; } set { if (fresh != value) { fresh = value; Notify("IsFresh"); } } }
        // Jagex rejected this saved login (401) the last time it was launched, and it hasn't been recaptured since.
        DateTime rejected;
        public DateTime RejectedAt { get { return rejected; } set { if (rejected != value) { rejected = value; Notify("IsRejected"); Notify("RejectedTip"); Notify("AutomationName"); } } }
        public bool IsRejected { get { return rejected != DateTime.MinValue; } }
        public string RejectedTip
        {
            get
            {
                return "Jagex rejected this saved login (401 Unauthorized) " + Fmt.When(rejected) +
                    ". The session in it has ended (e.g. after End sessions or signing in again elsewhere).\n" +
                    "Fix: turn on Capture, then play this character once from the Jagex Launcher.";
            }
        }

        string summary = "";
        public string Summary { get { return summary; } set { summary = value; Notify("Summary"); } }

        public string DisplayHint
        {
            get
            {
                return !string.IsNullOrEmpty(DisplayName) && !string.Equals(DisplayName, Name, StringComparison.OrdinalIgnoreCase) ? DisplayName : "";
            }
        }

        bool active;
        public bool IsActive { get { return active; } set { if (active != value) { active = value; Notify("IsActive"); Notify("AutomationName"); } } }

        // What a screen reader says for the row: the name plus the states the row's badges show.
        public string AutomationName
        {
            get
            {
                var parts = new List<string> { Name };
                if (DisplayHint.Length > 0) parts.Add(DisplayHint);
                if (secure) parts.Add("requires authentication");
                if (running > 0) parts.Add(running > 1 ? "running " + running + " times" : "running");
                if (IsRejected) parts.Add("login rejected");
                if (active) parts.Add("in credentials file");
                return string.Join(", ", parts);
            }
        }

        // Number of open RuneLite windows titled with this account's character name.
        int running;
        public int RunningCount
        {
            get { return running; }
            set { if (running != value) { running = value; Notify("RunningCount"); Notify("IsRunning"); Notify("RunningText"); Notify("AutomationName"); } }
        }
        public bool IsRunning { get { return running > 0; } }
        public string RunningText { get { return running > 1 ? "Running ×" + running : "Running"; } }

        bool secure;
        public bool IsSecure { get { return secure; } set { if (secure != value) { secure = value; Notify("IsSecure"); Notify("AutomationName"); } } }

        // Stable key for the saved list order.
        public string Key { get { return !string.IsNullOrEmpty(CharacterId) ? CharacterId : "file:" + Name; } }

        // True while this row is being dragged to a new position.
        bool isDragging;
        public bool IsDragging { get { return isDragging; } set { if (isDragging != value) { isDragging = value; Notify("IsDragging"); } } }

        int order;
        public int Order { get { return order; } set { if (order != value) { order = value; Notify("Order"); Notify("OrderText"); } } }
        public string OrderText { get { return order > 0 ? order.ToString() : ""; } }

        public event PropertyChangedEventHandler PropertyChanged;
        void Notify(string p) { var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(p)); }
    }

    // ------------------------------------------------------------------ window detection

    static class Win32
    {
        delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        // Visible top-level windows titled "RuneLite…" owned by RuneLite / java processes.
        public static Dictionary<IntPtr, string> RuneLiteWindows()
        {
            var res = new Dictionary<IntPtr, string>();
            var procNames = new Dictionary<uint, string>();
            EnumProc cb = (h, l) =>
            {
                if (!IsWindowVisible(h)) return true;
                var sb = new StringBuilder(256);
                GetWindowText(h, sb, sb.Capacity);
                var title = sb.ToString();
                if (!title.StartsWith("RuneLite")) return true;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                string pn;
                if (!procNames.TryGetValue(pid, out pn))
                {
                    try { using (var pr = Process.GetProcessById((int)pid)) pn = pr.ProcessName; } catch { pn = ""; }
                    procNames[pid] = pn;
                }
                if (pn.Equals("RuneLite", StringComparison.OrdinalIgnoreCase) || pn.StartsWith("java", StringComparison.OrdinalIgnoreCase))
                    res[h] = title;
                return true;
            };
            EnumWindows(cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            return res;
        }

        public static string TitleOf(IntPtr h)
        {
            var sb = new StringBuilder(256);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        // Calls back (on the UI thread) whenever another window comes to the foreground.
        public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        const uint EVENT_SYSTEM_FOREGROUND = 3, WINEVENT_OUTOFCONTEXT = 0;
        public static IntPtr HookForeground(WinEventProc proc)
        {
            return SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, proc, 0, 0, WINEVENT_OUTOFCONTEXT);
        }
    }

    // ------------------------------------------------------------------ RuneScape 3 (official client)

    // The Jagex Launcher starts RS3 by running RuneScape.exe (no arguments) with the login in the same five
    // JX_ environment variables RuneLite uses; RuneScape.exe fetches the game config and starts rs2client.exe,
    // which inherits them. A Jagex account's character id is shared by both games, so a saved OSRS login
    // starts RS3 too while its session is still active. Nothing is written to disk.
    static class Rs3
    {
        public static readonly string[] Names = { "JX_SESSION_ID", "JX_CHARACTER_ID", "JX_DISPLAY_NAME", "JX_ACCESS_TOKEN", "JX_REFRESH_TOKEN" };

        public static string FindExe(string saved)
        {
            if (!string.IsNullOrEmpty(saved) && File.Exists(saved)) return saved;
            var hives = new[] { Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryHive.CurrentUser };
            var views = new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 };
            foreach (var hive in hives)
                foreach (var view in views)
                {
                    var p = FromKey(hive, view, @"Software\Jagex\JagexLauncher\RuneScape", "RuneScape.exe");
                    if (p == null) p = FromKey(hive, view, @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Jagex Launcher", @"Games\RuneScape\RuneScape.exe");
                    if (p != null) return p;
                }
            return null;
        }

        static string FromKey(Microsoft.Win32.RegistryHive hive, Microsoft.Win32.RegistryView view, string key, string rel)
        {
            try
            {
                using (var b = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, view))
                using (var k = b.OpenSubKey(key))
                {
                    var loc = k == null ? null : k.GetValue("InstallLocation") as string;
                    if (string.IsNullOrEmpty(loc)) return null;
                    var p = Path.Combine(loc.Trim('"'), rel);
                    return File.Exists(p) ? p : null;
                }
            }
            catch { return null; }
        }

        public const string Publisher = "Jagex Limited";

        public static void Start(string exe, Dictionary<string, string> login)
        {
            // checked again right before each start, in case the file was swapped since the launch began
            if (!Signature.IsSignedBy(exe, Publisher)) throw new Exception("RuneScape.exe is no longer signed by " + Publisher + "; nothing was passed to it");
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
            foreach (var n in Names)
            {
                string v;
                psi.EnvironmentVariables[n] = login.TryGetValue(n, out v) ? v : "";
            }
            Process.Start(psi).Dispose();
        }

        // Open RS3 clients: process id -> the character id they were started with (null if unreadable).
        // Read from each client's own environment, so clients started by the Jagex Launcher are matched too.
        static readonly Dictionary<int, string> cache = new Dictionary<int, string>();
        public static Dictionary<int, string> Clients()
        {
            var res = new Dictionary<int, string>();
            foreach (var p in Process.GetProcessesByName("rs2client"))
            {
                using (p)
                {
                    string id;
                    // an unreadable result isn't kept, so it's tried again next time
                    if (!cache.TryGetValue(p.Id, out id)) { id = EnvVar(p.Id, "JX_CHARACTER_ID"); if (id != null) cache[p.Id] = id; }
                    res[p.Id] = id;
                }
            }
            foreach (var gone in cache.Keys.Where(k => !res.ContainsKey(k)).ToList()) cache.Remove(gone);
            return res;
        }

        public static bool HasWindow(int pid)
        {
            try { using (var p = Process.GetProcessById(pid)) return p.MainWindowHandle != IntPtr.Zero; } catch { return false; }
        }

        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
        [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int cls, ref Pbi pbi, int len, out int ret);
        [StructLayout(LayoutKind.Sequential)] struct Pbi { public IntPtr R1, Peb, R2a, R2b, Pid, R3; }

        static IntPtr ReadPtr(IntPtr h, IntPtr a)
        {
            var b = new byte[8];
            IntPtr r;
            if (!ReadProcessMemory(h, a, b, (IntPtr)8, out r)) return IntPtr.Zero;
            return (IntPtr)BitConverter.ToInt64(b, 0);
        }

        // One variable from another (64-bit) process's environment block: PEB -> process parameters -> environment.
        static string EnvVar(int pid, string name)
        {
            if (IntPtr.Size != 8) return null;
            var h = OpenProcess(0x0410, false, pid);   // query information + read memory
            if (h == IntPtr.Zero) return null;
            byte[] buf = null;
            try
            {
                var pbi = new Pbi();
                int ret;
                if (NtQueryInformationProcess(h, 0, ref pbi, Marshal.SizeOf(pbi), out ret) != 0) return null;
                var pp = ReadPtr(h, pbi.Peb + 0x20);
                if (pp == IntPtr.Zero) return null;
                var env = ReadPtr(h, pp + 0x80);
                var sz = new byte[8];
                IntPtr r;
                ReadProcessMemory(h, pp + 0x3F0, sz, (IntPtr)8, out r);
                long size = BitConverter.ToInt64(sz, 0);
                if (size <= 0 || size > (1 << 20)) size = 65536;
                buf = new byte[size];
                ReadProcessMemory(h, env, buf, (IntPtr)size, out r);
                // Only the one variable is decoded; the rest of the block (which holds the session) never becomes a string.
                var key = Encoding.Unicode.GetBytes(name + "=");
                int len = (int)r & ~1;
                for (int i = 0; i + key.Length <= len; i += 2)
                {
                    if (i > 0 && (buf[i - 2] != 0 || buf[i - 1] != 0)) continue;   // must start a variable
                    int k = 0;
                    while (k < key.Length && char.ToUpperInvariant((char)(buf[i + k] | buf[i + k + 1] << 8)) == (char)(key[k] | key[k + 1] << 8)) k += 2;
                    if (k < key.Length) continue;
                    int end = i + k;
                    while (end + 1 < len && (buf[end] != 0 || buf[end + 1] != 0)) end += 2;
                    return Encoding.Unicode.GetString(buf, i + k, end - i - k);
                }
                return null;
            }
            catch { return null; }
            finally { if (buf != null) Array.Clear(buf, 0, buf.Length); CloseHandle(h); }
        }
    }

    // ------------------------------------------------------------------ Authenticode

    static class Signature
    {
        // True when the file's Authenticode signature is intact, chains to a trusted root, and its signer's
        // name is exactly `publisher`. Works offline: no revocation lookups, only cached URL retrieval.
        public static bool IsSignedBy(string path, string publisher)
        {
            try
            {
                if (!File.Exists(path) || !Verify(path)) return false;
                var cert = new System.Security.Cryptography.X509Certificates.X509Certificate2(
                    System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path));
                return cert.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false) == publisher;
            }
            catch { return false; }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileData { public int cbStruct; public string FilePath; public IntPtr File, KnownSubject; }

        [StructLayout(LayoutKind.Sequential)]
        struct TrustData
        {
            public int cbStruct; public IntPtr PolicyData, SipData;
            public int UiChoice, RevocationChecks, UnionChoice; public IntPtr FileInfo;
            public int StateAction; public IntPtr StateData, UrlReference;
            public int ProvFlags, UiContext; public IntPtr SignatureSettings;
        }

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref TrustData data);

        static bool Verify(string path)
        {
            var fd = new FileData { cbStruct = Marshal.SizeOf(typeof(FileData)), FilePath = path };
            var pfd = Marshal.AllocHGlobal(fd.cbStruct);
            try
            {
                Marshal.StructureToPtr(fd, pfd, false);
                var td = new TrustData
                {
                    cbStruct = Marshal.SizeOf(typeof(TrustData)),
                    UiChoice = 2,            // WTD_UI_NONE
                    RevocationChecks = 0,    // WTD_REVOKE_NONE
                    UnionChoice = 1,         // WTD_CHOICE_FILE
                    FileInfo = pfd,
                    ProvFlags = 0x1000,      // WTD_CACHE_ONLY_URL_RETRIEVAL
                };
                var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");   // WINTRUST_ACTION_GENERIC_VERIFY_V2
                return WinVerifyTrust(IntPtr.Zero, ref action, ref td) == 0;
            }
            finally { Marshal.DestroyStructure(pfd, typeof(FileData)); Marshal.FreeHGlobal(pfd); }
        }
    }

    // ------------------------------------------------------------------ colour themes (one per game)

    // The palette brushes are DynamicResources, so replacing them in a window's resources recolours it live.
    static class Theme
    {
        public static bool Rs3;
        static readonly string[][] OsrsPal =
        {
            new[] { "Bg", "#18140F" }, new[] { "Surface", "#221C15" }, new[] { "Surface2", "#2D251C" }, new[] { "SurfaceHover", "#29221A" },
            new[] { "Line", "#3B3126" }, new[] { "Accent", "#E3A93F" }, new[] { "AccentSoft", "#1AE3A93F" }, new[] { "AccentText", "#1C1307" },
            new[] { "Muted", "#B8AC97" }, new[] { "Muted2", "#A09480" },
        };
        static readonly string[][] Rs3Pal =
        {
            new[] { "Bg", "#12161B" }, new[] { "Surface", "#1A2028" }, new[] { "Surface2", "#232B35" }, new[] { "SurfaceHover", "#202832" },
            new[] { "Line", "#2E3845" }, new[] { "Accent", "#4FC3C7" }, new[] { "AccentSoft", "#1A4FC3C7" }, new[] { "AccentText", "#061A1B" },
            new[] { "Muted", "#A7B2BF" }, new[] { "Muted2", "#8D9AA9" },
        };

        // Shared by both games (Styles.xaml holds the same values); set on every Apply so that leaving
        // High Contrast puts them back.
        static readonly string[][] CommonPal =
        {
            new[] { "Text", "#F4F4F5" }, new[] { "Danger", "#F87171" }, new[] { "DangerFill", "#C42B2B" }, new[] { "DangerText", "#FFFFFF" },
            new[] { "DangerSoft", "#26EF4444" }, new[] { "Success", "#4ADE80" }, new[] { "SuccessSoft", "#2622C55E" },
            new[] { "Thumb", "#33FFFFFF" }, new[] { "ThumbHover", "#66FFFFFF" },
        };

        // Windows High Contrast: every token maps to one of the user's chosen system colours, so the app
        // follows their theme instead of its own dark palette. Selection and actions use Highlight;
        // states keep their text labels ("Running", "Login rejected"), so nothing relies on hue alone.
        public static bool High { get { return SystemParameters.HighContrast; } }
        static Color HighColor(string key)
        {
            switch (key)
            {
                case "Accent": case "DangerFill": return SystemColors.HighlightColor;
                case "AccentText": case "DangerText": return SystemColors.HighlightTextColor;
                case "Line": case "Text": case "Muted": case "Muted2": case "Danger": case "Success": case "Thumb": case "ThumbHover":
                    return SystemColors.WindowTextColor;
                default: return SystemColors.WindowColor;   // backgrounds and soft tints
            }
        }

        public static Color Bg { get { return High ? SystemColors.WindowColor : Parse((Rs3 ? Rs3Pal : OsrsPal)[0][1]); } }
        static Color Parse(string s) { return (Color)ColorConverter.ConvertFromString(s); }

        public static void Apply(Window w)
        {
            foreach (var kv in CommonPal.Concat(Rs3 ? Rs3Pal : OsrsPal))
            {
                var b = new SolidColorBrush(High ? HighColor(kv[0]) : Parse(kv[1]));
                b.Freeze();
                w.Resources[kv[0]] = b;
            }
            GameTabs(w);
            Ui.Caption(w);
        }

        // The game banners draw their own wordmark colours; in High Contrast they switch to system colours
        // too, and get their colours back when it's turned off.
        static readonly Dictionary<DependencyObject, Tuple<DependencyProperty, object>[]> tabColours =
            new Dictionary<DependencyObject, Tuple<DependencyProperty, object>[]>();
        static void GameTabs(Window w)
        {
            foreach (var name in new[] { "OsrsTab", "Rs3Tab" })
            {
                var tab = w.FindName(name) as ContentControl;
                if (tab == null) continue;
                var parts = new List<DependencyObject> { tab };
                Walk(tab.Content as DependencyObject, parts);
                foreach (var d in parts)
                {
                    var prop = d is Control ? Control.BackgroundProperty : d is Border ? Border.BackgroundProperty : d is TextBlock ? TextBlock.ForegroundProperty : null;
                    if (prop == null) continue;
                    if (High)
                    {
                        if (!tabColours.ContainsKey(d))
                        {
                            var saved = new List<Tuple<DependencyProperty, object>> { Tuple.Create(prop, d.ReadLocalValue(prop)) };
                            if (d is Control) saved.Add(Tuple.Create(Control.BorderBrushProperty, d.ReadLocalValue(Control.BorderBrushProperty)));
                            tabColours[d] = saved.ToArray();
                        }
                        ((FrameworkElement)d).SetResourceReference(prop, d is TextBlock ? "Text" : "Bg");
                        if (d is Control) ((FrameworkElement)d).SetResourceReference(Control.BorderBrushProperty, "Text");
                    }
                    else
                    {
                        Tuple<DependencyProperty, object>[] saved;
                        if (!tabColours.TryGetValue(d, out saved)) continue;
                        foreach (var t in saved)
                            if (t.Item2 == DependencyProperty.UnsetValue) d.ClearValue(t.Item1); else d.SetValue(t.Item1, t.Item2);
                        tabColours.Remove(d);
                    }
                }
            }
        }
        static void Walk(DependencyObject d, List<DependencyObject> into)
        {
            if (d == null) return;
            into.Add(d);
            foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) Walk(c, into);
        }
    }

    // ------------------------------------------------------------------ UI plumbing

    static class Ui
    {
        static string styles;
        static ImageSource icon;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        static string Res(string name)
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (var r = new StreamReader(s)) return r.ReadToEnd();
        }

        public static Window Load(string name)
        {
            if (styles == null) styles = Res("Styles.xaml");
            var w = (Window)XamlReader.Parse(Res(name).Replace("{{STYLES}}", styles));
            if (icon == null)
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
                {
                    var dec = new IconBitmapDecoder(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    icon = dec.Frames.OrderByDescending(f => f.PixelWidth).First();
                    icon.Freeze();
                }
            }
            w.Icon = icon;
            Theme.Apply(w);
            ApplyTextScale(w, TextScale);
            w.SourceInitialized += delegate { DarkChrome(w); };
            // Dialogs close on Escape from any field, the same as Cancel. An open drop-down closes first.
            if (name != "MainWindow.xaml")
                w.PreviewKeyDown += (s, e) =>
                {
                    if (e.Key != Key.Escape) return;
                    var combo = Keyboard.FocusedElement as DependencyObject;
                    while (combo != null && !(combo is ComboBox)) combo = (combo is Visual ? VisualTreeHelper.GetParent(combo) : null) ?? LogicalTreeHelper.GetParent(combo);
                    if (combo != null && ((ComboBox)combo).IsDropDownOpen) return;
                    e.Handled = true;
                    w.Close();   // a modal dialog closed this way returns false, like Cancel
                };
            return w;
        }

        static void DarkChrome(Window w)
        {
            var h = new WindowInteropHelper(w).Handle;
            int on = 1;
            if (DwmSetWindowAttribute(h, 20, ref on, 4) != 0) DwmSetWindowAttribute(h, 19, ref on, 4);
            Caption(w);
        }

        // Title bar in the theme's background colour (Windows 11+; ignored elsewhere).
        public static void Caption(Window w)
        {
            var h = new WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero) return;
            var c = Theme.Bg;
            int caption = c.R | (c.G << 8) | (c.B << 16);   // COLORREF is BGR
            DwmSetWindowAttribute(h, 35, ref caption, 4);
        }

        public static T Find<T>(Window w, string name) where T : class { return w.FindName(name) as T; }

        // Windows Settings > Accessibility > Text size (100-225%). WPF on .NET Framework ignores it, so each
        // window scales itself: its content, menus, tooltips and dropdowns use the "TextScale" transform.
        public static double TextScale
        {
            get
            {
                try
                {
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility"))
                    {
                        var v = k == null ? null : k.GetValue("TextScaleFactor");
                        int pct = v is int ? (int)v : 100;
                        return Math.Max(1.0, Math.Min(2.25, pct / 100.0));
                    }
                }
                catch { return 1.0; }
            }
        }

        public static void ApplyTextScale(Window w, double s)
        {
            var o = w.Resources["TextScaleValue"];
            double old = o is double ? (double)o : 1.0;
            var t = new ScaleTransform(s, s);
            t.Freeze();
            w.Resources["TextScale"] = t;
            w.Resources["TextScaleValue"] = s;
            if (Math.Abs(old - s) < 0.001) return;
            // The window grows with its content, so text gets bigger rather than wrapping into a narrow column.
            double f = s / old;
            w.MinWidth *= f;
            if (!double.IsNaN(w.Width)) w.Width *= f;
            if (w.SizeToContent == SizeToContent.Manual && !double.IsNaN(w.Height)) w.Height *= f;
        }

        // Tells Narrator a live region (AutomationProperties.LiveSetting) has new text.
        public static void Announce(UIElement e)
        {
            try
            {
                var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(e)
                           ?? System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(e);
                if (peer != null) peer.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
            }
            catch { }
        }
    }

    static class Dialogs
    {
        // 0 = cancel, 1 = primary, 2 = alt
        public static int Show(Window owner, string heading, string message, string primary, string alt, bool danger, string input, out string text)
        {
            var w = Ui.Load("Dialog.xaml");
            w.Owner = owner;
            w.Title = owner != null ? owner.Title : AppInfo.Name;
            Ui.Find<TextBlock>(w, "Heading").Text = heading;
            var msg = Ui.Find<TextBlock>(w, "Message");
            if (string.IsNullOrEmpty(message)) msg.Visibility = Visibility.Collapsed; else msg.Text = message;

            var box = Ui.Find<TextBox>(w, "Input");
            if (input != null)
            {
                box.Visibility = Visibility.Visible;
                box.Text = input;
                w.Loaded += delegate { box.Focus(); box.SelectAll(); };
            }

            var p = Ui.Find<Button>(w, "Primary");
            p.Content = primary;
            if (danger) p.Style = (Style)w.FindResource("DangerButton");
            var a = Ui.Find<Button>(w, "Alt");
            if (alt != null) { a.Content = alt; a.Visibility = Visibility.Visible; }

            int result = 0;
            p.Click += delegate { result = 1; w.Close(); };
            a.Click += delegate { result = 2; w.Close(); };
            w.ShowDialog();
            text = box.Text;
            return result;
        }

        public static bool Confirm(Window owner, string heading, string message, string primary, bool danger)
        {
            string t;
            return Show(owner, heading, message, primary, null, danger, null, out t) == 1;
        }

        public static string Prompt(Window owner, string heading, string message, string initial, string primary)
        {
            string t;
            return Show(owner, heading, message, primary, null, false, initial ?? "", out t) == 1 ? t : null;
        }

        public static void Info(Window owner, string heading, string message)
        {
            string t;
            Show(owner, heading, message, "OK", null, false, null, out t);
        }

        // Password prompt. confirm=true shows a second box that must match (for creating a passphrase).
        // validate returns an error message to keep the dialog open, or null to accept.
        public static string Secret(Window owner, string heading, string message, string primary, bool confirm, Func<string, string> validate)
        {
            var w = Ui.Load("Dialog.xaml");
            w.Owner = owner;
            w.Title = owner != null ? owner.Title : AppInfo.Name;
            Ui.Find<TextBlock>(w, "Heading").Text = heading;
            var msg = Ui.Find<TextBlock>(w, "Message");
            if (string.IsNullOrEmpty(message)) msg.Visibility = Visibility.Collapsed; else msg.Text = message;
            var p1 = Ui.Find<PasswordBox>(w, "Secret");
            var p2 = Ui.Find<PasswordBox>(w, "Secret2");
            var err = Ui.Find<TextBlock>(w, "DlgError");
            p1.Visibility = Visibility.Visible;
            if (confirm) p2.Visibility = Visibility.Visible;
            w.Loaded += delegate { p1.Focus(); };
            var ok = Ui.Find<Button>(w, "Primary");
            ok.Content = primary;
            string result = null;
            ok.Click += delegate
            {
                string e = null;
                if (p1.Password.Length == 0) e = "Enter a passphrase.";
                else if (confirm && p1.Password != p2.Password) e = "The two passphrases don't match.";
                else if (validate != null) e = validate(p1.Password);
                if (e != null) { err.Text = e; err.Visibility = Visibility.Visible; Ui.Announce(err); p1.SelectAll(); p1.Focus(); return; }
                result = p1.Password;
                w.Close();
            };
            w.ShowDialog();
            return result;
        }
    }

    // ------------------------------------------------------------------ main window

    // partial: a local build can add to it (see the Local* hooks); the published app has none.
    partial class MainController
    {
        readonly Window win;
        readonly ListBox list;
        readonly TextBox search;
        readonly TextBlock searchHint, activeText, selText, statusText, launchText, defaultsText,
                           progressText, progressSub, emptyTitle, emptyBody;
        readonly System.Windows.Shapes.Ellipse activeDot;
        readonly Button launchBtn;
        Button editSelBtn;
        readonly FrameworkElement emptyPanel, progressPanel;
        readonly ProgressBar progress;
        readonly CheckBox capture;
        RadioButton osrsTab, rs3Tab;
        readonly ICollectionView view;

        readonly ObservableCollection<AccountVM> items = new ObservableCollection<AccountVM>();
        readonly List<AccountVM> selOrder = new List<AccountVM>();
        readonly AppSettings settings = AppSettings.Load();
        readonly DispatcherTimer reloadTimer, statusTimer;
        readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();

        bool suppressSel, loadingCapture, busy;
        string lastActive;                              // fingerprint of credentials.properties last looked at by Capture
        Border plainWarn; TextBlock plainWarnText; Button plainClearBtn;
        System.Windows.Forms.NotifyIcon tray;           // shown only briefly, to post a Windows notification
        CancellationTokenSource cts;
        AccountVM ctxItem;

        public Window Window { get { return win; } }

        public MainController()
        {
            Directory.CreateDirectory(Paths.Store);
            Paths.MovePrevFiles();
            Paths.PrunePrevFiles();
            Files.CleanupTemp(Paths.Store, Paths.PrevDir, Paths.RuneLiteDir, Paths.ProfilesDir, Paths.AppDir);
            Theme.Rs3 = settings.IsRs3;
            win = Ui.Load("MainWindow.xaml");

            list = Ui.Find<ListBox>(win, "List");
            search = Ui.Find<TextBox>(win, "Search");
            win.Title = AppInfo.Name + "  v" + AppInfo.Version;
            searchHint = Ui.Find<TextBlock>(win, "SearchHint");
            activeText = Ui.Find<TextBlock>(win, "ActiveText");
            activeDot = Ui.Find<System.Windows.Shapes.Ellipse>(win, "ActiveDot");
            plainWarn = Ui.Find<Border>(win, "PlainWarn");
            plainWarnText = Ui.Find<TextBlock>(win, "PlainWarnText");
            plainClearBtn = Ui.Find<Button>(win, "PlainClearBtn");
            plainClearBtn.Click += delegate { ClearPlainLogin(); };
            selText = Ui.Find<TextBlock>(win, "SelText");
            statusText = Ui.Find<TextBlock>(win, "StatusText");
            launchText = Ui.Find<TextBlock>(win, "LaunchText");
            defaultsText = Ui.Find<TextBlock>(win, "DefaultsText");
            progressText = Ui.Find<TextBlock>(win, "ProgressText");
            progressSub = Ui.Find<TextBlock>(win, "ProgressSub");
            emptyTitle = Ui.Find<TextBlock>(win, "EmptyTitle");
            emptyBody = Ui.Find<TextBlock>(win, "EmptyBody");
            launchBtn = Ui.Find<Button>(win, "LaunchBtn");
            emptyPanel = Ui.Find<FrameworkElement>(win, "EmptyPanel");
            progressPanel = Ui.Find<FrameworkElement>(win, "ProgressPanel");
            progress = Ui.Find<ProgressBar>(win, "Progress");
            capture = Ui.Find<CheckBox>(win, "Capture");

            list.ItemsSource = items;
            view = CollectionViewSource.GetDefaultView(items);
            view.Filter = o => Matches((AccountVM)o);

            var searchClear = Ui.Find<Button>(win, "SearchClear");
            search.TextChanged += delegate
            {
                searchHint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                searchClear.Visibility = search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                view.Refresh();
                UpdateEmpty();
            };
            searchClear.Click += delegate { search.Clear(); search.Focus(); };
            search.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape && search.Text.Length > 0) { search.Clear(); e.Handled = true; } };

            list.SelectionChanged += OnSelectionChanged;
            list.MouseDoubleClick += (s, e) =>
            {
                var a = ItemFrom(e.OriginalSource);
                if (a == null) return;
                e.Handled = true;
                Launch(new List<AccountVM> { a });
            };
            list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnListButton));
            list.KeyDown += OnListKey;
            // Escape anywhere in the window (once the search box has had its turn at clearing itself) deselects every account.
            win.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape || e.Handled || list.SelectedItems.Count == 0) return;
                e.Handled = true;
                list.UnselectAll();
            };
            BuildContextMenu();
            SetupDragDrop();
            SetupFileDrop();

            Ui.Find<Button>(win, "SaveBtn").Click += delegate { SaveCurrent(); };
            Ui.Find<Button>(win, "FolderBtn").Click += delegate { Process.Start("explorer.exe", "\"" + Paths.Store + "\""); };
            Ui.Find<Button>(win, "RefreshBtn").Click += delegate { Reload(); Toast("Refreshed"); };
            updateBtn = Ui.Find<Button>(win, "UpdateBtn");
            updateBtn.Click += delegate { CheckForUpdates(); };
            Updater.CleanupTemp();
            // One quiet check a few seconds after opening: the icon turns green if there's a newer release.
            var updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            updateTimer.Tick += delegate { updateTimer.Stop(); CheckQuietly(); };
            updateTimer.Start();
            Ui.Find<Button>(win, "SelectAllBtn").Click += delegate { list.SelectAll(); };
            sortBtn = Ui.Find<Button>(win, "SortBtn");
            sortText = Ui.Find<TextBlock>(win, "SortText");
            sortBtn.Click += delegate { ShowSortMenu(); };
            UpdateSortButton();
            Ui.Find<Button>(win, "ClearBtn").Click += delegate { list.UnselectAll(); };
            Ui.Find<Button>(win, "CancelBtn").Click += delegate { if (cts != null) cts.Cancel(); };
            Ui.Find<Button>(win, "DefaultsBtn").Click += delegate { EditDefaults(); };
            launchBtn.Click += delegate { Launch(selOrder.ToList()); };
            editSelBtn = Ui.Find<Button>(win, "EditSelBtn");
            editSelBtn.Click += delegate { EditSelected(); };
            capture.Checked += delegate { if (!loadingCapture) SetCaptureMode(true); };
            capture.Unchecked += delegate { if (!loadingCapture) SetCaptureMode(false); };
            // Encryption is on unless the user turned it off. (Installs from before 1.0.18 already have a saved choice.)
            if (settings.EncryptSaved == null)
            {
                settings.EncryptSaved = true;
                if (!settings.Damaged) Persist();
            }
            encryptBox = Ui.Find<CheckBox>(win, "EncryptBox");
            encryptBox.IsChecked = Encrypt;
            encryptBox.Click += delegate
            {
                bool want = encryptBox.IsChecked == true;
                encryptBox.IsChecked = Encrypt;            // show the real state until the change succeeds
                if (want) { SetEncrypt(true); encryptBox.IsChecked = true; return; }
                if (items.Any(x => x.IsSecure))
                {
                    Dialogs.Info(win, "Accounts that require authentication need encryption", "Turn off Require authentication on those accounts (🔒) first.");
                    return;
                }
                if (!Dialogs.Confirm(win, "Stop encrypting saved accounts?",
                    "Your saved account files will be turned back into plain text. Anyone with access to this PC's files could copy them and use the logins.",
                    "Decrypt files", true)) return;
                SetEncrypt(false);
                encryptBox.IsChecked = Encrypt;
            };
            var wipeBox = Ui.Find<CheckBox>(win, "WipeBox");
            wipeBox.IsChecked = settings.Wipe;
            wipeBox.Checked += delegate { settings.Wipe = true; Persist(); if (!busy && Cred.TryActive() != null && items.Any(x => x.IsActive)) ClearActive(); Toast("credentials.properties will be cleared after each launch"); };
            wipeBox.Unchecked += delegate { settings.Wipe = false; Persist(); Toast("credentials.properties will be kept after launch"); };
            SetupGame();

            reloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            reloadTimer.Tick += delegate { reloadTimer.Stop(); Reload(); UpdateFromCapture(); };
            statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            statusTimer.Tick += delegate { statusTimer.Stop(); statusText.Text = ""; };
            var runningTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            runningTimer.Tick += delegate { RefreshRunning(); };
            runningTimer.Start();

            Watch(Paths.RuneLiteDir, "credentials.properties");
            Watch(Paths.Store, "*" + Paths.Ext);

            // Window fits its content (grows/shrinks with the account count) until the list shows about
            // 12 rows (or 40% of the screen on a small one), then the list scrolls. Once the user drag-resizes,
            // the list fills the window, and that size and position are remembered for next time.
            list.MaxHeight = Math.Max(160, Math.Min(SystemParameters.WorkArea.Height * 0.4, 12 * 33));
            win.SizeChanged += delegate
            {
                if (win.SizeToContent == SizeToContent.Manual && !double.IsPositiveInfinity(list.MaxHeight))
                {
                    list.MaxHeight = double.PositiveInfinity;
                    list.VerticalAlignment = VerticalAlignment.Stretch;
                }
            };
            RestorePlacement();
            win.Closing += OnClosing;

            LoadCaptureMode();
            UpdateDefaultsText();
            Reload();
            lastActive = ActiveStamp();   // only logins written after opening are announced
            StartLoginWatch();
            LocalInit();
            win.Closed += delegate { if (tray != null) { tray.Visible = false; tray.Dispose(); } };
            // With "Clear after launch" on, don't leave a plain-text session lying around from earlier:
            // if credentials.properties belongs to a saved account, sync it into the encrypted copy and remove it.
            // (An unsaved capture is left alone so it can still be saved.)
            if (settings.Wipe && items.Any(x => x.IsActive)) ClearActive();

            if (settings.Damaged) win.ContentRendered += OfferReset;
            else win.ContentRendered += OfferInstall;
        }

        // The settings file couldn't be read: every account stays locked behind verification until the user
        // proves it's them and chooses to start fresh.
        async void OfferReset(object sender, EventArgs e)
        {
            win.ContentRendered -= OfferReset;
            string _;
            int r = Dialogs.Show(win, "Settings couldn't be read",
                "The swapper's settings file is damaged. Until it's reset, every account asks for verification, " +
                "because the app can't tell which ones you set to Require authentication.\n\n" +
                "Resetting verifies it's you, then starts fresh: launch options, order and Require authentication choices are cleared, " +
                "but saved accounts are kept. A copy of the damaged file is at " + AppSettings.DamagedCopy + ".",
                "Verify and reset", "Not now", false, null, out _);
            if (r != 1) return;
            if (!await Authorize(items.ToList(), "Reset settings for")) return;
            settings.Damaged = false;
            settings.EncryptSaved = true;
            if (!Persist()) return;
            encryptBox.IsChecked = Encrypt;
            Reload();
            Toast("Settings reset");
        }

        // ---------------- encryption switch

        CheckBox encryptBox;
        bool Encrypt { get { return settings.EncryptSaved == true; } }

        void SetEncrypt(bool on)
        {
            int changed = 0, failed = 0;
            if (!on)
            {
                // Check that every file can be decrypted before changing any, so a failure doesn't leave a mix.
                var bad = new List<string>();
                foreach (var p in LoginFiles())
                    try { if (Vault.IsEncryptedFile(p)) Vault.Read(p); } catch { bad.Add(Path.GetFileName(p)); }
                if (bad.Count > 0)
                {
                    Dialogs.Info(win, "Encryption stays on",
                        "These files can't be decrypted (saved under a different Windows user or PC, or damaged), so nothing was changed:\n\n" +
                        string.Join("\n", bad.Take(12)) + (bad.Count > 12 ? "\n…and " + (bad.Count - 12) + " more" : ""));
                    settings.EncryptSaved = true;
                    Persist();
                    return;
                }
            }
            foreach (var p in LoginFiles())
            {
                try { if (on ? Vault.Migrate(p) : Vault.Decrypt(p)) changed++; }
                catch { failed++; }
            }
            if (failed > 0 && !on)
            {
                // couldn't decrypt everything (e.g. files from another PC): stay on so nothing is left half-done
                Dialogs.Info(win, "Some files couldn't be decrypted", failed + " file(s) couldn't be decrypted, so encryption stays on.");
                on = true;
            }
            settings.EncryptSaved = on;   // stays on even if some files failed, so every new save is encrypted
            Persist();
            Reload();
            if (!on) { Toast("Saved accounts are stored as plain files (" + changed + " decrypted)"); return; }
            // Success is only reported after checking every file, not from the count of conversions.
            var plain = PlainLoginFiles();
            if (plain.Count == 0)
                Toast("Saved accounts are encrypted" + (changed > 0 ? " (" + changed + " file" + (changed == 1 ? "" : "s") + " converted)" : ""));
            else
            {
                Toast("Encryption is on, but " + plain.Count + " login file" + (plain.Count == 1 ? " is" : "s are") + " still plain text", true);
                Dialogs.Info(win, "Some logins aren't encrypted",
                    "These files couldn't be encrypted and are still plain text:\n\n" + string.Join("\n", plain.Select(Path.GetFileName)) +
                    "\n\nClose anything that may have them open and turn Encrypt off and on again, or delete them.");
            }
        }

        // Every saved login and kept previous login.
        static IEnumerable<string> LoginFiles()
        {
            var saved = Directory.Exists(Paths.Store) ? Directory.GetFiles(Paths.Store, "*" + Paths.Ext) : new string[0];
            var prev = Directory.Exists(Paths.PrevDir) ? Directory.GetFiles(Paths.PrevDir, "*" + Paths.Ext + Paths.PrevExt) : new string[0];
            return saved.Concat(prev);
        }

        // Login files that are plain text on disk, checked one by one (empty files hold nothing).
        static List<string> PlainLoginFiles()
        {
            return LoginFiles().Where(p => { try { return new FileInfo(p).Length > 0 && !Vault.IsEncryptedFile(p); } catch { return false; } }).ToList();
        }

        // ---------------- install / update

        Button updateBtn;
        bool checkingUpdate;

        async void CheckForUpdates()
        {
            if (checkingUpdate) return;
            if (busy) { Toast("Wait for the launch to finish first", true); return; }
            checkingUpdate = true;
            updateBtn.IsEnabled = false;
            Toast("Checking for updates…");
            try
            {
                var r = await Updater.Latest();
                ShowUpdateState(r);
                if (r == null) { Toast("No releases have been published yet"); return; }
                if (r.Version <= Updater.Norm(Version.Parse(AppInfo.Version))) { Toast("You're up to date (v" + AppInfo.Version + ")"); return; }
                bool localHandled = false;
                LocalUpdate(r, ref localHandled);
                if (localHandled) return;

                string _;
                int c = Dialogs.Show(win, "Update to v" + r.Version + "?",
                    "You have v" + AppInfo.Version + ". The update is downloaded from GitHub and checked against the SHA-256 in its release notes " +
                    "before anything is replaced. Your accounts and settings are kept, and the app restarts." +
                    (Installer.IsRunningInstalledCopy ? "" : "\n\nThis copy isn't installed, so the update is installed to your user folder and opened from there."),
                    "Update", "View release", false, null, out _);
                if (c == 2) { Process.Start(r.PageUrl); return; }
                if (c != 1) return;
                if (busy) { Toast("Wait for the launch to finish first", true); return; }

                Toast("Downloading v" + r.Version + "…");
                var exe = await Updater.Download(r);
                // A launch may have started while it downloaded; closing now would skip its cleanup.
                if (busy) { Toast("v" + r.Version + " is downloaded. Check for updates again once the launch has finished", true); return; }
                // The verified new exe installs itself once this process has exited, then reopens the app.
                // --no-desktop: an update never adds a Desktop shortcut (one from before the AltDeck rename is replaced).
                var args = "--install --no-desktop --relaunch --wait " + Process.GetCurrentProcess().Id;
                Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false });
                Application.Current.Shutdown();
            }
            catch (Exception ex) { Toast("Update failed: " + ex.Message, true); }
            finally { checkingUpdate = false; updateBtn.IsEnabled = true; }
        }

        // Background check: no messages, and a failure (offline, GitHub down) just leaves the icon as it was.
        async void CheckQuietly()
        {
            if (checkingUpdate) return;
            try { ShowUpdateState(await Updater.Latest()); } catch { }
        }

        // Green icon with the new version in its tooltip when a newer release exists; normal otherwise.
        void ShowUpdateState(Updater.Release r)
        {
            bool newer = r != null && r.Version > Updater.Norm(Version.Parse(AppInfo.Version));
            if (newer)
            {
                updateBtn.Foreground = (Brush)win.FindResource("Success");
                updateBtn.ToolTip = "Update available: v" + r.Version + " (you have v" + AppInfo.Version + "). Click to install.";
                System.Windows.Automation.AutomationProperties.SetName(updateBtn, "Update available");
            }
            else
            {
                updateBtn.ClearValue(Control.ForegroundProperty);
                updateBtn.ToolTip = "Check for updates";
                System.Windows.Automation.AutomationProperties.SetName(updateBtn, "Check for updates");
            }
        }

        void OfferInstall(object sender, EventArgs e)
        {
            win.ContentRendered -= OfferInstall;
            if (Installer.IsRunningInstalledCopy) return;
            bool update = Installer.IsInstalled;
            if (!update && settings.InstallPromptDismissed) return;

            string _;
            int r = Dialogs.Show(win,
                update ? "Update the installed copy?" : "Install " + AppInfo.Name + "?",
                update
                    ? "An installed copy already exists. Replace it with this version (" + AppInfo.Version + ")? Your accounts and settings are kept."
                    : "Installs to your user folder (no admin needed), adds Start Menu and Desktop shortcuts, and lets you uninstall it from Settings > Apps. Your accounts and settings stay where they are.",
                update ? "Update" : "Install", "Just run", false, null, out _);
            if (r == 0) return;
            if (r == 2) { if (!update) { settings.InstallPromptDismissed = true; Persist(); } return; }
            try
            {
                Installer.Install(true);
                Dialogs.Info(win, update ? "Updated" : "Installed",
                    "Installed to " + Installer.InstallDir + ".\n\nThe app will now restart from there. You can delete the file you downloaded.");
                // --wait: the installed copy waits for this one to close (only one copy may run at a time)
                Process.Start(new ProcessStartInfo(Installer.InstalledExe, "--wait " + Process.GetCurrentProcess().Id) { UseShellExecute = true });
                win.Close();
            }
            catch (Exception ex) { Dialogs.Info(win, "Install failed", ex.Message); }
        }

        // ---------------- list / selection

        bool Matches(AccountVM a)
        {
            var q = search.Text.Trim();
            if (q.Length == 0) return true;
            return a.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                || (a.DisplayName ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                || (a.Summary ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        AccountVM ItemFrom(object src)
        {
            var d = src as DependencyObject;
            if (d == null) return null;
            var c = ItemsControl.ContainerFromElement(list, d) as ListBoxItem;
            return c == null ? null : c.DataContext as AccountVM;
        }

        AccountVM Focused()
        {
            var c = Keyboard.FocusedElement as ListBoxItem;
            if (c != null && c.DataContext is AccountVM) return (AccountVM)c.DataContext;
            return selOrder.LastOrDefault();
        }

        void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (suppressSel) return;
            foreach (AccountVM a in e.RemovedItems) selOrder.Remove(a);
            foreach (AccountVM a in e.AddedItems) if (!selOrder.Contains(a)) selOrder.Add(a);
            Renumber();
        }

        void Renumber()
        {
            foreach (var a in items) a.Order = 0;
            for (int i = 0; i < selOrder.Count; i++) selOrder[i].Order = i + 1;
            if (selOrder.Count == 0)
            {
                int running = items.Count(x => x.IsRunning);
                selText.Text = (items.Count == 1 ? "1 account" : items.Count + " accounts") + (running > 0 ? "  ·  " + running + " running" : "");
            }
            else
                selText.Text = selOrder.Count + " selected";
            UpdateLaunchButton();
        }

        // ---------------- game switch (Old School via RuneLite / RuneScape 3)

        void SetupGame()
        {
            osrsTab = Ui.Find<RadioButton>(win, "OsrsTab");
            rs3Tab = Ui.Find<RadioButton>(win, "Rs3Tab");
            (settings.IsRs3 ? rs3Tab : osrsTab).IsChecked = true;
            osrsTab.Checked += delegate { SetGame(false); };
            rs3Tab.Checked += delegate { SetGame(true); };
            ApplyGame();
            // Changing Windows' Text size resizes every open window straight away.
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += (s, e) =>
                win.Dispatcher.BeginInvoke(new Action(() =>
                {
                    var scale = Ui.TextScale;
                    foreach (Window w in Application.Current.Windows) Ui.ApplyTextScale(w, scale);
                }));
            // Turning Windows High Contrast on or off recolours every open window straight away.
            SystemParameters.StaticPropertyChanged += (s, e) =>
            {
                if (e.PropertyName != "HighContrast") return;
                win.Dispatcher.BeginInvoke(new Action(() => { foreach (Window w in Application.Current.Windows) Theme.Apply(w); }));
            };
        }

        void SetGame(bool rs3)
        {
            if (settings.IsRs3 == rs3) return;
            settings.Game = rs3 ? "rs3" : null;
            Persist();
            ApplyGame();
            Toast(rs3 ? "RuneScape 3: launches start the RuneScape client" : "Old School: launches start RuneLite");
        }

        // Recolours the window and hides what only applies to RuneLite while RS3 is selected.
        void ApplyGame()
        {
            bool rs3 = settings.IsRs3;
            Theme.Rs3 = rs3;
            Theme.Apply(win);
            var vis = rs3 ? Visibility.Collapsed : Visibility.Visible;
            capture.Visibility = vis;
            Ui.Find<FrameworkElement>(win, "WipeBox").Visibility = vis;
            Ui.Find<FrameworkElement>(win, "DefaultsLine").Visibility = vis;
            Ui.Find<FrameworkElement>(win, "DefaultsRow").Visibility = vis;
            foreach (var a in items) a.Summary = AccountSummary(a);
            RefreshRunning();
            UpdateLaunchButton();
        }

        async Task LaunchRs3(List<AccountVM> accts)
        {
            var exe = Rs3.FindExe(settings.Rs3Exe);
            if (exe == null)
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Find RuneScape.exe (in the Jagex Launcher's Games\\RuneScape folder)",
                    Filter = "RuneScape.exe|RuneScape.exe",
                };
                if (dlg.ShowDialog(win) != true) return;
                exe = dlg.FileName;
            }
            // Logins only go to the real client: a RuneScape.exe with a valid Jagex Limited signature.
            if (!Signature.IsSignedBy(exe, Rs3.Publisher))
            {
                if (settings.Rs3Exe != null) { settings.Rs3Exe = null; Persist(); }
                Dialogs.Info(win, "That isn't Jagex's RuneScape client",
                    exe + "\n\nisn't signed by " + Rs3.Publisher + " (or its signature is broken), so no login was passed to it. " +
                    "Reinstall RuneScape from the Jagex Launcher, then launch again.");
                return;
            }
            if (!string.Equals(settings.Rs3Exe, exe, StringComparison.OrdinalIgnoreCase)) { settings.Rs3Exe = exe; Persist(); }

            busy = true;
            batch = accts;
            if (cts != null) cts.Dispose();
            cts = new CancellationTokenSource();
            var token = cts.Token;
            progressPanel.Visibility = Visibility.Visible;
            progress.Value = 0;
            UpdateLaunchButton();
            int launched = 0, unconfirmed = 0;
            try
            {
                // One at a time: each waits for its client window, and is checked to be on the right character
                // (read back from the client's own environment, since RS3's window title has no name).
                for (int i = 0; i < accts.Count; i++)
                {
                    var a = accts[i];
                    string of = accts.Count > 1 ? "  (" + (i + 1) + " of " + accts.Count + ")" : "";
                    progressText.Text = "Launching " + a.Name + of;
                    progressSub.Text = "Starting RuneScape…";
                    progress.Value = (double)i / accts.Count;

                    var login = Props.ParseText(Vault.ReadText(a.Path));
                    var before = new HashSet<int>(Rs3.Clients().Keys);
                    Rs3.Start(exe, login);
                    launched++;

                    int pid = 0;
                    var sw = Stopwatch.StartNew();
                    while (pid == 0 && sw.Elapsed.TotalSeconds < ClientTimeoutSeconds)
                    {
                        await Task.Delay(500, token);
                        foreach (var kv in Rs3.Clients())
                            if (!before.Contains(kv.Key) && Rs3.HasWindow(kv.Key)) { pid = kv.Key; break; }
                        progressSub.Text = "Waiting for the RuneScape window… " + (int)sw.Elapsed.TotalSeconds + "s";
                        progress.Value = (i + Math.Min(0.95, sw.Elapsed.TotalSeconds / 15.0)) / accts.Count;
                    }
                    if (pid == 0)
                        throw new Exception(a.Name + "'s RuneScape window didn't appear within " + ClientTimeoutSeconds + "s, so I stopped");
                    // A client that has only just started may not be readable yet: try for a few seconds.
                    string got = null;
                    for (int t = 0; t < 10; t++)
                    {
                        if (Rs3.Clients().TryGetValue(pid, out got) && got != null) break;
                        await Task.Delay(500, token);
                    }
                    if (got != null && a.CharacterId.Length > 0 && got != a.CharacterId)
                        throw new Exception("RuneScape opened on a different character than " + a.Name + "; stopped");
                    if (got == null) unconfirmed++;
                    RefreshRunning();
                }
                progress.Value = 1;
                // Whether Jagex accepts the saved session only shows in the client itself.
                Toast((accts.Count > 1 ? "Started RuneScape for " + launched + " accounts" : "Started RuneScape for " + accts[0].Name) +
                      (unconfirmed > 0 ? "  ·  couldn't confirm the character of " + unconfirmed : ""), unconfirmed > 0);
            }
            catch (OperationCanceledException) { Toast("Cancelled after " + launched + " of " + accts.Count); }
            catch (Exception ex) { Toast("Launch failed: " + ex.Message, true); }
            finally
            {
                busy = false;
                batch = null;
                progressPanel.Visibility = Visibility.Collapsed;
                UpdateLaunchButton();
                RefreshRunning();
                CloseIfPending();
            }
        }

        void UpdateLaunchButton()
        {
            if (osrsTab != null) { osrsTab.IsEnabled = !busy; rs3Tab.IsEnabled = !busy; }
            launchBtn.IsEnabled = !busy && selOrder.Count > 0;
            launchText.Text = selOrder.Count > 1 ? "Launch " + selOrder.Count + " accounts" : "Launch";
            if (editSelBtn != null)
            {
                editSelBtn.Visibility = selOrder.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                editSelBtn.Content = "Edit " + selOrder.Count;
                editSelBtn.IsEnabled = !busy;
            }
        }

        void UpdateEmpty()
        {
            bool none = items.Count == 0;
            bool noMatch = !none && view.IsEmpty;
            emptyPanel.Visibility = none || noMatch ? Visibility.Visible : Visibility.Collapsed;
            if (none)
            {
                emptyTitle.Text = "No saved accounts yet";
                emptyBody.Text = "Turn on Capture mode, launch a character from the Jagex Launcher, then click Save current.";
            }
            else if (noMatch)
            {
                emptyTitle.Text = "No matches";
                emptyBody.Text = "No account matches \"" + search.Text.Trim() + "\".";
            }
        }

        void Reload()
        {
            var keep = selOrder.Select(a => a.Path).ToList();
            suppressSel = true;
            try
            {
                list.UnselectAll();
                selOrder.Clear();
                items.Clear();
                Directory.CreateDirectory(Paths.Store);
                int migrated = 0, unreadable = 0;
                foreach (var p in Directory.GetFiles(Paths.Store, "*" + Paths.Ext))
                {
                    try { if (Encrypt && Vault.Migrate(p)) migrated++; }
                    catch (Exception ex) { Toast("Couldn't encrypt " + Path.GetFileName(p) + ": " + ex.Message, true); }
                    Cred c;
                    try { c = Cred.Load(p); } catch { unreadable++; continue; }
                    var vm = new AccountVM { Path = c.Path, Name = c.Name, DisplayName = c.DisplayName, CharacterId = c.CharacterId, Modified = c.Modified };
                    vm.IsSecure = settings.Damaged || settings.Secure.Contains(vm.Key);
                    items.Add(vm);
                }
                // previous logins too, so a plain one kept from before encryption was on doesn't stay plain
                if (Encrypt && Directory.Exists(Paths.PrevDir))
                    foreach (var p in Directory.GetFiles(Paths.PrevDir, "*" + Paths.Ext + Paths.PrevExt))
                    {
                        try { if (Vault.Migrate(p)) migrated++; }
                        catch (Exception ex) { Toast("Couldn't encrypt " + Path.GetFileName(p) + ": " + ex.Message, true); }
                    }
                if (migrated > 0) Toast("Encrypted " + migrated + " saved account file" + (migrated == 1 ? "" : "s"));
                if (unreadable > 0) Toast(unreadable + " saved file" + (unreadable == 1 ? " is" : "s are") + " unreadable (encrypted under another Windows user/PC?)", true);
                var sorted = Sorted(items);
                items.Clear();
                foreach (var a in sorted) { a.Summary = AccountSummary(a); items.Add(a); }

                foreach (var path in keep)
                {
                    var a = items.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
                    if (a != null) { selOrder.Add(a); list.SelectedItems.Add(a); }
                }
            }
            finally { suppressSel = false; }
            ApplyRejected();
            Renumber();
            RefreshActive();
            RefreshRunning();
            UpdateEmpty();
        }

        // Marks accounts that have an open client, matched by the "RuneLite - <character>" window title.
        void RefreshRunning()
        {
            const string prefix = "RuneLite - ";
            bool rs3 = settings.IsRs3;
            // RuneLite: counted by display name from "RuneLite - <character>" titles. RS3: by character id,
            // read from each rs2client's environment (its window title has no name).
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var keys = rs3 ? Rs3.Clients().Where(kv => kv.Value != null && Rs3.HasWindow(kv.Key)).Select(kv => kv.Value)
                               : Win32.RuneLiteWindows().Values.Where(t => t.StartsWith(prefix)).Select(t => t.Substring(prefix.Length).Trim());
                foreach (var n in keys)
                {
                    int c;
                    counts[n] = counts.TryGetValue(n, out c) ? c + 1 : 1;
                }
            }
            catch { counts = null; }   // couldn't list windows: leave the Running badges as they are
            foreach (var a in items)
            {
                int c;
                var key = rs3 ? a.CharacterId : a.DisplayName;
                if (counts != null) a.RunningCount = !string.IsNullOrEmpty(key) && counts.TryGetValue(key, out c) ? c : 0;
                a.RefreshWhen();
            }
            // While Capture is on, logins saved since it was turned on are "done": green date + a count,
            // so it's clear how many accounts are left to play through. (Unknown start: since midnight.)
            bool capturing = !rs3 && capture.IsChecked == true;
            var since = settings.CaptureSince > 0 ? new DateTime(settings.CaptureSince) : DateTime.Today;
            foreach (var a in items) a.IsFresh = capturing && a.Modified >= since;
            int total = items.Count(a => a.IsRunning);
            int done = items.Count(a => a.IsFresh);
            int rejectedCount = items.Count(a => a.IsRejected);
            if (selOrder.Count == 0)
                selText.Text = (items.Count == 1 ? "1 account" : items.Count + " accounts") + (total > 0 ? "  ·  " + total + " running" : "")
                    + (capturing && items.Count > 0 ? "  ·  " + done + " of " + items.Count + " captured" : "")
                    + (rejectedCount > 0 ? "  ·  " + rejectedCount + " login" + (rejectedCount == 1 ? "" : "s") + " rejected" : "");
            selText.ToolTip = capturing ? "Green dates: logins captured since you turned Capture on" : null;
        }

        string AccountSummary(AccountVM a)
        {
            var own = settings.For(a.CharacterId);
            return own.IsEmpty || settings.IsRs3 ? "" : Fmt.Summary(settings.Effective(a.CharacterId), false);   // RuneLite options
        }

        void RefreshActive()
        {
            var active = Cred.TryActive();
            foreach (var a in items) a.IsActive = active != null && a.CharacterId == active.CharacterId;
            if (active == null)
            {
                activeText.Text = settings.Wipe ? "credentials.properties is clear (cleared after launch)" : "No active credentials.properties";
                activeDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Muted2");
            }
            else
            {
                bool saved = items.Any(a => a.CharacterId == active.CharacterId);
                var name = active.DisplayName.Length > 0 ? active.DisplayName : "unnamed character";
                activeText.Text = "In credentials file: " + name + (saved ? "" : "  ·  not saved yet");
                activeDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, saved ? "Success" : "Accent");
            }
            RefreshPlainWarning(active);
        }

        // A persistent warning (not a passing status message) for as long as a login sits on disk in plain text:
        // credentials.properties (left after a cancelled/failed launch, kept by choice, or written by Capture),
        // or saved logins that should be encrypted but aren't.
        void RefreshPlainWarning(Cred active)
        {
            var parts = new List<string>();
            bool fileThere = File.Exists(Paths.Active) && new FileInfo(Paths.Active).Length > 0;
            if (fileThere)
            {
                var who = active == null ? "a login" : (active.DisplayName.Length > 0 ? active.DisplayName : "a character") + "'s login";
                parts.Add("credentials.properties holds " + who + " in plain text" +
                    (capture.IsChecked == true ? " (Capture is on, so the Jagex Launcher writes it each time you play)" : "") + ".");
            }
            if (Encrypt)
            {
                int n = PlainLoginFiles().Count;
                if (n > 0) parts.Add(n + " saved login file" + (n == 1 ? " isn't" : "s aren't") + " encrypted yet.");
            }
            // Writes run on this thread, so any temp file seen here is one that couldn't be deleted, not a write in progress.
            int t = Files.Leftovers(Paths.RuneLiteDir, Paths.Store, Paths.PrevDir).Count;
            if (t > 0) parts.Add(t + " leftover temp file" + (t == 1 ? "" : "s") + " (*" + Files.TmpExt + ") in .runelite couldn't be deleted and may hold a login; close whatever has " + (t == 1 ? "it" : "them") + " open and reopen the app.");
            plainWarn.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            plainWarnText.Text = string.Join(" ", parts);
            plainClearBtn.Visibility = fileThere ? Visibility.Visible : Visibility.Collapsed;
        }

        void ClearPlainLogin()
        {
            if (busy) { Toast("Wait for the launch to finish first", true); return; }
            var active = Cred.TryActive();
            bool saved = active != null && items.Any(x => x.CharacterId == active.CharacterId);
            if (!saved && !Dialogs.Confirm(win, "Clear an unsaved login?",
                    "credentials.properties holds a login that isn't saved in the swapper. Clearing it deletes it; " +
                    "you'd need to capture it again from the Jagex Launcher.\n\n(Deleting doesn't securely erase the file's old contents from the disk.)",
                    "Clear", true)) return;
            ClearActive();
            if (!File.Exists(Paths.Active)) Toast("credentials.properties cleared");
        }

        void Watch(string dir, string filter)
        {
            try
            {
                Directory.CreateDirectory(dir);
                var w = new FileSystemWatcher(dir, filter) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
                FileSystemEventHandler h = (s, e) => win.Dispatcher.BeginInvoke(new Action(() => { reloadTimer.Stop(); reloadTimer.Start(); }));
                w.Changed += h; w.Created += h; w.Deleted += h;
                w.Renamed += (s, e) => h(s, e);
                w.EnableRaisingEvents = true;
                watchers.Add(w);
            }
            catch { }
        }

        // ---------------- context menu, keys, row buttons

        void BuildContextMenu()
        {
            var cm = new ContextMenu();
            cm.Style = (Style)win.FindResource(typeof(ContextMenu));
            Action<string, Action> add = (header, act) =>
            {
                var mi = new MenuItem { Header = header, Style = (Style)win.FindResource(typeof(MenuItem)) };
                mi.Click += delegate { if (ctxItem != null) act(); };
                cm.Items.Add(mi);
            };
            add("Launch", () => Launch(new List<AccountVM> { ctxItem }));
            add("Launch options…", () => EditAccount(ctxItem));
            cm.Items.Add(new Separator { Style = (Style)win.FindResource("MenuSeparator") });
            add("Move to top", () => MoveTo(ctxItem, 0));
            add("Move up", () => MoveBy(ctxItem, -1));
            add("Move down", () => MoveBy(ctxItem, 1));
            cm.Items.Add(new Separator { Style = (Style)win.FindResource("MenuSeparator") });
            add("Restore previous login…", () => RestorePrevious(ctxItem));
            add("Rename…", () => Rename(ctxItem));
            add("Show in folder", () => ShowInFolder(ctxItem));
            add("Delete…", () => Delete(ctxItem));
            list.ContextMenu = cm;
            list.ContextMenuOpening += (s, e) =>
            {
                ctxItem = ItemFrom(e.OriginalSource);
                if (ctxItem == null) e.Handled = true;
            };
        }

        void OnListButton(object sender, RoutedEventArgs e)
        {
            var b = e.OriginalSource as Button;
            if (b == null || !"options".Equals(b.Tag)) return;
            var a = b.DataContext as AccountVM;
            if (a != null) { e.Handled = true; EditAccount(a); }
        }

        void OnListKey(object sender, KeyEventArgs e)
        {
            var a = Focused();
            if (e.Key == Key.Enter && selOrder.Count > 0) { e.Handled = true; Launch(selOrder.ToList()); }
            else if (e.Key == Key.Delete && a != null) { e.Handled = true; Delete(a); }
            else if (e.Key == Key.F2 && a != null) { e.Handled = true; Rename(a); }
            else if (e.Key == Key.System && a != null && (e.SystemKey == Key.Up || e.SystemKey == Key.Down))
            {
                e.Handled = true;   // Alt+Up / Alt+Down
                MoveBy(a, e.SystemKey == Key.Up ? -1 : 1);
                var c = list.ItemContainerGenerator.ContainerFromItem(a) as ListBoxItem;
                if (c != null) c.Focus();
            }
        }

        // ---------------- reordering

        AccountVM dragItem;
        Point dragStart;
        bool dragArmed, dragging;
        int dragStartIndex;
        ScrollViewer listScroll;

        void MoveBy(AccountVM a, int delta) { MoveTo(a, items.IndexOf(a) + delta); }

        void MoveTo(AccountVM a, int index)
        {
            int from = items.IndexOf(a);
            if (from < 0) return;
            index = Math.Max(0, Math.Min(items.Count - 1, index));
            if (index == from) return;
            items.Move(from, index);
            SaveOrder();
        }

        // A row moved by hand: that's the user's own order now, so a sort mode that would undo it is turned off.
        void SaveOrder()
        {
            settings.Order = items.Select(x => x.Key).Distinct().ToList();
            if (settings.SortMode != null)
            {
                settings.SortMode = null;
                UpdateSortButton();
                Toast("Sorting is off: the list keeps the order you arranged");
            }
            Persist();
        }

        // The list order for the current sort mode.
        List<AccountVM> Sorted(IEnumerable<AccountVM> accts)
        {
            if (settings.SortMode == ListSort.Name) return accts.OrderBy(a => a.Name, ListSort.Natural).ToList();
            if (settings.SortMode == ListSort.Rules) return ListSort.Apply(accts, settings.SortRules, a => a.Name, a => a.DisplayName);
            // Saved order first; accounts not in it yet go to the end, alphabetically.
            var rank = new Dictionary<string, int>();
            for (int i = 0; i < settings.Order.Count; i++) if (!rank.ContainsKey(settings.Order[i])) rank[settings.Order[i]] = i;
            return accts
                .OrderBy(a => { int r; return rank.TryGetValue(a.Key, out r) ? r : int.MaxValue; })
                .ThenBy(a => a.Name, ListSort.Natural).ToList();
        }

        // ---------------- sort menu

        Button sortBtn;
        TextBlock sortText;

        void UpdateSortButton()
        {
            if (sortText == null) return;
            var label = settings.SortMode == ListSort.Name ? "A–Z" : settings.SortMode == ListSort.Rules ? "Priority" : "Custom";
            sortText.Text = label;
            System.Windows.Automation.AutomationProperties.SetName(sortBtn, "Sort: " + (settings.SortMode == ListSort.Name ? "name" : settings.SortMode == ListSort.Rules ? "priority rules" : "your own order"));
        }

        void ShowSortMenu()
        {
            var cm = new ContextMenu { Style = (Style)win.FindResource(typeof(ContextMenu)), PlacementTarget = sortBtn,
                                       Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            Action<string, string, bool, Action> add = (header, hint, on, act) =>
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new TextBlock { Text = "\uE73E", FontFamily = (FontFamily)win.FindResource("Icons"), FontSize = 11,
                                                 Width = 20, VerticalAlignment = VerticalAlignment.Center, Opacity = on ? 1 : 0 });
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = header });
                if (hint != null)
                {
                    var h = new TextBlock { Text = hint, FontSize = 11.5, Margin = new Thickness(0, 1, 0, 0) };
                    h.SetResourceReference(TextBlock.ForegroundProperty, "Muted2");
                    text.Children.Add(h);
                }
                row.Children.Add(text);
                var mi = new MenuItem { Header = row, Style = (Style)win.FindResource(typeof(MenuItem)) };
                System.Windows.Automation.AutomationProperties.SetName(mi, header + (on ? " (current)" : ""));
                mi.Click += delegate { act(); };
                cm.Items.Add(mi);
            };
            var mode = settings.SortMode;
            add("Your own order", "Drag rows to arrange them", mode == null, () => SetSortMode(null));
            add("Name (A–Z)", "Numbers count as numbers: alt 2 before alt 10", mode == ListSort.Name, () => SetSortMode(ListSort.Name));
            add("Priority rules", settings.SortRules.Count > 0 ? string.Join(", ", settings.SortRules.Take(4)) + (settings.SortRules.Count > 4 ? ", …" : "") : "Pick who goes first",
                mode == ListSort.Rules, () => { if (settings.SortRules.Count == 0) EditSortRules(); else SetSortMode(ListSort.Rules); });
            cm.Items.Add(new Separator { Style = (Style)win.FindResource("MenuSeparator") });
            add("Edit priority rules…", null, false, () => EditSortRules());
            cm.IsOpen = true;
        }

        void SetSortMode(string mode)
        {
            if (settings.SortMode == mode) return;
            settings.SortMode = mode;
            Persist();
            Reload();
            UpdateSortButton();
            Toast(mode == ListSort.Name ? "Sorted by name" : mode == ListSort.Rules ? "Sorted by your priority rules" : "Back to your own order");
        }

        void EditSortRules()
        {
            var w = Ui.Load("Dialog.xaml");
            w.Owner = win;
            w.Title = win.Title;
            Ui.Find<TextBlock>(w, "Heading").Text = "Priority rules";
            Ui.Find<TextBlock>(w, "Message").Text =
                "Accounts are listed in this order, top first, and everyone else after them A–Z. One per line, or separated by commas.\n" +
                "* matches anything: alt * covers alt 1, alt2, alt main… (spaces and dashes don't matter). A line with just * puts everyone else there instead of last.";
            var box = Ui.Find<TextBox>(w, "Input");
            box.Visibility = Visibility.Visible;
            box.AcceptsReturn = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.MinHeight = 120;
            box.MaxHeight = 240;
            box.VerticalContentAlignment = VerticalAlignment.Top;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            System.Windows.Automation.AutomationProperties.SetName(box, "Priority rules");
            box.Text = string.Join(Environment.NewLine, settings.SortRules);
            w.Loaded += delegate { box.Focus(); box.CaretIndex = box.Text.Length; };

            // Live preview of the order the rules give, and rules that match no account.
            var preview = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
            preview.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var panel = (Panel)box.Parent;
            panel.Children.Insert(panel.Children.IndexOf(box) + 1, preview);
            var all = items.ToList();
            TextChangedEventHandler update = delegate
            {
                var rules = ListSort.Parse(box.Text);
                var order = ListSort.Apply(all, rules, a => a.Name, a => a.DisplayName).Select(a => a.Name).ToList();
                var none = rules.Where(r => r != "*" && !all.Any(a => ListSort.Matches(r, a.Name, a.DisplayName))).ToList();
                preview.Text = (order.Count == 0 ? "No accounts yet." :
                               "Order: " + string.Join(", ", order.Take(8)) + (order.Count > 8 ? ", … (" + order.Count + " in all)" : "")) +
                               (none.Count > 0 ? "\nNo account matches: " + string.Join(", ", none) : "");
            };
            box.TextChanged += update;
            update(null, null);

            var ok = Ui.Find<Button>(w, "Primary");
            ok.Content = "Sort by these";
            bool saved = false;
            ok.Click += delegate { saved = true; w.Close(); };
            w.ShowDialog();
            if (!saved) return;

            settings.SortRules = ListSort.Parse(box.Text);
            if (settings.SortRules.Count == 0)
            {
                bool wasRules = settings.SortMode == ListSort.Rules;
                if (wasRules) settings.SortMode = null;
                Persist();
                if (wasRules) { Reload(); UpdateSortButton(); }
                Toast("Priority rules cleared");
                return;
            }
            settings.SortMode = ListSort.Rules;
            Persist();
            Reload();
            UpdateSortButton();
            Toast("Sorted by your priority rules");
        }

        // Drag starts only from the grip handle, so a plain click on a row still toggles selection.
        static bool IsGrip(object src)
        {
            var d = src as DependencyObject;
            while (d != null && !(d is ListBoxItem))
            {
                var fe = d as FrameworkElement;
                if (fe != null && "grip".Equals(fe.Tag)) return true;
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return false;
        }

        // Live in-app drag: the row follows the cursor and the list reorders as you move, using mouse capture
        // instead of OLE drag-and-drop (which is choppy). Order is saved once, on release. Esc cancels.
        void SetupDragDrop()
        {
            list.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (busy || !IsGrip(e.OriginalSource)) return;
                dragItem = ItemFrom(e.OriginalSource);
                if (dragItem == null) return;
                dragStart = e.GetPosition(list);
                dragStartIndex = items.IndexOf(dragItem);
                dragArmed = true;
                list.CaptureMouse();
                e.Handled = true;   // grabbing the handle doesn't toggle selection
            };
            list.PreviewMouseMove += (s, e) =>
            {
                if (!dragArmed) return;
                var p = e.GetPosition(list);
                if (!dragging)
                {
                    if (Math.Abs(p.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                    dragging = true;
                    dragItem.IsDragging = true;
                }
                e.Handled = true;

                // move the dragged row to whichever row is under the cursor
                var target = ItemFrom(list.InputHitTest(p));
                if (target != null && target != dragItem)
                {
                    int from = items.IndexOf(dragItem), to = items.IndexOf(target);
                    if (from >= 0 && to >= 0) items.Move(from, to);
                }

                // auto-scroll near the edges
                if (listScroll == null) listScroll = FindChild<ScrollViewer>(list);
                if (listScroll != null)
                {
                    if (p.Y < 18) listScroll.ScrollToVerticalOffset(listScroll.VerticalOffset - 6);
                    else if (p.Y > list.ActualHeight - 18) listScroll.ScrollToVerticalOffset(listScroll.VerticalOffset + 6);
                }
            };
            list.PreviewMouseLeftButtonUp += (s, e) => { if (dragArmed) { e.Handled = dragging; EndDrag(true); } };
            list.LostMouseCapture += delegate { if (dragArmed) EndDrag(true); };
            list.PreviewKeyDown += (s, e) =>
            {
                if (dragging && e.Key == Key.Escape)
                {
                    e.Handled = true;
                    int now = items.IndexOf(dragItem);
                    if (now >= 0 && now != dragStartIndex) items.Move(now, dragStartIndex);
                    EndDrag(false);
                }
            };
        }

        void EndDrag(bool save)
        {
            bool wasDragging = dragging;
            var item = dragItem;
            dragArmed = false; dragging = false; dragItem = null;
            if (item != null) item.IsDragging = false;
            if (list.IsMouseCaptured) list.ReleaseMouseCapture();
            if (wasDragging && save && item != null && items.IndexOf(item) != dragStartIndex) SaveOrder();
        }
        // Credential files (or a folder of them) dropped from Explorer are added to the accounts folder,
        // stored encrypted or plain like everything else. Handled on the window's Preview events so the
        // search box doesn't refuse the drop.
        void SetupFileDrop()
        {
            win.AllowDrop = true;
            DragEventHandler over = (s, e) =>
            {
                e.Effects = !busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            win.PreviewDragEnter += over;
            win.PreviewDragOver += over;
            win.PreviewDrop += (s, e) =>
            {
                e.Handled = true;
                if (busy || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths == null || paths.Length == 0) return;
                win.Activate();
                // let Explorer finish the drag before any dialog shows
                win.Dispatcher.BeginInvoke(new Action(() => ImportFiles(paths)), DispatcherPriority.Background);
            };
        }

        // Replaces a saved login, keeping the old one for Restore previous login (for Paths.PrevKeepDays).
        void Replace(string path, byte[] plain)
        {
            Directory.CreateDirectory(Paths.PrevDir);
            var prev = Paths.PrevOf(path);
            Files.CopyAtomic(path, prev);
            File.SetLastWriteTime(prev, File.GetLastWriteTime(path));   // its own saved date, shown when restoring
            File.SetCreationTime(prev, DateTime.Now);                   // when it was replaced: the expiry clock
            Vault.Store(path, plain, Encrypt);
        }

        async void ImportFiles(IEnumerable<string> dropped)
        {
            var pending = new Dictionary<string, Tuple<string, byte[], DateTime>>(StringComparer.OrdinalIgnoreCase);   // saved path -> (name, login, dropped file's time)
            var files = new List<string>();
            foreach (var p in dropped)
            {
                try
                {
                    if (Directory.Exists(p)) files.AddRange(Directory.GetFiles(p, "*" + Paths.Ext));
                    else if (File.Exists(p)) files.Add(p);
                }
                catch { }
            }
            var added = new List<string>();
            var updated = new List<string>();
            var problems = new List<string>();
            int same = 0, older = 0;
            var batch = new Dictionary<string, string>();   // character id -> file added in this drop
            // Newest first: a newly added account's file is dated now, so later (older) copies of it are skipped.
            Func<string, DateTime> stamp = f => { try { return File.GetLastWriteTime(f); } catch { return DateTime.MinValue; } };
            foreach (var f in files.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(stamp))
            {
                var label = Path.GetFileName(f);
                try
                {
                    if (new FileInfo(f).Length > 64 * 1024) { problems.Add(label + ": too large to be a credentials file"); continue; }
                    string why;
                    if (!Cred.IsValid(f, out why)) { problems.Add(label + ": " + why); continue; }
                    var c = Cred.Load(f);
                    var plain = Vault.Read(f);
                    var droppedAt = File.GetLastWriteTime(f);

                    var saved = items.Where(x => x.CharacterId == c.CharacterId).Select(x => new { x.Name, x.Path }).ToList();
                    string inBatch;
                    if (batch.TryGetValue(c.CharacterId, out inBatch)) saved.Add(new { Name = Path.GetFileNameWithoutExtension(inBatch).Substring(Paths.Prefix.Length), Path = inBatch });
                    if (saved.Count > 0)
                    {
                        foreach (var a in saved)
                        {
                            if (string.Equals(Path.GetFullPath(a.Path), Path.GetFullPath(f), StringComparison.OrdinalIgnoreCase)) { same++; continue; }
                            byte[] cur;
                            try { cur = Vault.Read(a.Path); } catch { cur = null; }
                            if (cur != null && cur.SequenceEqual(plain)) { same++; continue; }
                            // an older file doesn't replace a newer saved login
                            if (cur != null && droppedAt < File.GetLastWriteTime(a.Path)) { older++; continue; }
                            if (batch.ContainsValue(a.Path)) { Vault.Store(a.Path, plain, Encrypt); continue; }   // added earlier in this same drop
                            // Saved accounts are only replaced after asking (below); the newest dropped file wins.
                            Tuple<string, byte[], DateTime> prior;
                            if (!pending.TryGetValue(a.Path, out prior) || droppedAt > prior.Item3)
                                pending[a.Path] = Tuple.Create(a.Name, plain, droppedAt);
                        }
                        continue;
                    }

                    // Name: "credentials-NAME.properties" -> NAME; "credentials.properties" -> the character's name; else the file name.
                    var fn = Path.GetFileNameWithoutExtension(f);
                    var name = fn.StartsWith(Paths.Prefix, StringComparison.OrdinalIgnoreCase) ? fn.Substring(Paths.Prefix.Length)
                             : fn.Equals("credentials", StringComparison.OrdinalIgnoreCase) ? c.DisplayName : fn;
                    name = Clean(name);
                    if (name.Length == 0) name = Clean(c.DisplayName);
                    if (name.Length == 0) name = "Account";
                    var dest = Path.Combine(Paths.Store, Paths.Prefix + name + Paths.Ext);
                    for (int n = 2; File.Exists(dest); n++)
                        dest = Path.Combine(Paths.Store, Paths.Prefix + name + " (" + n + ")" + Paths.Ext);
                    Directory.CreateDirectory(Paths.Store);
                    Vault.Store(dest, plain, Encrypt);
                    batch[c.CharacterId] = dest;
                    added.Add(Path.GetFileNameWithoutExtension(dest).Substring(Paths.Prefix.Length));
                }
                catch (Exception ex) { problems.Add(label + ": " + ex.Message); }
            }

            int declined = 0;
            if (pending.Count > 0)
            {
                var names = pending.Values.Select(v => v.Item1).ToList();
                var targets = items.Where(x => pending.ContainsKey(x.Path)).ToList();
                bool ok = Dialogs.Confirm(win,
                    names.Count == 1 ? "Replace the saved login for " + names[0] + "?" : "Replace " + names.Count + " saved logins?",
                    (names.Count == 1 ? "" : string.Join(", ", names) + "\n\n") +
                    "The dropped file" + (names.Count == 1 ? " is" : "s are") + " newer than what's saved. " +
                    "The current login is kept: right-click > Restore previous login to undo.",
                    "Replace", false) && await Authorize(targets, "Replace the login of");
                foreach (var kv in pending)
                {
                    if (!ok) { declined++; continue; }
                    try { Replace(kv.Key, kv.Value.Item2); updated.Add(kv.Value.Item1); }
                    catch (Exception ex) { problems.Add(kv.Value.Item1 + ": " + ex.Message); }
                }
            }
            if (added.Count + updated.Count > 0) Reload();

            var parts = new List<string>();
            if (added.Count > 0) parts.Add("Added " + string.Join(", ", added));
            if (updated.Count > 0) parts.Add("Updated " + string.Join(", ", updated) + " (old login kept: right-click > Restore previous login)");
            if (same > 0) parts.Add(same + " already saved");
            if (older > 0) parts.Add(older + " skipped (older than the saved login)");
            if (declined > 0) parts.Add(declined + " not replaced");
            if (parts.Count > 0) Toast(string.Join("  ·  ", parts), false, added.Count + updated.Count > 0);
            else if (files.Count == 0) Toast("Nothing to add: drop credentials .properties files", true);
            if (problems.Count > 0)
                Dialogs.Info(win, problems.Count == 1 ? "A file wasn't added" : problems.Count + " files weren't added",
                    string.Join("\n", problems.Take(12)) + (problems.Count > 12 ? "\n…and " + (problems.Count - 12) + " more" : ""));
        }

        static T FindChild<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var c = VisualTreeHelper.GetChild(parent, i);
                var t = c as T ?? FindChild<T>(c);
                if (t != null) return t;
            }
            return null;
        }

        // ---------------- extra security

        // Asks for Windows Hello (or the fallback passphrase) when any of these accounts is set to Require authentication.
        async Task<bool> Authorize(IEnumerable<AccountVM> accts, string action)
        {
            var locked = accts.Where(a => a.IsSecure).ToList();
            if (locked.Count == 0) return true;
            var what = action + " " + (locked.Count == 1 ? locked[0].Name : locked.Count + " extra-secure accounts");
            var hello = await Hello.Verify(new WindowInteropHelper(win).Handle, AppInfo.Name + ": " + what);
            if (hello == true) return true;
            if (hello == false) { Toast("Verification cancelled", true); return false; }

            // Windows Hello unavailable: fall back to the app passphrase. It can only be created when Require authentication is
            // turned on (EnsureUnlockMethod); offering to create one here would let anyone at the PC pick their own.
            if (string.IsNullOrEmpty(settings.PassHash))
            {
                Dialogs.Info(win, "Can't verify right now",
                    "Windows Hello isn't available (it often isn't over Remote Desktop), and no backup passphrase was set. " +
                    "Try again once Windows Hello is working.");
                return false;
            }
            var ok = Dialogs.Secret(win, "Enter your passphrase", what + " needs verification.", "Unlock", false, p =>
            {
                // After 5 wrong tries, each further try waits longer (30 s, doubling, up to 15 min).
                var wait = passLockedUntil - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) return "Too many wrong tries. Try again in " + Math.Ceiling(wait.TotalSeconds) + " s.";
                if (Passphrase.Check(settings, p)) { passFails = 0; return null; }
                if (++passFails >= 5)
                    passLockedUntil = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Min(900, 30 << Math.Min(5, passFails - 5)));
                return "Wrong passphrase.";
            }) != null;
            if (!ok) Toast("Verification cancelled", true);
            return ok;
        }

        int passFails;
        DateTime passLockedUntil;

        bool CreatePassphrase()
        {
            var p = Dialogs.Secret(win, "Create a passphrase",
                "Windows Hello isn't available, so accounts that require authentication will ask for this passphrase instead. " +
                "Use at least 12 characters; a few unrelated words work well.",
                "Set passphrase", true, s => s.Length < 12 ? "Use at least 12 characters." : null);
            if (p == null) return false;
            Passphrase.Set(settings, p);
            return Persist();
        }

        // Called when the user switches an account to Require authentication: make sure an unlock method exists.
        async Task<bool> EnsureUnlockMethod()
        {
            if (await Hello.IsAvailable()) return true;
            return !string.IsNullOrEmpty(settings.PassHash) || CreatePassphrase();
        }

        // ---------------- account actions

        bool SaveCurrent()
        {
            // Read once: the launcher could write another character while the name dialog is open, and the login
            // saved must be the one the dialog named.
            string why = null;
            byte[] bytes = null;
            try { if (File.Exists(Paths.Active)) bytes = File.ReadAllBytes(Paths.Active); } catch (Exception ex) { why = ex.Message; }
            if (bytes == null && why == null) why = "file not found";
            if (bytes == null || !Cred.IsValidPlain(bytes, out why))
            {
                Dialogs.Info(win, "Nothing to save", "credentials.properties can't be saved: " + why + ".\n\nTurn on Capture mode and launch a character from the Jagex Launcher first.");
                return false;
            }
            var active = Cred.Load(Paths.Active, bytes);
            var existing = items.FirstOrDefault(s => s.CharacterId == active.CharacterId);
            var name = Dialogs.Prompt(win, existing != null ? "Update saved account" : "Save current account",
                "Saving the active credentials for " + (active.DisplayName.Length > 0 ? active.DisplayName : "this character") + ".",
                existing != null ? existing.Name : active.DisplayName, "Save");
            if (name == null) return false;
            name = Clean(name);
            if (name.Length == 0) { Toast("Name can't be empty", true); return false; }

            var dest = Path.Combine(Paths.Store, Paths.Prefix + name + Paths.Ext);
            bool sameFile = existing != null && string.Equals(existing.Path, dest, StringComparison.OrdinalIgnoreCase);
            if (File.Exists(dest) && !sameFile &&
                !Dialogs.Confirm(win, "Replace \"" + name + "\"?", "An account with this name already exists. Its saved credentials will be replaced.", "Replace", true))
                return false;

            try
            {
                Directory.CreateDirectory(Paths.Store);
                // Saving an account under a new name: move it first, so its previous login comes along.
                if (existing != null && !sameFile && !File.Exists(dest) && File.Exists(existing.Path)) MoveAccountFile(existing.Path, dest);
                if (File.Exists(dest))
                {
                    byte[] cur;
                    try { cur = Vault.Read(dest); } catch { cur = null; }
                    if (cur == null || !cur.SequenceEqual(bytes)) Replace(dest, bytes);   // the replaced login is kept as the previous one
                }
                else Vault.Store(dest, bytes, Encrypt);
                if (existing != null && !sameFile && File.Exists(existing.Path)) DeleteAccountFile(existing.Path);
            }
            catch (Exception ex) { Toast("Couldn't save " + name + ": " + ex.Message, true); Reload(); return false; }
            Reload();
            Toast("Saved " + name);
            return true;
        }

        async void ShowInFolder(AccountVM a)
        {
            if (!await Authorize(new[] { a }, "Show")) return;
            Process.Start("explorer.exe", "/select,\"" + a.Path + "\"");
        }

        async void Rename(AccountVM a)
        {
            if (!await Authorize(new[] { a }, "Rename")) return;
            var name = Dialogs.Prompt(win, "Rename account", null, a.Name, "Rename");
            if (name == null) return;
            name = Clean(name);
            if (name.Length == 0 || name == a.Name) return;
            var dest = Path.Combine(Paths.Store, Paths.Prefix + name + Paths.Ext);
            if (File.Exists(dest)) { Toast("\"" + name + "\" already exists", true); return; }
            MoveAccountFile(a.Path, dest);
            Reload();
        }

        async void Delete(AccountVM a)
        {
            if (!await Authorize(new[] { a }, "Delete")) return;
            if (!Dialogs.Confirm(win, "Delete \"" + a.Name + "\"?",
                "This removes the saved copy from this PC. It does not end the session; use End sessions on your Jagex account page for that.",
                "Delete", true)) return;
            DeleteAccountFile(a.Path);
            if (!items.Any(x => x != a && x.Key == a.Key)) { settings.Secure.Remove(a.Key); Persist(); }
            Reload();
            Toast("Deleted " + a.Name);
        }

        // An account's previous login (.prev) moves and is deleted together with it, so none is left orphaned.
        static void MoveAccountFile(string from, string to)
        {
            File.Move(from, to);
            string prev = Paths.PrevOf(from), prevTo = Paths.PrevOf(to);
            if (File.Exists(prev) && !string.Equals(prev, prevTo, StringComparison.Ordinal))
            {
                if (File.Exists(prevTo) && !string.Equals(prev, prevTo, StringComparison.OrdinalIgnoreCase)) File.Delete(prevTo);
                File.Move(prev, prevTo);
            }
        }

        static void DeleteAccountFile(string path)
        {
            File.Delete(path);
            if (File.Exists(Paths.PrevOf(path))) File.Delete(Paths.PrevOf(path));
            if (File.Exists(Paths.PrevOf(path) + ".swap")) File.Delete(Paths.PrevOf(path) + ".swap");
        }

        // Swaps an account's login with the one Capture replaced.
        async void RestorePrevious(AccountVM a)
        {
            Paths.PrunePrevFiles();   // the app may have been open for longer than a previous login is kept
            var prev = Paths.PrevOf(a.Path);
            if (!File.Exists(prev)) { Dialogs.Info(win, "No previous login", "There's no earlier login kept for " + a.Name + ". One is kept each time Capture replaces it."); return; }
            if (!await Authorize(new[] { a }, "Restore")) return;
            if (!Dialogs.Confirm(win, "Restore previous login for \"" + a.Name + "\"?",
                "Swaps in the login it had before Capture last replaced it (saved " + Fmt.Ago(File.GetLastWriteTime(prev)) + "). " +
                "The current one is kept for " + Paths.PrevKeepDays + " days, so you can swap back the same way.", "Restore", false)) return;
            try
            {
                var cur = File.ReadAllBytes(a.Path);
                var old = File.ReadAllBytes(prev);
                DateTime curTime = File.GetLastWriteTime(a.Path), oldTime = File.GetLastWriteTime(prev);
                // Two files change, so the current login is put aside first: if the second write fails, the first is
                // undone, and if even that fails the current login is still in the .swap file next to the previous one.
                var spare = prev + ".swap";
                Files.WriteAtomicBytes(spare, cur);
                try { Files.WriteAtomicBytes(a.Path, old); }
                catch { File.Delete(spare); throw; }   // nothing changed
                try { Files.WriteAtomicBytes(prev, cur); }
                catch (Exception ex)
                {
                    try { Files.WriteAtomicBytes(a.Path, cur); File.SetLastWriteTime(a.Path, curTime); File.Delete(spare); }
                    catch { throw new Exception(ex.Message + ". The current login was kept in " + spare); }
                    throw;
                }
                File.Delete(spare);
                File.SetLastWriteTime(a.Path, oldTime);   // dates travel with the logins
                File.SetLastWriteTime(prev, curTime);
                File.SetCreationTime(prev, DateTime.Now);   // swapped out just now: its 14 days start again
                Reload();
                Toast("Restored the previous login for " + a.Name);
            }
            catch (Exception ex) { Toast("Couldn't restore: " + ex.Message, true); }
        }

        // The saved account and the login this app last wrote into credentials.properties for it.
        string stagedPath;
        byte[] stagedLogin;

        void Stage(AccountVM a)
        {
            var plain = Vault.Read(a.Path);
            Files.WriteAtomicBytes(Paths.Active, plain);   // decrypt into the plain file RuneLite reads
            stagedPath = a.Path;
            stagedLogin = plain;
        }

        // Brings a changed credentials.properties back into its saved account, but never lets an older login win:
        // - the client this app started refreshed the login it was given (the saved copy is still what was staged):
        //   copied back as is;
        // - a login written by someone else (e.g. the Jagex Launcher) that's newer than the saved copy: replaces it,
        //   keeping the saved one as the previous login;
        // - anything else, e.g. an older session left behind after a newer one was imported: left alone.
        void SyncActiveBack()
        {
            var active = Cred.TryActive();
            if (active == null) return;
            var activeBytes = File.ReadAllBytes(Paths.Active);
            if (stagedLogin != null && activeBytes.SequenceEqual(stagedLogin)) return;   // unchanged since this app wrote it
            var activeTime = File.GetLastWriteTime(Paths.Active);
            foreach (var a in items.Where(x => x.CharacterId == active.CharacterId).ToList())
            {
                byte[] saved;
                try { saved = Vault.Read(a.Path); } catch { continue; }
                if (saved.SequenceEqual(activeBytes)) continue;
                bool ours = stagedLogin != null && string.Equals(stagedPath, a.Path, StringComparison.OrdinalIgnoreCase) && saved.SequenceEqual(stagedLogin);
                if (ours) { Vault.Store(a.Path, activeBytes, Encrypt); stagedLogin = activeBytes; }
                else if (activeTime > File.GetLastWriteTime(a.Path)) Replace(a.Path, activeBytes);
            }
        }

        // While Capture is on, a login written by the Jagex Launcher for a character that's already saved
        // replaces the saved copy, so a changed password or ended session is fixed just by playing once.
        // Our own launches are skipped (busy): they write the saved copy itself, so nothing would differ anyway.
        // Each new login is announced once: in the status line, plus a Windows notification when the app is in the background.
        void UpdateFromCapture()
        {
            var stamp = ActiveStamp();
            if (stamp == lastActive) return;   // credentials.properties unchanged (e.g. only the accounts folder changed)
            lastActive = stamp;
            if (busy || stamp == null || capture.IsChecked != true) return;
            try
            {
                var active = Cred.TryActive();
                if (active == null) return;
                var activeBytes = File.ReadAllBytes(Paths.Active);
                var name = active.DisplayName.Length > 0 ? active.DisplayName : "unnamed character";
                var matches = items.Where(x => x.CharacterId == active.CharacterId).ToList();
                if (matches.Count == 0)
                {
                    Captured("Captured " + name, "Click Save current to keep it.");
                    return;
                }
                var updated = new List<string>();
                foreach (var a in matches)
                {
                    byte[] saved;
                    try { saved = Vault.Read(a.Path); } catch { continue; }
                    if (saved.SequenceEqual(activeBytes)) continue;
                    Replace(a.Path, activeBytes);   // keeps the old login in case the new one is bad
                    updated.Add(a.Name);
                }
                if (updated.Count > 0)
                    Captured("Recaptured " + string.Join(", ", updated), "Old login kept: right-click > Restore previous login.");
            }
            catch (Exception ex) { Toast("Couldn't update the saved account: " + ex.Message, true); }
        }

        static string ActiveStamp()
        {
            try
            {
                if (!File.Exists(Paths.Active)) return null;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                    return Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(Paths.Active)));
            }
            catch { return null; }
        }

        void Captured(string title, string body)
        {
            Toast(title + "  ·  " + body, false, true);
            Balloon(title, body);
        }

        // A Windows notification, only when the app is in the background (the status line covers the foreground).
        void Balloon(string title, string body)
        {
            if (win.IsActive) return;
            try
            {
                if (tray == null)
                {
                    tray = new System.Windows.Forms.NotifyIcon { Text = AppInfo.Name };
                    using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
                        tray.Icon = new System.Drawing.Icon(s);
                    EventHandler show = delegate
                    {
                        if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
                        win.Activate();
                    };
                    tray.BalloonTipClicked += show;
                    tray.Click += show;
                }
                tray.Visible = true;
                tray.ShowBalloonTip(8000, title, body, System.Windows.Forms.ToolTipIcon.None);
                // Hide the tray icon again afterwards; the notification stays in the notification centre.
                var hide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
                hide.Tick += delegate { hide.Stop(); if (tray != null) tray.Visible = false; };
                hide.Start();
            }
            catch { }
        }

        // ---------------- window size and position

        void RestorePlacement()
        {
            var pl = settings.Placement;
            if (pl == null || pl.Width < 100 || (pl.Sized && pl.Height < 100)) return;
            // Only if the title bar would be on a screen (a monitor may have been unplugged since).
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                                  SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (!screen.Contains(new Point(pl.Left + 60, pl.Top + 15)) || !screen.Contains(new Point(pl.Left + pl.Width - 60, pl.Top + 15))) return;
            win.WindowStartupLocation = WindowStartupLocation.Manual;
            win.Left = pl.Left;
            win.Top = pl.Top;
            win.Width = Math.Max(win.MinWidth, pl.Width);
            if (pl.Sized)
            {
                win.SizeToContent = SizeToContent.Manual;
                win.Height = Math.Min(pl.Height, screen.Height);
            }
            if (pl.Maximized) win.WindowState = WindowState.Maximized;
        }

        void SavePlacement()
        {
            try
            {
                var b = win.WindowState == WindowState.Normal ? new Rect(win.Left, win.Top, win.ActualWidth, win.ActualHeight) : win.RestoreBounds;
                if (b.IsEmpty || b.Width < 100 || double.IsNaN(b.Left)) return;
                settings.Placement = new WindowPlace
                {
                    Left = Math.Round(b.Left), Top = Math.Round(b.Top), Width = Math.Round(b.Width), Height = Math.Round(b.Height),
                    Sized = win.SizeToContent == SizeToContent.Manual || win.WindowState == WindowState.Maximized,
                    Maximized = win.WindowState == WindowState.Maximized,
                };
                settings.Save();   // closing: nowhere to show an error, and nothing is lost but the size
            }
            catch { }
        }

        // ---------------- login check
        // A client opens (window titled "RuneLite - <character>") whether or not the saved session still works;
        // Jagex only checks it when Play Now is pressed. A rejected session makes RuneLite log
        // "Login authentication error. Response code: 401 Unauthorized" to ~/.runelite/logs/client.log. Every
        // client writes to that one file and the line doesn't say which client wrote it, but Play Now is
        // clicked in the client that's in front, so a 401 is put down to the RuneLite window last in the foreground.

        const string TitlePrefix = "RuneLite - ";
        long logPos = -1;
        DispatcherTimer loginTimer;
        IntPtr fgHook;
        Win32.WinEventProc fgProc;   // kept referenced: native code calls it
        // RuneLite windows as they came to the front: when, and the character in the title.
        readonly List<KeyValuePair<DateTime, string>> fgHistory = new List<KeyValuePair<DateTime, string>>();

        void StartLoginWatch()
        {
            // only lines written from now on
            try { logPos = File.Exists(Paths.ClientLog) ? new FileInfo(Paths.ClientLog).Length : 0; } catch { logPos = 0; }
            try
            {
                fgProc = delegate(IntPtr hook, uint ev, IntPtr hwnd, int o, int c, uint th, uint time) { NoteForeground(hwnd); };
                fgHook = Win32.HookForeground(fgProc);
            }
            catch { }
            NoteForeground(Win32.GetForegroundWindow());
            loginTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            loginTimer.Tick += delegate { CheckLogins(); };
            loginTimer.Start();
            win.Closed += delegate { loginTimer.Stop(); if (fgHook != IntPtr.Zero) Win32.UnhookWinEvent(fgHook); };
        }

        void NoteForeground(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            string title;
            try { title = Win32.TitleOf(hwnd); } catch { return; }
            if (!title.StartsWith(TitlePrefix)) return;
            var name = title.Substring(TitlePrefix.Length).Trim();
            if (fgHistory.Count > 0 && fgHistory[fgHistory.Count - 1].Value == name) return;   // still the same client
            fgHistory.Add(new KeyValuePair<DateTime, string>(DateTime.Now, name));
            if (fgHistory.Count > 200) fgHistory.RemoveAt(0);
        }

        void CheckLogins()
        {
            // Also polled: a client's title gets the character name a moment after its window first comes to the front.
            NoteForeground(Win32.GetForegroundWindow());
            foreach (var line in NewLogLines())
            {
                if (!line.Contains("Login authentication error") && !line.Contains("401 Unauthorized")) continue;
                DateTime at;
                if (line.Length < 19 || !DateTime.TryParseExact(line.Substring(0, 19), "yyyy-MM-dd HH:mm:ss",
                        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out at))
                    at = DateTime.Now;
                // The client in front when it happened (log times are whole seconds, so up to the end of that second).
                var limit = at.AddSeconds(1);
                string who = null;
                for (int i = fgHistory.Count - 1; i >= 0; i--)
                    if (fgHistory[i].Key <= limit) { who = fgHistory[i].Value; break; }
                if (who == null) { Toast("A RuneLite client's login was rejected (401), but I couldn't tell which one", true); continue; }
                LoginRejected(who);
            }
        }
        // Complete lines appended to client.log since the last read.
        List<string> NewLogLines()
        {
            var lines = new List<string>();
            try
            {
                if (!File.Exists(Paths.ClientLog)) return lines;
                using (var fs = new FileStream(Paths.ClientLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length < logPos) logPos = 0;   // rolled over to a new file
                    if (fs.Length == logPos) return lines;
                    fs.Seek(logPos, SeekOrigin.Begin);
                    var buf = new byte[Math.Min(fs.Length - logPos, 8 * 1024 * 1024)];
                    int n = 0, r;
                    while (n < buf.Length && (r = fs.Read(buf, n, buf.Length - n)) > 0) n += r;
                    int end = Array.LastIndexOf(buf, (byte)'\n', n - 1);
                    if (end < 0) return lines;   // no complete line yet
                    logPos += end + 1;
                    lines.AddRange(Encoding.UTF8.GetString(buf, 0, end).Split('\n'));
                }
            }
            catch { }
            return lines;
        }

        // The list may have been reloaded since the launch (new row objects), so these go through
        // settings and ApplyRejected rather than the row object the launch started with.
        // Marks the saved account(s) for this character. Goes through settings + ApplyRejected (not a row object)
        // because the list may have been reloaded since the client was launched.
        void LoginRejected(string character)
        {
            var hits = items.Where(x => string.Equals(x.DisplayName, character, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0)
            {
                Toast(character + ": login rejected by Jagex (401). It isn't a saved account here.", true);
                return;
            }
            foreach (var a in hits) settings.Rejected[a.Key] = DateTime.Now.Ticks;
            Persist();
            ApplyRejected();
            RefreshRunning();
            var names = string.Join(", ", hits.Select(x => x.Name));
            const string fix = "Turn on Capture and play it once from the Jagex Launcher to replace it.";
            Toast(names + ": Jagex rejected the saved login (401). " + fix, true);
            Balloon(names + ": login rejected", "The saved session has ended. " + fix);
        }

        // Shows the "Login rejected" badge from settings, unless the saved login has been replaced since.
        void ApplyRejected()
        {
            bool changed = false;
            foreach (var a in items)
            {
                long t;
                if (settings.Rejected.TryGetValue(a.Key, out t) && a.Modified <= new DateTime(t)) a.RejectedAt = new DateTime(t);
                else
                {
                    a.RejectedAt = DateTime.MinValue;
                    if (settings.Rejected.Remove(a.Key)) changed = true;   // recaptured since
                }
            }
            if (changed && !settings.Damaged) Persist();
        }

        // ---------------- launching

        // The accounts of the launch in progress. The launch loops read its Count each pass, so accounts
        // added while it runs (double-click, Enter, context menu) are launched after the ones already in it.
        List<AccountVM> batch;

        // Rows are rebuilt on every reload, so accounts are matched by their saved file, not by row.
        static bool SameAccount(AccountVM x, AccountVM y) { return string.Equals(x.Path, y.Path, StringComparison.OrdinalIgnoreCase); }
        bool InBatch(AccountVM a) { return batch != null && batch.Any(b => SameAccount(b, a)); }

        async void Queue(List<AccountVM> accts)
        {
            var ok = new List<AccountVM>();
            foreach (var a in accts)
            {
                string why;
                if (InBatch(a)) { Toast(a.Name + " is already in this launch"); continue; }
                if (ok.Any(o => SameAccount(o, a))) continue;
                if (!Cred.IsValid(a.Path, out why)) { Toast("Can't launch " + a.Name + ": " + why, true); continue; }
                ok.Add(a);
            }
            if (ok.Count == 0 || !await Authorize(ok, "Launch")) return;
            if (batch == null)
            {
                // The launch finished while the passphrase was asked for: start these as a new one,
                // as long as they're still accounts of the game being shown (as the rows shown now).
                var now = ok.Select(o => items.FirstOrDefault(i => SameAccount(i, o))).ToList();
                if (now.All(x => x != null)) Launch(now);
                return;
            }
            ok.RemoveAll(InBatch);
            if (ok.Count == 0) return;
            batch.AddRange(ok);
            Toast(ok.Count > 1 ? "Queued " + ok.Count + " accounts (" + batch.Count + " in this launch)"
                               : "Queued " + ok[0].Name + " (" + batch.Count + " in this launch)");
        }

        async void Launch(List<AccountVM> accts)
        {
            if (accts.Count == 0) return;
            if (busy) { Queue(accts); return; }
            if (!settings.IsRs3 && !File.Exists(Paths.LauncherExe)) { Dialogs.Info(win, "RuneLite not found", "Expected it at " + Paths.LauncherExe); return; }
            foreach (var a in accts)
            {
                string why;
                if (!Cred.IsValid(a.Path, out why)) { Dialogs.Info(win, "Can't launch " + a.Name, "The saved file can't be used: " + why + "."); return; }
            }
            if (!await Authorize(accts, "Launch")) return;
            if (busy) { Queue(accts); return; }   // another launch started while the passphrase was asked for
            accts = new List<AccountVM>(accts);   // the batch grows as accounts are queued
            if (settings.IsRs3) { await LaunchRs3(accts); return; }   // no credentials.properties involved

            var active = Cred.TryActive();
            if (active != null && !items.Any(i => i.CharacterId == active.CharacterId))
            {
                string _;
                int r = Dialogs.Show(win, "Save the current credentials first?",
                    "credentials.properties holds " + (active.DisplayName.Length > 0 ? active.DisplayName : "a character") +
                    ", which isn't saved as an account. Switching will overwrite it.",
                    "Save first", "Switch anyway", false, null, out _);
                if (r == 0) return;
                if (r == 1 && !SaveCurrent()) return;
            }

            // The launcher in use doesn't forward command-line arguments, but it does read "scale" and
            // "clientArguments" from RuneLite's settings.json at startup. Each launch writes its options there;
            // the user's own values are remembered and restored after the batch. Without a reliable copy of them
            // nothing is launched, since they couldn't be put back.
            object origScale = null;
            bool hadScale;
            List<string> origArgs;
            try
            {
                var ls = ReadLauncherSettings();
                hadScale = ls.TryGetValue("scale", out origScale);
                origArgs = ClientArgs(ls);
            }
            catch (Exception ex) { Toast("Couldn't read RuneLite's launcher settings, so nothing was launched: " + ex.Message, true); return; }

            busy = true;
            batch = accts;
            if (cts != null) cts.Dispose();
            cts = new CancellationTokenSource();
            var token = cts.Token;
            progressPanel.Visibility = Visibility.Visible;
            progress.Value = 0;
            UpdateLaunchButton();
            int launched = 0;
            bool staged = false;            // a login was written to credentials.properties
            bool settingsChanged = false;   // RuneLite's launcher settings were changed
            bool lastRead = true;   // has the most recently launched client read credentials.properties?
            try
            {
                // credentials.properties is only safe to swap once the previous client has read it.
                // A fixed delay races RuneLite's variable startup time, so instead each launch waits for its
                // client window to appear titled "RuneLite - <character>" (set from the credentials it read),
                // which also verifies the client got the right account.
                for (int i = 0; i < accts.Count; i++)
                {
                    var a = accts[i];
                    string of = accts.Count > 1 ? "  (" + (i + 1) + " of " + accts.Count + ")" : "";
                    progressText.Text = "Launching " + a.Name + of;
                    progressSub.Text = "Swapping credentials and starting RuneLite…";
                    progress.Value = (double)i / accts.Count;

                    var opts = settings.Effective(a.CharacterId);
                    var worldNote = ApplyWorld(opts);
                    SyncActiveBack();
                    staged = true;
                    Stage(a);
                    var before = new HashSet<IntPtr>(Win32.RuneLiteWindows().Keys);
                    settingsChanged = true;
                    var args = ApplyLauncherOptions(opts, origArgs);
                    StartRuneLite(a);
                    lastRead = false;
                    launched++;
                    RefreshActive();
                    Toast(a.Name + ": " + args + (worldNote != null ? "  ·  " + worldNote : ""));

                    var shown = await WaitForClientWindow(before, i, accts.Count, token);
                    if (shown != null) lastRead = true;
                    if (shown == null)
                        throw new Exception(a.Name + "'s RuneLite window didn't appear within " + ClientTimeoutSeconds + "s, so I stopped before swapping again");
                    if (a.DisplayName.Length > 0 && !string.Equals(shown, a.DisplayName, StringComparison.OrdinalIgnoreCase))
                        throw new Exception("Expected " + a.DisplayName + " but the client loaded " + shown + "; stopped");
                }
                progress.Value = 1;
                // The window proves the right character was loaded; whether Jagex accepts the saved session is
                // only known once Play Now is pressed (see CheckLogins).
                Toast(accts.Count > 1 ? "Launched " + launched + " accounts (right characters loaded)"
                                      : "Launched " + accts[0].Name + " (right character loaded)");
            }
            catch (OperationCanceledException) { Toast("Cancelled after " + launched + " of " + accts.Count); }
            catch (Exception ex) { Toast("Launch failed: " + ex.Message, true); }
            finally
            {
                busy = false;
                batch = null;
                progressPanel.Visibility = Visibility.Collapsed;
                UpdateLaunchButton();
                // Cleaned up whether or not a client started (e.g. the first start failed).
                // Only clear once the last client has read the file; otherwise it might still need it.
                if (settingsChanged) RestoreLauncherSettings(hadScale, origScale, origArgs);
                if (staged && settings.Wipe)
                {
                    if (lastRead) ClearActive();
                    else Toast("credentials.properties was left in place because the last client hadn't loaded yet", true);
                }
                CloseIfPending();
            }
        }

        // Closing the window during a launch cancels it first, so the cleanup above still runs.
        bool closeAfterLaunch;

        void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (busy)
            {
                e.Cancel = true;
                if (closeAfterLaunch) return;
                if (!Dialogs.Confirm(win, "Stop the launch and close?",
                    "A launch is in progress. It's cancelled first, so RuneLite's settings are put back and credentials.properties is cleared as usual.",
                    "Stop and close", false)) return;
                closeAfterLaunch = true;
                if (cts != null) cts.Cancel();
                progressSub.Text = "Stopping, then closing…";
                return;
            }
            SavePlacement();
        }

        void CloseIfPending()
        {
            if (closeAfterLaunch && !busy) win.Dispatcher.BeginInvoke(new Action(() => win.Close()));
        }

        // Saves any refreshed tokens back into the encrypted copy, then removes the plain-text file.
        void ClearActive()
        {
            try
            {
                SyncActiveBack();
                if (File.Exists(Paths.Active)) File.Delete(Paths.Active);
                RefreshActive();
            }
            catch (Exception ex) { Toast("Couldn't clear credentials.properties: " + ex.Message, true); }
        }

        const int ClientTimeoutSeconds = 120;

        // Returns the character name from the new client's title, or null on timeout.
        async Task<string> WaitForClientWindow(HashSet<IntPtr> before, int done, int total, CancellationToken token)
        {
            const string prefix = "RuneLite - ";
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < ClientTimeoutSeconds)
            {
                foreach (var kv in Win32.RuneLiteWindows())
                    if (!before.Contains(kv.Key) && kv.Value.StartsWith(prefix))
                        return kv.Value.Substring(prefix.Length).Trim();
                progressSub.Text = "Waiting for the client to load its account… " + (int)sw.Elapsed.TotalSeconds + "s";
                progress.Value = (done + Math.Min(0.95, sw.Elapsed.TotalSeconds / 20.0)) / total;
                await Task.Delay(500, token);
            }
            return null;
        }

        async Task Countdown(int seconds, string title, Func<int, string> sub, int done, int total, CancellationToken token)
        {
            progressText.Text = title;
            for (int s = seconds; s > 0; s--)
            {
                progressSub.Text = sub(s);
                progress.Value = (done + (double)(seconds - s) / seconds) / total;
                await Task.Delay(1000, token);
            }
        }

        // Writes the default world into the target profile. Returns a short note for the status line.
        string ApplyWorld(LaunchOptions o)
        {
            if (LaunchOptions.Blank(o.World)) return null;
            var profiles = ProfileInfo.Load();
            ProfileInfo p = LaunchOptions.Blank(o.Profile)
                ? profiles.FirstOrDefault(x => x.Active)
                : profiles.FirstOrDefault(x => string.Equals(x.Name, o.Profile.Trim(), StringComparison.OrdinalIgnoreCase) && x.File != null);
            if (p == null || p.File == null) return "world not set (profile not found)";
            var values = new Dictionary<string, string>
            {
                { "runelite.defaultworldplugin", "true" },
                { "defaultworld.defaultWorld", o.World.Trim() },
                { "defaultworld.useLastWorld", "false" },
            };
            Props.SetKeys(p.File, values);
            return "world " + o.World.Trim() + " → " + p.Name;
        }

        // Options are passed through RuneLite's settings.json (see ApplyLauncherOptions), not the command line:
        // the launcher in use doesn't forward arguments, and duplicates would break RuneLite's option parser.
        void StartRuneLite(AccountVM a)
        {
            bool handled = false;
            LocalStart(a, ref handled);
            if (handled) return;
            Process.Start(new ProcessStartInfo(Paths.LauncherExe) { UseShellExecute = false, WorkingDirectory = Paths.LauncherDir });
        }

        // Hooks for a local build's own additions. Without an implementation, the compiler removes these and their calls.
        partial void LocalInit();
        partial void LocalStart(AccountVM a, ref bool handled);         // start the client some other way
        partial void LocalUpdate(Updater.Release r, ref bool handled);  // handle an available update instead of installing it
        partial void LocalOptions(Window w, List<AccountVM> accounts, List<Action> onSave);   // extra per-account fields in the options dialog
        static string Quote(string a) { return a.IndexOf(' ') >= 0 ? "\"" + a + "\"" : a; }

        // ---------------- options dialogs

        void EditDefaults()
        {
            var o = settings.Defaults.Clone();
            string unused;
            if (!EditOptions("Launch defaults", "Used for every account unless the account overrides it.",
                             new List<LaunchOptions> { o }, null, null, true, null, out unused)) return;
            settings.Defaults = o;
            Persist();
            UpdateDefaultsText();
            foreach (var a in items) a.Summary = AccountSummary(a);
            Toast("Defaults saved");
        }

        async void EditAccount(AccountVM a)
        {
            if (!await Authorize(new[] { a }, "Edit")) return;
            var o = settings.For(a.CharacterId).Clone();
            var flag = new SecureFlag { Value = a.IsSecure };
            string newName;
            var title = a.DisplayName.Length > 0 ? a.DisplayName : a.Name;
            if (!EditOptions(title, "Account settings. Blank launch options use the defaults.",
                             new List<LaunchOptions> { o }, new List<AccountVM> { a }, a, false, flag, out newName)) return;
            StoreOptions(a, o);
            if (flag.Value != a.IsSecure)
            {
                if (flag.Value && !await EnsureUnlockMethod()) { Toast("Require authentication not turned on: no unlock method", true); flag.Value = false; }
                if (flag.Value && !Encrypt) { SetEncrypt(true); encryptBox.IsChecked = true; Toast("Encryption turned on: Require authentication needs it"); }
                if (flag.Value) { if (!settings.Secure.Contains(a.Key)) settings.Secure.Add(a.Key); }
                else settings.Secure.Remove(a.Key);
                foreach (var x in items.Where(x => x.Key == a.Key)) x.IsSecure = flag.Value;
            }
            Persist();

            if (newName != a.Name)
            {
                var dest = AccountPath(newName);           // clashes were checked in the dialog
                MoveAccountFile(a.Path, dest);
                a.Path = dest;                             // so Reload() keeps it selected
                Reload();
                Toast("Renamed to " + newName);
            }
            else
            {
                a.Summary = AccountSummary(a);
                Toast("Saved " + a.Name);
            }
        }

        // Mass edit: only fields the user changes are written; fields that differ start as "Keep".
        async void EditSelected()
        {
            var accts = selOrder.ToList();
            if (accts.Count < 2) { if (accts.Count == 1) EditAccount(accts[0]); return; }
            if (!await Authorize(accts, "Edit")) return;
            var targets = accts.Select(a => settings.For(a.CharacterId).Clone()).ToList();
            string unused;
            if (!EditOptions("Edit " + accts.Count + " accounts", string.Join(", ", accts.Select(a => a.Name)),
                             targets, accts, null, false, null, out unused)) return;
            for (int i = 0; i < accts.Count; i++)
            {
                StoreOptions(accts[i], targets[i]);
                accts[i].Summary = AccountSummary(accts[i]);
            }
            Persist();
            Toast("Saved options for " + accts.Count + " accounts");
        }

        void StoreOptions(AccountVM a, LaunchOptions o)
        {
            if (o.IsEmpty) settings.Accounts.Remove(a.CharacterId);
            else settings.Accounts[a.CharacterId] = o;
        }

        static string AccountPath(string name) { return Path.Combine(Paths.Store, Paths.Prefix + name + Paths.Ext); }

        void UpdateDefaultsText() { defaultsText.Text = Fmt.Summary(settings.Defaults, true); }

        static string Norm(string s) { return LaunchOptions.Blank(s) ? "" : s.Trim(); }

        // Edits one or more LaunchOptions in place.
        //   isDefaults        -> the global defaults (targets has one item)
        //   nameFor != null   -> a single account, with its Name field shown
        //   targets.Count > 1 -> mass edit; fields whose values differ start as "Keep" and are left alone unless changed
        bool EditOptions(string heading, string sub, List<LaunchOptions> targets, List<AccountVM> accounts, AccountVM nameFor, bool isDefaults, SecureFlag secureFlag, out string newName)
        {
            const string Keep = "\u0001keep";
            bool bulk = targets.Count > 1;
            Func<Func<LaunchOptions, string>, string> common = f =>
            {
                var vals = targets.Select(t => Norm(f(t))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return vals.Count == 1 ? vals[0] : null;   // null = mixed
            };
            string cProfile = common(t => t.Profile), cWorld = common(t => t.World),
                   cScale = common(t => t.Scale), cExtra = common(t => t.ExtraArgs);

            var w = Ui.Load("OptionsDialog.xaml");
            w.Owner = win;
            w.Title = win.Title;
            Ui.Find<TextBlock>(w, "Heading").Text = heading;
            Ui.Find<TextBlock>(w, "Sub").Text = bulk ? sub + "\nOnly the fields you change are applied. \"Keep\" leaves each account as it is." : sub;

            var d = settings.Defaults;

            // name (single account only)
            var nameBox = Ui.Find<TextBox>(w, "NameBox");
            string chosenName = nameFor != null ? nameFor.Name : null;
            var secureBox = Ui.Find<CheckBox>(w, "SecureBox");
            if (secureFlag != null) secureBox.IsChecked = secureFlag.Value;
            if (nameFor != null)
            {
                Ui.Find<FrameworkElement>(w, "NamePanel").Visibility = Visibility.Visible;
                nameBox.Text = nameFor.Name;
                w.Loaded += delegate { nameBox.Focus(); nameBox.SelectAll(); };
            }

            // profile
            var profile = Ui.Find<ComboBox>(w, "Profile");
            int keepIdx = -1;
            if (cProfile == null) { profile.Items.Add("Keep  (differs per account)"); keepIdx = 0; }
            int defIdx = profile.Items.Count;
            profile.Items.Add(isDefaults ? "Last used in RuneLite" : "Use default  (" + (LaunchOptions.Blank(d.Profile) ? "last used" : d.Profile) + ")");
            var names = ProfileInfo.Load().Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var t in targets)
                if (!LaunchOptions.Blank(t.Profile) && !names.Contains(t.Profile.Trim(), StringComparer.OrdinalIgnoreCase)) names.Add(t.Profile.Trim());
            foreach (var n in names) profile.Items.Add(n);
            if (cProfile == null) profile.SelectedIndex = keepIdx;
            else if (cProfile == "") profile.SelectedIndex = defIdx;
            else profile.SelectedIndex = defIdx + 1 + names.FindIndex(n => string.Equals(n, cProfile, StringComparison.OrdinalIgnoreCase));

            // world
            var world = Ui.Find<TextBox>(w, "World");
            var worldHint = Ui.Find<TextBlock>(w, "WorldHint");
            bool worldTouched = false;
            worldHint.Text = cWorld == null ? "Keep  (differs per account)"
                           : isDefaults ? "Don't change"
                           : "Default  (" + (LaunchOptions.Blank(d.World) ? "don't change" : d.World) + ")";
            world.Text = cWorld ?? "";
            TextChangedEventHandler wh = delegate { worldHint.Visibility = world.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; };
            world.TextChanged += wh; wh(null, null);
            world.TextChanged += delegate { worldTouched = true; };
            world.PreviewTextInput += (s, e) => { e.Handled = !e.Text.All(char.IsDigit); };

            // scale
            var row = Ui.Find<StackPanel>(w, "ScaleRow");
            var scaleValues = new List<string> { "", "1", "0.95", "0.9", "0.85", "0.8" };
            if (cScale == null) scaleValues.Insert(0, Keep);
            var segStyle = (Style)w.FindResource("Segment");
            var radios = new List<RadioButton>();
            foreach (var v in scaleValues)
            {
                var label = v == Keep ? "Keep" : v == "" ? (isDefaults ? "System" : "Default") : Fmt.Scale(v);
                var rb = new RadioButton { Content = label, GroupName = "scale", Style = segStyle, Tag = v };
                if (v == "" && !isDefaults) rb.ToolTip = "Default: " + (Fmt.Scale(d.Scale) ?? "System");
                if (v == Keep) rb.ToolTip = "Leave each account's scale as it is";
                rb.IsChecked = cScale == null ? v == Keep : v == cScale;
                radios.Add(rb);
                row.Children.Add(rb);
            }
            if (!radios.Any(r => r.IsChecked == true)) radios[0].IsChecked = true;
            var defaultScaleRadio = radios.First(r => (string)r.Tag == "");

            // extra args
            var extra = Ui.Find<TextBox>(w, "Extra");
            var extraHint = Ui.Find<TextBlock>(w, "ExtraHint");
            bool extraTouched = false;
            if (!isDefaults)
            {
                extraHint.Text = cExtra == null ? "Keep  (differs per account)" : "Added after the default arguments";
                if (!LaunchOptions.Blank(d.ExtraArgs)) Ui.Find<TextBlock>(w, "ExtraNote").Text = "Defaults: " + d.ExtraArgs;
            }
            extra.Text = cExtra ?? "";
            TextChangedEventHandler eh = delegate { extraHint.Visibility = extra.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; };
            extra.TextChanged += eh; eh(null, null);
            extra.TextChanged += delegate { extraTouched = true; };

            // Reset = set every field to its default (explicitly, even in mass edit).
            Ui.Find<Button>(w, "ResetBtn").Click += delegate
            {
                profile.SelectedIndex = defIdx;
                world.Text = ""; worldTouched = true;
                extra.Text = ""; extraTouched = true;
                defaultScaleRadio.IsChecked = true;
            };

            var err = Ui.Find<TextBlock>(w, "ErrorText");
            Action<string> fail = m => { err.Text = m; err.Visibility = Visibility.Visible; Ui.Announce(err); };
            var localSave = new List<Action>();
            if (accounts != null) LocalOptions(w, accounts, localSave);
            Ui.Find<Button>(w, "SaveBtn").Click += delegate
            {
                if (nameFor != null)
                {
                    var nn = Clean(nameBox.Text);
                    if (nn.Length == 0) { fail("Name can't be empty."); return; }
                    bool caseOnly = string.Equals(nn, nameFor.Name, StringComparison.OrdinalIgnoreCase);
                    if (nn != nameFor.Name && !caseOnly && File.Exists(AccountPath(nn)))
                    { fail("An account called \"" + nn + "\" already exists."); return; }
                    chosenName = nn;
                }
                var wt = world.Text.Trim();
                int wn;
                if (wt.Length > 0 && (!int.TryParse(wt, out wn) || wn < 1 || wn > 9999)) { fail("World must be a number, like 302."); return; }
                if (extra.Text.Contains(Paths.CaptureArg)) { fail("Use the Capture mode switch instead of " + Paths.CaptureArg + "."); return; }

                bool keepWorld = cWorld == null && !worldTouched;
                bool keepExtra = cExtra == null && !extraTouched;
                var scaleTag = (string)radios.First(r => r.IsChecked == true).Tag;
                foreach (var t in targets)
                {
                    if (profile.SelectedIndex != keepIdx)
                        t.Profile = profile.SelectedIndex <= defIdx ? null : (string)profile.SelectedItem;
                    if (!keepWorld) t.World = wt.Length > 0 ? wt : null;
                    if (scaleTag != Keep) t.Scale = scaleTag == "" ? null : scaleTag;
                    if (!keepExtra) t.ExtraArgs = extra.Text.Trim().Length > 0 ? extra.Text.Trim() : null;
                }
                if (secureFlag != null) secureFlag.Value = secureBox.IsChecked == true;
                foreach (var act in localSave) act();
                w.DialogResult = true;
            };
            bool ok = w.ShowDialog() == true;
            newName = chosenName;
            return ok;
        }

        // ---------------- capture mode (RuneLite launcher settings.json)

        void LoadCaptureMode()
        {
            loadingCapture = true;
            try
            {
                // Stays clickable even if settings.json is missing: a fresh RuneLite install doesn't have one yet.
                capture.IsChecked = ClientArgs(ReadLauncherSettings()).Contains(Paths.CaptureArg);
            }
            catch { capture.IsChecked = false; }
            finally { loadingCapture = false; }
        }

        void SetCaptureMode(bool on)
        {
            try
            {
                if (!File.Exists(Paths.LauncherExe)) throw new Exception("RuneLite wasn't found at " + Paths.LauncherExe);
                var s = ReadLauncherSettings();
                var args = ClientArgs(s).Where(a => a != Paths.CaptureArg).ToList();
                if (on) args.Add(Paths.CaptureArg);
                s["clientArguments"] = args;
                if (File.Exists(Paths.LauncherSettings)) File.Copy(Paths.LauncherSettings, Paths.LauncherSettings + ".bak", true);
                Files.WriteAtomic(Paths.LauncherSettings, new JavaScriptSerializer().Serialize(s));
                if (on) { settings.CaptureSince = DateTime.Now.Ticks; if (!settings.Damaged) Persist(); }
                Toast("Capture mode " + (on ? "on" : "off"));
                RefreshRunning();   // shows/hides the "captured since Capture on" count
                RefreshActive();    // plain-text warning mentions Capture
            }
            catch (Exception ex)
            {
                Toast("Couldn't change capture mode: " + ex.Message, true);
                LoadCaptureMode();
            }
        }

        // Writes this launch's scale, profile and extra arguments into RuneLite's launcher settings.
        // Returns a readable summary for the status line.
        string ApplyLauncherOptions(LaunchOptions o, List<string> baseArgs)
        {
            var s = ReadLauncherSettings();
            var shown = new List<string>();

            double d;
            if (!LaunchOptions.Blank(o.Scale) && double.TryParse(o.Scale.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d))
            { s["scale"] = d; shown.Add("scale " + Fmt.Scale(o.Scale)); }
            else s.Remove("scale");

            // the user's own client arguments (e.g. capture mode), minus anything we'd override
            var args = baseArgs.Where(a => !a.StartsWith("--profile", StringComparison.OrdinalIgnoreCase)).ToList();
            if (!LaunchOptions.Blank(o.Profile)) { args.Add("--profile=" + o.Profile.Trim()); shown.Add("profile " + o.Profile.Trim()); }
            foreach (var a in SplitArgs(o.ExtraArgs)) { args.Add(a); shown.Add(a); }
            s["clientArguments"] = args;

            Files.WriteAtomic(Paths.LauncherSettings, new JavaScriptSerializer().Serialize(s));
            return shown.Count > 0 ? string.Join(", ", shown) : "defaults";
        }

        void RestoreLauncherSettings(bool hadScale, object scale, List<string> args)
        {
            try
            {
                var s = ReadLauncherSettings();
                if (s == null) return;
                if (hadScale) s["scale"] = scale; else s.Remove("scale");
                if (args != null)
                {
                    // keep the capture flag in sync with the switch in case it was toggled mid-batch
                    var restored = args.Where(a => a != Paths.CaptureArg).ToList();
                    if (capture.IsChecked == true) restored.Add(Paths.CaptureArg);
                    s["clientArguments"] = restored;
                }
                Files.WriteAtomic(Paths.LauncherSettings, new JavaScriptSerializer().Serialize(s));
            }
            catch (Exception ex) { Toast("Couldn't restore RuneLite's launcher settings: " + ex.Message, true); }
        }

        // Splits "--a --b=\"x y\"" into arguments, honouring double quotes.
        static List<string> SplitArgs(string line)
        {
            var res = new List<string>();
            if (LaunchOptions.Blank(line)) return res;
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(line, "(?:[^\\s\"]+|\"[^\"]*\")+"))
                res.Add(m.Value.Replace("\"", ""));
            return res;
        }
        static Dictionary<string, object> ReadLauncherSettings()
        {
            // A missing or empty file just means RuneLite is on its defaults. Damaged files are common after a
            // crash: NUL bytes are stripped, null values dropped (the launcher can't copy a null argument list),
            // and anything still unreadable is kept as settings.json.broken before starting from defaults.
            var res = new Dictionary<string, object>();
            if (!File.Exists(Paths.LauncherSettings)) return res;
            var text = File.ReadAllText(Paths.LauncherSettings).Replace("\0", "").Trim();
            if (text.Length == 0) return res;
            try { res = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text) ?? res; }
            catch (Exception)
            {
                var broken = Paths.LauncherSettings + ".broken";
                if (!File.Exists(broken)) File.Copy(Paths.LauncherSettings, broken);
                return new Dictionary<string, object>();
            }
            foreach (var k in res.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList()) res.Remove(k);
            return res;
        }

        static List<string> ClientArgs(Dictionary<string, object> s)
        {
            object v;
            var res = new List<string>();
            if (s.TryGetValue("clientArguments", out v) && v is IEnumerable && !(v is string))
                foreach (var a in (IEnumerable)v) if (a != null) res.Add(a.ToString());
            return res;
        }

        // ---------------- misc


        // Saves settings and tells the user if it failed, so options are never silently lost.
        bool Persist()
        {
            if (settings.Damaged) { Toast("Not saved: the settings file is damaged. Restart the app to reset it.", true); return false; }
            var err = settings.Save();
            if (err == null) return true;
            Dialogs.Info(win, "Settings weren't saved", "Couldn't write " + Paths.AppSettings + ":\n" + err + "\n\nYour change applies until you close the app, but won't be remembered.");
            return false;
        }

        void Toast(string text, bool error = false, bool success = false)
        {
            statusText.Text = text;
            statusText.SetResourceReference(TextBlock.ForegroundProperty, error ? "Danger" : success ? "Success" : "Muted");
            statusText.ToolTip = text;
            Ui.Announce(statusText);
            if (statusTimer == null) return;   // called during startup, before the timer exists
            statusTimer.Stop();
            if (error) return;   // errors stay until the next message, so one isn't missed by looking away
            statusTimer.Interval = TimeSpan.FromSeconds(success ? 10 : 6);
            statusTimer.Start();
        }

        static string Clean(string name)
        {
            foreach (var ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch.ToString(), "");
            return name.Trim();
        }
    }

    // ------------------------------------------------------------------ installer (per-user, no admin)

    static class Installer
    {
        public static readonly string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppInfo.Name);
        public static readonly string InstalledExe = Path.Combine(InstallDir, "RuneLiteSwapper.exe");
        static readonly string StartMenuLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppInfo.Name + ".lnk");
        static readonly string DesktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppInfo.Name + ".lnk");
        // Internal names from before the AltDeck rename stay as they were (registry key, exe name, data folders),
        // so existing installs, saved accounts and the update path keep working.
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\RuneLiteAccountSwapper";
        // Where versions up to 1.0.16 (named "RuneLite Account Swapper") installed themselves.
        const string LegacyName = "RuneLite Account Swapper";
        static readonly string LegacyDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", LegacyName);
        static readonly string LegacyStartMenuLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), LegacyName + ".lnk");
        static readonly string LegacyDesktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), LegacyName + ".lnk");

        static string CurrentExe { get { return Assembly.GetExecutingAssembly().Location; } }

        public static bool IsInstalled { get { return File.Exists(InstalledExe); } }

        public static bool IsRunningInstalledCopy
        {
            get { return string.Equals(Path.GetFullPath(CurrentExe), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase); }
        }

        public static void Install(bool desktopShortcut)
        {
            Directory.CreateDirectory(InstallDir);
            if (!IsRunningInstalledCopy)
            {
                // an older installed copy may be running; ask it to close first
                foreach (var p in Process.GetProcessesByName("RuneLiteSwapper"))
                {
                    try
                    {
                        if (p.Id == Process.GetCurrentProcess().Id) continue;
                        if (string.Equals(p.MainModule.FileName, InstalledExe, StringComparison.OrdinalIgnoreCase)) { p.CloseMainWindow(); p.WaitForExit(5000); }
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
                try { Files.Retry(delegate { File.Copy(CurrentExe, InstalledExe, true); }); }
                catch (IOException) { throw new Exception("the installed copy is still running and didn't close. Close " + AppInfo.Name + " and try again"); }
            }
            // A desktop shortcut from before the rename is replaced by an AltDeck one, even on an update (--no-desktop).
            if (File.Exists(LegacyDesktopLink)) desktopShortcut = true;
            Shortcut(StartMenuLink, InstalledExe);
            if (desktopShortcut) Shortcut(DesktopLink, InstalledExe);
            RemoveLegacyInstall();

            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", AppInfo.Name);
                k.SetValue("DisplayVersion", AppInfo.Version);
                k.SetValue("Publisher", AppInfo.Name);
                k.SetValue("DisplayIcon", InstalledExe + ",0");
                k.SetValue("InstallLocation", InstallDir);
                k.SetValue("UninstallString", "\"" + InstalledExe + "\" --uninstall");
                k.SetValue("QuietUninstallString", "\"" + InstalledExe + "\" --uninstall --quiet");
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                k.SetValue("EstimatedSize", (int)Math.Max(1, new FileInfo(InstalledExe).Length / 1024), Microsoft.Win32.RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, Microsoft.Win32.RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, Microsoft.Win32.RegistryValueKind.DWord);
            }
        }

        // Removes the pre-rename install: its shortcuts and its folder (only the exe it put there, then the folder if
        // that leaves it empty). Its copy has exited by now: the updater and installer wait for it (--wait).
        static void RemoveLegacyInstall()
        {
            if (string.Equals(Path.GetFullPath(LegacyDir).TrimEnd('\\'), Path.GetFullPath(InstallDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
            foreach (var l in new[] { LegacyStartMenuLink, LegacyDesktopLink }) try { if (File.Exists(l)) File.Delete(l); } catch { }
            try
            {
                if (!Directory.Exists(LegacyDir)) return;
                var oldExe = Path.Combine(LegacyDir, "RuneLiteSwapper.exe");
                foreach (var p in Process.GetProcessesByName("RuneLiteSwapper"))
                    try { if (string.Equals(p.MainModule.FileName, oldExe, StringComparison.OrdinalIgnoreCase)) { p.CloseMainWindow(); p.WaitForExit(5000); } } catch { }
                for (int i = 0; i < 5 && File.Exists(oldExe); i++)
                    try { File.Delete(oldExe); } catch { Thread.Sleep(300); }
                if (!Directory.EnumerateFileSystemEntries(LegacyDir).Any()) Directory.Delete(LegacyDir);
            }
            catch { }
        }

        // quiet: no prompts and always keeps accounts/settings. Deleting saved accounts needs the user's answer
        // to the prompt, so no script or shortcut can wipe them silently.
        public static void Uninstall(bool quiet)
        {
            bool removeData = false;
            if (!quiet)
            {
                if (MessageBox.Show("Uninstall " + AppInfo.Name + "?", AppInfo.Name, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                removeData = MessageBox.Show(
                    "Also delete your saved accounts and settings?\n\n" +
                    "Yes: removes " + Paths.Store + " and " + Paths.AppDir + ".\n" +
                    "No: keeps them, so reinstalling picks up where you left off.",
                    AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
            }
            foreach (var p in Process.GetProcessesByName("RuneLiteSwapper"))
                if (p.Id != Process.GetCurrentProcess().Id) { try { p.CloseMainWindow(); p.WaitForExit(5000); } catch { } }

            foreach (var l in new[] { StartMenuLink, DesktopLink }) try { if (File.Exists(l)) File.Delete(l); } catch { }
            try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
            if (removeData)
            {
                try { if (Directory.Exists(Paths.Store)) Directory.Delete(Paths.Store, true); } catch { }
                try { if (Directory.Exists(Paths.AppDir)) Directory.Delete(Paths.AppDir, true); } catch { }
            }
            var left = new List<string>();
            if (removeData)
                foreach (var d in new[] { Paths.Store, Paths.AppDir }) if (Directory.Exists(d)) left.Add(d);
            if (!quiet)
                MessageBox.Show(left.Count == 0 ? AppInfo.Name + " was uninstalled."
                                : AppInfo.Name + " was uninstalled, but these couldn't be fully removed (close anything using them and delete them by hand):\n\n" + string.Join("\n", left),
                    AppInfo.Name, MessageBoxButton.OK, left.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
            // The running exe can't delete itself: once this process has exited (right after this), the folder is
            // removed, retrying for up to 30 s in case it takes longer to exit.
            if (Directory.Exists(InstallDir))
                Process.Start(new ProcessStartInfo("cmd.exe", "/c for /l %i in (1,1,30) do @(timeout /t 1 /nobreak >nul & rmdir /s /q \"" + InstallDir + "\" 2>nul & if not exist \"" + InstallDir + "\" exit /b 0)")
                { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden }).Dispose();
        }

        static void Shortcut(string lnk, string target)
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            try
            {
                object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                var st = sc.GetType();
                st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
                st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(target) });
                st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { target + ",0" });
                st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { AppInfo.Name });
                st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
                Marshal.FinalReleaseComObject(sc);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // This exe has no TargetFramework attribute, so .NET runs WPF with its pre-4.8 accessibility
            // behaviour (no live regions, no Narrator announcements) unless these are cleared before WPF starts.
            AppContext.SetSwitch("Switch.UseLegacyAccessibilityFeatures", false);
            AppContext.SetSwitch("Switch.UseLegacyAccessibilityFeatures.2", false);
            AppContext.SetSwitch("Switch.UseLegacyAccessibilityFeatures.3", false);
            // Command line: --uninstall [--quiet], --install [--no-desktop] [--relaunch] [--wait <pid>]
            // (used by Settings > Apps, scripts, and the updater, which waits for the old copy to exit first)
            var a = new HashSet<string>(args, StringComparer.OrdinalIgnoreCase);
            if (a.Contains("--uninstall")) { Installer.Uninstall(a.Contains("--quiet")); return; }
            if (a.Contains("--install"))
            {
                try
                {
                    WaitForPid(args);
                    Installer.Install(!a.Contains("--no-desktop"));
                    if (a.Contains("--relaunch")) Process.Start(new ProcessStartInfo(Installer.InstalledExe) { UseShellExecute = false, WorkingDirectory = Installer.InstallDir });
                }
                catch (Exception ex)
                {
                    MessageBox.Show("The update couldn't be installed: " + ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return;
            }

            // One copy at a time: two copies would both write credentials.properties, the saved logins and
            // RuneLite's launcher settings, and could launch the wrong account or leave a login behind.
            WaitForPid(args);   // handing over from the copy that just installed this one
            // Global (keyed to the Windows account's SID), so it also covers a second sign-in session of the same
            // account, e.g. Remote Desktop alongside the console. Falls back to this session only if that's refused.
            Mutex single;
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
            try { single = new Mutex(false, @"Global\RuneLiteAccountSwapper-" + sid); }
            catch (UnauthorizedAccessException) { single = new Mutex(false, @"Local\RuneLiteAccountSwapper-" + Environment.UserName); }
            bool owned;
            try { owned = single.WaitOne(TimeSpan.FromSeconds(2)); }
            catch (AbandonedMutexException) { owned = true; }   // the previous copy crashed; we have it now
            if (!owned) { ShowRunningCopy(); return; }

            try { RunApp(); }
            finally { single.ReleaseMutex(); single.Dispose(); }
        }

        static void WaitForPid(string[] args)
        {
            int w = Array.FindIndex(args, x => string.Equals(x, "--wait", StringComparison.OrdinalIgnoreCase));
            int pid;
            if (w >= 0 && w + 1 < args.Length && int.TryParse(args[w + 1], out pid))
                try { using (var p = Process.GetProcessById(pid)) p.WaitForExit(15000); } catch { }
        }

        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);

        // Brings the copy that's already running to the front instead of starting a second one.
        static void ShowRunningCopy()
        {
            var me = Process.GetCurrentProcess();
            foreach (var p in Process.GetProcessesByName(me.ProcessName))
            {
                if (p.Id == me.Id || p.MainWindowHandle == IntPtr.Zero) continue;
                if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, 9);   // SW_RESTORE
                SetForegroundWindow(p.MainWindowHandle);
                return;
            }
            MessageBox.Show(AppInfo.Name + " is already running.", AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        static void RunApp()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.DispatcherUnhandledException += (s, e) =>
            {
                MessageBox.Show(e.Exception.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
                e.Handled = true;
            };
            var main = new MainController();
            app.Run(main.Window);
        }
    }
}
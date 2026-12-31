using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CollaViewer
{
    // Keep the installed executable as a launcher and offline fallback. Versioned
    // directories let an open viewer finish its session without being replaced.
    sealed class Updates
    {
        const string Feed = "https://github.com/FranciscoPorto-dev/collanote-viewer/releases/latest/download/";
        const string FileName = "CollaNoteViewer.exe";
        const int Limit = 8 * 1024 * 1024;
        readonly string folder;
        readonly string publicKey;
        public readonly Version Current;

        public Updates(string folder, string publicKey, Version current)
        {
            this.folder = folder;
            this.publicKey = publicKey;
            Current = current;
        }

        public static Updates ForUser()
        {
            var app = Assembly.GetExecutingAssembly();
            using (var reader = new StreamReader(app.GetManifestResourceStream("update-key.xml")))
                return new Updates(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CollaNoteViewer", "Updates"), reader.ReadToEnd(), app.GetName().Version);
        }

        public async Task<bool> Check(HttpMessageHandler handler = null)
        {
            using (var client = new HttpClient(handler ?? new HttpClientHandler()) { BaseAddress = new Uri(Feed),
                Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = Limit })
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("CollaNoteViewer/" + Current.ToString(3));
                var json = await client.GetStringAsync("update.json").ConfigureAwait(false);
                var manifest = new JavaScriptSerializer { MaxJsonLength = 4096 }
                    .Deserialize<System.Collections.Generic.Dictionary<string, string>>(json);
                Version version = ParseVersion(manifest["version"]);
                if (version <= Current) return false;
                var signature = Convert.FromBase64String(manifest["signature"]);
                var bytes = await client.GetByteArrayAsync(FileName).ConfigureAwait(false);
                Stage(version, bytes, signature);
                return true;
            }
        }

        static Version ParseVersion(string value)
        {
            var version = Version.Parse(value);
            if (version.Build < 0 || version.Revision != -1) throw new InvalidDataException("Expected major.minor.patch.");
            return new Version(version.Major, version.Minor, version.Build, 0);
        }

        void Verify(Stream stream, byte[] signature)
        {
            if (stream.Length > Limit || stream.Length == 0) throw new InvalidDataException();
            using (var rsa = new RSACryptoServiceProvider(new CspParameters(24) {
                Flags = CspProviderFlags.CreateEphemeralKey }))
            {
                rsa.FromXmlString(publicKey);
                if (!rsa.VerifyData(stream, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                    throw new CryptographicException("Invalid update signature.");
            }
        }

        public void Stage(Version version, byte[] bytes, byte[] signature)
        {
            if (version <= Current) throw new InvalidDataException("Update must be newer.");
            using (var data = new MemoryStream(bytes)) Verify(data, signature);
            string staging = Path.Combine(folder, Guid.NewGuid().ToString("N"));
            string ready = Path.Combine(folder, version.ToString(3));
            Directory.CreateDirectory(staging);
            try
            {
                string exe = Path.Combine(staging, FileName);
                File.WriteAllBytes(exe, bytes);
                if (AssemblyName.GetAssemblyName(exe).Version != version)
                    throw new InvalidDataException("Release version mismatch.");
                File.WriteAllBytes(Path.Combine(staging, "signature"), signature);
                if (Directory.Exists(ready))
                {
                    if (TryVerified(ready, version, path => true)) return;
                    Directory.Move(ready, Path.Combine(folder, Guid.NewGuid().ToString("N")));
                }
                Directory.Move(staging, ready);
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
            }
        }

        bool TryVerified(string directory, Version expected, Func<string, bool> use)
        {
            try
            {
                string exe = Path.Combine(directory, FileName);
                string sig = Path.Combine(directory, "signature");
                if (new FileInfo(sig).Length > 1024) return false;
                // Keep the file locked against modification through process creation.
                using (var stream = File.Open(exe, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Verify(stream, File.ReadAllBytes(sig));
                    return AssemblyName.GetAssemblyName(exe).Version == expected && use(exe);
                }
            }
            catch (Exception) { return false; }
        }

        public bool UseNewer(Func<string, bool> use)
        {
            if (!Directory.Exists(folder)) return false;
            try
            {
                var candidates = new DirectoryInfo(folder).EnumerateDirectories()
                    .Where(d => { Version v; return Version.TryParse(d.Name, out v) && v.Build >= 0 && v.Revision == -1; })
                    .OrderByDescending(d => ParseVersion(d.Name));
                foreach (var dir in candidates)
                {
                    var version = ParseVersion(dir.Name);
                    if (version <= Current) break;
                    if (TryVerified(dir.FullName, version, use)) return true;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return false;
        }

        public static string Arguments(string[] args)
        {
            string path = args.Length == 0 ? "" : Path.GetFullPath(args[0]);
            return path.Length == 0 ? "" : "\"" + path + (path.EndsWith("\\") ? "\\" : "") + "\"";
        }

        public bool Launch(string[] args)
        {
            string arguments = Arguments(args);
            return UseNewer(exe => Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false }) != null);
        }
    }
}

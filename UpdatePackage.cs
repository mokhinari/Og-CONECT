using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace OgConect
{
    internal sealed class UpdatePackage : IDisposable
    {
        private const string Asset = "Og-CONECT.exe";
        private const int MaxSize = 512 * 1024 * 1024;
        internal static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OGSConnect", "Updates");
        private readonly string digest;
        private readonly int size;
        private FileStream verified;
        internal string FileName { get; private set; }
        internal Version Version { get; private set; }

        private UpdatePackage(Version version, int bytes, string hash)
        {
            Version = version;
            size = bytes;
            digest = hash;
        }

        internal static UpdatePackage Parse(string json, Version expected)
        {
            if (UpdatePolicy.ReadRelease(json) != expected) throw new InvalidDataException();
            var release = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
            object assets;
            if (!release.TryGetValue("assets", out assets) || !(assets is object[])) throw new InvalidDataException();
            foreach (var entry in (object[])assets)
            {
                var item = entry as Dictionary<string, object>;
                object name, hash, bytes, state;
                if (item == null || !item.TryGetValue("name", out name) || !Equals(name, Asset)) continue;
                if (!item.TryGetValue("state", out state) || !Equals(state, "uploaded") ||
                    !item.TryGetValue("size", out bytes) || !(bytes is int) || (int)bytes <= 0 || (int)bytes > MaxSize ||
                    !item.TryGetValue("digest", out hash) || !Regex.IsMatch(hash as string ?? "", @"\Asha256:[0-9a-f]{64}\z"))
                    throw new InvalidDataException();
                return new UpdatePackage(expected, (int)bytes, ((string)hash).Substring(7));
            }
            throw new InvalidDataException();
        }

        internal static async Task<UpdatePackage> DownloadAsync(Version version, IProgress<int> progress, CancellationToken token)
        {
            using (var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            using (var client = new HttpClient(handler) { MaxResponseContentBufferSize = 256 * 1024, Timeout = TimeSpan.FromSeconds(30) })
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Og-CONECT");
                var json = await UpdatePolicy.ReadAsync(client, "https://api.github.com/repos/" + UpdatePolicy.Project +
                    "/releases/tags/v" + version, token).ConfigureAwait(false);
                var package = Parse(json, version);
                var url = new Uri("https://github.com/" + UpdatePolicy.Project + "/releases/download/v" + version + "/" + Asset);
                for (int i = 0; i < 4; i++)
                using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                {
                    if (response.StatusCode == HttpStatusCode.Redirect || response.StatusCode == HttpStatusCode.TemporaryRedirect)
                    {
                        url = response.Headers.Location;
                        if (!AllowedRedirect(url)) throw new InvalidDataException();
                        continue;
                    }
                    if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException();
                    var length = response.Content.Headers.ContentLength;
                    if (length.HasValue && length != package.size) throw new InvalidDataException();
                    using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (token.Register(input.Dispose))
                        await package.SaveAsync(input, progress, token).ConfigureAwait(false);
                    return package;
                }
                throw new InvalidDataException();
            }
        }

        internal static bool AllowedRedirect(Uri url)
        {
            return url != null && url.IsAbsoluteUri && url.Scheme == "https" && url.IsDefaultPort &&
                url.UserInfo.Length == 0 && (url.Host == "release-assets.githubusercontent.com" ||
                url.Host == "objects.githubusercontent.com");
        }

        internal async Task SaveAsync(Stream input, IProgress<int> progress, CancellationToken token)
        {
            Directory.CreateDirectory(Folder);
            string path = Path.Combine(Folder, "setup-" + Guid.NewGuid().ToString("N") + ".exe");
            try
            {
                var buffer = new byte[81920];
                int total = 0, percent = -1;
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, true))
                {
                    FileName = path;
                    while (true)
                    {
                        int count = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
                        if (count == 0) break;
                        total += count;
                        if (total > size) throw new InvalidDataException();
                        await output.WriteAsync(buffer, 0, count, token).ConfigureAwait(false);
                        int next = (int)(100L * total / size);
                        if (next != percent) progress.Report(percent = next);
                    }
                }
                if (total != size) throw new InvalidDataException();
                token.ThrowIfCancellationRequested();
                // Keep the verified file locked against replacement until setup starts.
                verified = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using (var sha = SHA256.Create())
                    if (!String.Equals(BitConverter.ToString(sha.ComputeHash(verified)).Replace("-", ""),
                        digest, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                token.ThrowIfCancellationRequested();
            }
            catch { Dispose(); throw; }
        }

        internal static void CleanPrevious()
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                foreach (var path in Directory.GetFiles(Folder, "setup-*.exe"))
                    if (Regex.IsMatch(Path.GetFileName(path), @"\Asetup-[0-9a-f]{32}\.exe\z")) Delete(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void Delete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public void Dispose()
        {
            if (verified != null) verified.Dispose();
            if (FileName != null) Delete(FileName);
            FileName = null;
        }
    }
}

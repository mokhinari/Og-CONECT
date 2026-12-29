using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace OgConect
{
    internal sealed class UpdatePolicy
    {
        internal const string Project = "mokhinari/Og-CONECT";
        internal static bool Configured { get {return Project.Length>0;} }
        private const string ReleaseEndpoint = "https://api.github.com/repos/" + Project + "/releases/latest";
        private const string MinimumEndpoint = "https://raw.githubusercontent.com/" + Project + "/refs/heads/main/minimum-version.txt";
        private const int MaxResponse = 256 * 1024;
        private readonly Version installed;
        internal Version Minimum { get; private set; }
        internal Version Latest { get; private set; }
        internal bool Required { get { return installed < Minimum; } }
        internal bool Available { get { return installed < Latest; } }

        internal UpdatePolicy(Version installedVersion, string cachedMinimum)
        {
            installed = installedVersion;
            Minimum = ParseVersion(cachedMinimum) ?? new Version(0, 0, 0);
            Latest = Minimum;
        }

        private static Version ParseVersion(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 17 ||
                !Regex.IsMatch(text, @"\A(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}\z"))
                return null;
            Version value;
            if (!Version.TryParse(text, out value) || value.Major >= 65535 || value.Minor >= 65535 || value.Build >= 65535)
                return null;
            return value;
        }

        internal static Version ReadRelease(string text)
        {
            var parser = new JavaScriptSerializer { MaxJsonLength = MaxResponse, RecursionLimit = 20 };
            var release = parser.DeserializeObject(text) as Dictionary<string, object>;
            object draft, prerelease, tag;
            if (release == null || !release.TryGetValue("draft", out draft) || !object.Equals(draft, false)
                || !release.TryGetValue("prerelease", out prerelease) || !object.Equals(prerelease, false)
                || !release.TryGetValue("tag_name", out tag) || !(tag is string))
                throw new InvalidDataException();
            string name = (string)tag;
            Version version = name.StartsWith("v", StringComparison.Ordinal) ? ParseVersion(name.Substring(1)) : null;
            if (version == null) throw new InvalidDataException();
            return version;
        }

        // Only accept a new floor when a stable release can satisfy it. A stale response
        // or an unavailable policy must never erase an already confirmed requirement.
        internal bool Apply(Version latest, string minimumText)
        {
            if (latest < Minimum) return false;
            Latest = latest;
            Version floor = ParseVersion((minimumText ?? "").TrimEnd('\r', '\n'));
            if (floor == null || floor > latest || floor < Minimum) return false;
            Minimum = floor;
            return true;
        }

        internal static async Task<Tuple<Version, string>> FetchAsync(CancellationToken cancellation)
        {
            using (var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseDefaultCredentials = false,
                UseCookies = false
            })
            using (var client = new HttpClient(handler) { MaxResponseContentBufferSize = MaxResponse, Timeout = TimeSpan.FromSeconds(10) })
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Og-CONECT");
                client.DefaultRequestHeaders.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
                string release = await ReadAsync(client, ReleaseEndpoint, cancellation).ConfigureAwait(false);
                Version version = ReadRelease(release);
                string floor = null;
                try { floor = await ReadAsync(client, MinimumEndpoint, cancellation).ConfigureAwait(false); }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) { cancellation.ThrowIfCancellationRequested(); }
                return Tuple.Create(version, floor);
            }
        }

        internal static async Task<string> ReadAsync(HttpClient client, string endpoint, CancellationToken cancellation)
        {
            using (var response = await client.GetAsync(endpoint, cancellation).ConfigureAwait(false))
            {
                if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException();
                return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }
    }
}

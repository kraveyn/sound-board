using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading;

namespace SoundBoard
{
    /// <summary>
    /// The widget's Check for updates. Nothing goes over the network until the person clicks it: then the signed manifest
    /// of the latest GitHub release is fetched and checked (UpdateVerifier), and only if it is newer and the person clicks
    /// Install is the exe downloaded, straight into the install folder's staging area, checked there and put in place.
    /// Only the installed copy updates itself; a copy run from anywhere else (a build folder) says so instead.
    /// Requests go to GitHub's release addresses only, over HTTPS, redirects included.
    /// </summary>
    internal sealed class Updater
    {
        private const string ReleaseBase = "https://github.com/kraveyn/sound-board/releases/latest/download/";
        private static readonly string[] Hosts = { "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com" };

        private readonly object _gate = new object();
        private readonly string _installDir;
        private readonly bool _installed;
        private readonly Uri _base;
        private readonly bool _localTestSource;
        private string _status = "idle";            // idle | checking | latest | available | downloading | installing | failed
        private string _latest, _error;
        private double _progress;
        private UpdateManifest _found;
        private bool _busy;

        /// <summary>Started by a newer download that found this copy installed (it opens this copy instead of replacing it).</summary>
        public bool FromDownload;
        public event Action Changed;
        /// <summary>Starts the new exe (given its path) and quits this copy. Throws if the new exe can't be started.</summary>
        public Action<string> Restart;

        public Updater(string baseDir)
        {
            _installDir = Path.GetFullPath(Setup.InstallDir).TrimEnd('\\');
            _installed = string.Equals(Path.GetFullPath(baseDir).TrimEnd('\\'), _installDir, StringComparison.OrdinalIgnoreCase);
            _base = new Uri(ReleaseBase);
            // Tests only: a sandboxed copy installed into a test folder may fetch from a server on this computer instead
            string test = Environment.GetEnvironmentVariable("SOUNDBOARD_UPDATE_URL");
            Uri local;
            if (Program.Sandbox && Setup.IsTestInstall && !string.IsNullOrEmpty(test) && Uri.TryCreate(test, UriKind.Absolute, out local)
                && local.Scheme == Uri.UriSchemeHttp && local.Host == "127.0.0.1")
            {
                _base = local;
                _localTestSource = true;
            }
        }

        public bool Installed { get { return _installed; } }

        public Dictionary<string, object> Describe()
        {
            lock (_gate)
            {
                return new Dictionary<string, object>
                {
                    { "status", _status },
                    { "current", AppInfo.Version },
                    { "latest", _latest },
                    { "progress", _progress },
                    { "error", _error },
                    { "installed", _installed },
                    { "fromDownload", FromDownload },
                };
            }
        }

        /// <summary>Check for updates: fetches and checks the latest release's signed manifest.</summary>
        public void Check()
        {
            if (!Begin("checking")) return;
            new Thread(() =>
            {
                try
                {
                    if (!_installed) throw new UpdateRejected("notInstalled", "only the installed copy updates itself");
                    byte[] manifest = Fetch("update-manifest.json", UpdateVerifier.MaxManifestBytes);
                    byte[] signature = Fetch("update-manifest.json.sig", UpdateVerifier.MaxSignatureBytes);
                    try
                    {
                        var m = UpdateVerifier.Check(manifest, signature, UpdateKey.PublicKeyPem, AppInfo.Version);
                        Finish("available", null, m);
                        Log.Write("update check: " + m.Version + " is available");
                    }
                    catch (UpdateRejected r)
                    {
                        if (r.Reason != "older") throw;
                        var m = UpdateVerifier.ParseManifest(manifest);
                        Finish("latest", null, null, m != null ? m.Version : null);
                        Log.Write("update check: up to date");
                    }
                }
                catch (UpdateRejected r) { Fail(r.Reason, r.Message); }
                catch (Exception ex) { Fail("network", ex.GetType().Name + ": " + ex.Message); }
            }) { IsBackground = true, Name = "update-check" }.Start();
        }

        /// <summary>Install: downloads the exe the checked manifest names into staging, checks it there, swaps, restarts.</summary>
        public void Install()
        {
            UpdateManifest m;
            lock (_gate) m = _found;
            if (m == null || !_installed) return;
            if (!Begin("downloading")) return;
            new Thread(() =>
            {
                try
                {
                    StagedExe staged;
                    using (var response = Open("SoundBoard.exe"))
                    {
                        if (response.ContentLength > m.ExeSize) throw new UpdateRejected("size", "the download is larger than the manifest says");
                        using (var body = response.GetResponseStream())
                            staged = UpdateVerifier.Stage(_installDir, body, m, done => Progress((double)done / m.ExeSize));
                    }
                    lock (_gate) _status = "installing";
                    Raise();
                    UpdateVerifier.Swap(staged, _installDir);
                    Log.Write("updated the installed copy to " + m.Version + "; starting it");
                    var restart = Restart;
                    if (restart == null) throw new UpdateRejected("restart", "installed; it starts next time");
                    try { restart(Path.Combine(_installDir, UpdateVerifier.ExeName)); }
                    catch (Exception ex) { throw new UpdateRejected("restart", "installed, but the new copy didn't start (" + ex.Message + "); it starts next time"); }
                }
                catch (UpdateRejected r) { Fail(r.Reason, r.Message); }
                catch (Exception ex) { Fail("network", ex.GetType().Name + ": " + ex.Message); }
            }) { IsBackground = true, Name = "update-install" }.Start();
        }

        // ------------------------------------------------------------------------------------------

        private bool Begin(string status)
        {
            lock (_gate)
            {
                if (_busy) return false;
                _busy = true;
                _status = status;
                _error = null;
                _progress = 0;
            }
            Raise();
            return true;
        }

        private void Finish(string status, string error, UpdateManifest found, string latest = null)
        {
            lock (_gate)
            {
                _busy = false;
                _status = status;
                _error = error;
                _found = found;
                _latest = found != null ? found.Version : latest;
            }
            Raise();
        }

        private void Fail(string reason, string message)
        {
            Log.Write("update: " + reason + " (" + message + ")");
            lock (_gate)
            {
                _busy = false;
                _status = "failed";
                _error = reason;
            }
            Raise();
        }

        private void Progress(double p)
        {
            bool raise;
            lock (_gate)
            {
                raise = p - _progress >= 0.02 || p >= 1;
                if (raise) _progress = Math.Min(1, p);
            }
            if (raise) Raise();
        }

        private void Raise()
        {
            var changed = Changed;
            if (changed != null) try { changed(); } catch { }
        }

        private byte[] Fetch(string name, int max)
        {
            using (var response = Open(name))
            using (var body = response.GetResponseStream())
            using (var m = new MemoryStream())
            {
                if (response.ContentLength > max) throw new UpdateRejected("manifest", name + " is larger than it can be");
                var buffer = new byte[4096];
                int n;
                while ((n = body.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (m.Length + n > max) throw new UpdateRejected("manifest", name + " is larger than it can be");
                    m.Write(buffer, 0, n);
                }
                return m.ToArray();
            }
        }

        /// <summary>A GET that follows redirects itself, so that every address it goes to is checked first.</summary>
        private HttpWebResponse Open(string name)
        {
            var uri = new Uri(_base, name);
            for (int hop = 0; hop < 6; hop++)
            {
                if (!Allowed(uri)) throw new UpdateRejected("address", "the release download went to an address Sound Board doesn't use");
                var request = (HttpWebRequest)WebRequest.Create(uri);
                request.AllowAutoRedirect = false;
                request.Timeout = 30000;
                request.ReadWriteTimeout = 30000;
                request.UserAgent = "SoundBoard/" + AppInfo.Version;
                request.AutomaticDecompression = DecompressionMethods.None;
                HttpWebResponse response;
                try { response = (HttpWebResponse)request.GetResponse(); }
                catch (WebException ex) when (ex.Response is HttpWebResponse)
                {
                    response = (HttpWebResponse)ex.Response;
                }
                int code = (int)response.StatusCode;
                if (code >= 300 && code < 400)
                {
                    string location = response.Headers["Location"];
                    response.Dispose();
                    if (string.IsNullOrEmpty(location)) throw new UpdateRejected("network", "a redirect without an address");
                    uri = new Uri(uri, location);
                    continue;
                }
                if (code == 200) return response;
                response.Dispose();
                if (code == 404) throw new UpdateRejected("missing", "the latest release has no " + name);
                throw new UpdateRejected("network", "the release server answered " + code);
            }
            throw new UpdateRejected("network", "too many redirects");
        }

        private bool Allowed(Uri uri)
        {
            if (_localTestSource) return uri.Scheme == Uri.UriSchemeHttp && uri.Host == "127.0.0.1" && uri.Port == _base.Port;
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)) return false;
            foreach (string h in Hosts) if (string.Equals(uri.Host, h, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}

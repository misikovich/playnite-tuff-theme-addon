using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Playnite.SDK;
using Playnite.SDK.Models;

namespace QuietMotion
{
    public class HeroCandidate { public string Url; public int Width; public int Height; public bool Animated; }

    public class GameArt
    {
        public string AppId;
        public int SgdbId;
        public bool NameMatched;          // found by title only: never replaces good library art
        public string Sig;
        public DateTime Checked;
        public List<HeroCandidate> Candidates = new List<HeroCandidate>();
        public List<string> Heroes = new List<string>();   // downloaded files
        public string Logo;
        public string Cover;
        public string Wide;
        [JsonIgnore] public string Pick;  // this session's hero
    }

    /// Finds, downloads and serves artwork. Same rules as the Millennium plugin: a random pick
    /// from the 10 most-hearted SteamGridDB heroes, Steam's own art when there is no key.
    public class ArtStore
    {
        private const int TopN = 10, PageSize = 48, MaxPages = 3, KeepHeroes = 3;
        private static readonly TimeSpan Ttl = TimeSpan.FromDays(7);
        private static readonly Guid SteamPlugin = Guid.Parse("CB91DFC9-B977-43BF-8E70-55F46E410FAB");
        private const string Cdn = "https://shared.steamstatic.com/store_item_assets/";

        private readonly IPlayniteAPI api;
        private readonly string root, statePath;
        private readonly HttpClient http;
        private readonly Random rng = new Random();
        private readonly ConcurrentDictionary<Guid, GameArt> state = new ConcurrentDictionary<Guid, GameArt>();
        private readonly ConcurrentDictionary<string, int[]> sizes = new ConcurrentDictionary<string, int[]>();
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly object saveLock = new object();
        private int running;
        private volatile bool again;      // a forced update was asked for while another one was running
        private readonly string configPath;
        private string steamPath, key;
        private JObject filters = new JObject();
        private Dictionary<string, string> installDirs;

        /// Raised on the UI thread.
        public event Action<Guid> Changed;

        public ArtStore(IPlayniteAPI api, string dataPath)
        {
            this.api = api;
            root = Path.Combine(dataPath, "art");
            configPath = Path.Combine(dataPath, "quiet-motion.json");
            statePath = Path.Combine(dataPath, "art.json");
            Directory.CreateDirectory(root);
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            http = new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("QuietMotion/1.0");
            LoadConfig(dataPath);
            try
            {
                if (File.Exists(statePath))
                {
                    var saved = JsonConvert.DeserializeObject<Dictionary<Guid, GameArt>>(File.ReadAllText(statePath));
                    foreach (var p in saved)
                    {
                        p.Value.Heroes.RemoveAll(h => !File.Exists(h));
                        if (p.Value.Heroes.Count > 0) p.Value.Pick = p.Value.Heroes[rng.Next(p.Value.Heroes.Count)];
                        state[p.Key] = p.Value;
                    }
                }
            }
            catch (Exception e) { QuietMotionPlugin.Log.Error(e, "Artwork state unreadable, starting fresh."); }
        }

        public bool HasKey { get { return key != null; } }
        public bool HasOwnKey { get { return !string.IsNullOrEmpty((string)OwnConfig()["steamgriddb_key"]); } }

        private JObject OwnConfig()
        {
            try { if (File.Exists(configPath)) return JObject.Parse(File.ReadAllText(configPath)); }
            catch (Exception e) { QuietMotionPlugin.Log.Warn("Bad config " + configPath + ": " + e.Message); }
            return new JObject();
        }

        /// Saves the key in the extension's data folder; an empty key removes it. Artwork refreshes right away.
        public void SetKey(string value)
        {
            var j = OwnConfig();
            j["steamgriddb_key"] = (value ?? "").Trim();
            File.WriteAllText(configPath, j.ToString());
            key = null;
            LoadConfig(Path.GetDirectoryName(configPath));
            UpdateAll(true);
        }

        /// true = accepted, false = refused, null = could not reach SteamGridDB.
        public async Task<bool?> TestKey(string value)
        {
            try
            {
                using (var r = new HttpRequestMessage(HttpMethod.Get, "https://www.steamgriddb.com/api/v2/search/autocomplete/portal"))
                {
                    r.Headers.TryAddWithoutValidation("Authorization", "Bearer " + value);
                    using (var res = await http.SendAsync(r, stop.Token))
                    {
                        if (res.IsSuccessStatusCode) return true;
                        if (res.StatusCode == HttpStatusCode.Unauthorized || res.StatusCode == HttpStatusCode.Forbidden) return false;
                        return null;
                    }
                }
            }
            catch (Exception e) { QuietMotionPlugin.Log.Warn("Key check: " + e.Message); return null; }
        }

        // The key comes from the settings page. A Millennium Quiet Motion config is used when there is none.
        private void LoadConfig(string dataPath)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey("Software\\Valve\\Steam"))
                    steamPath = k == null ? null : k.GetValue("SteamPath") as string;
            }
            catch { }
            var paths = new List<string> { configPath };
            if (!string.IsNullOrEmpty(steamPath)) paths.Add(Path.Combine(steamPath, "millennium", "config", "quiet-motion.json"));
            foreach (var p in paths)
            {
                try
                {
                    if (!File.Exists(p)) continue;
                    var j = JObject.Parse(File.ReadAllText(p));
                    var k = (string)j["steamgriddb_key"];
                    if (string.IsNullOrEmpty(k) || k.Length < 9 || k.StartsWith("PASTE")) continue;
                    key = k;
                    filters = j["filters"] as JObject ?? new JObject();
                    return;
                }
                catch (Exception e) { QuietMotionPlugin.Log.Warn("Bad config " + p + ": " + e.Message); }
            }
        }

        private string Filter(string name, string def)
        {
            var v = filters[name];
            if (v == null || v.Type == JTokenType.Null) return def;
            var s = v.Type == JTokenType.Array ? string.Join(",", v.Select(x => (string)x)) : v.ToString();
            return s.Replace(" ", "").ToLowerInvariant();
        }

        // ---------------------------------------------------------------- lookups (UI thread, no I/O waits)

        public static bool IsVideo(string path) { return path != null && path.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase); }

        private GameArt Get(Game g) { GameArt a; return g != null && state.TryGetValue(g.Id, out a) ? a : null; }

        private string DbFile(string dbPath)
        {
            if (string.IsNullOrEmpty(dbPath) || dbPath.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;
            var p = api.Database.GetFullFilePath(dbPath);
            return File.Exists(p) ? p : null;
        }

        public string Hero(Game g)
        {
            var a = Get(g);
            return a != null && a.Pick != null && File.Exists(a.Pick) ? a.Pick : StillHero(g);
        }

        public string StillHero(Game g)
        {
            if (g == null) return null;
            var db = DbFile(g.BackgroundImage);
            if (db != null) return db;
            var a = Get(g);
            return a == null ? null : a.Heroes.FirstOrDefault(h => !IsVideo(h) && File.Exists(h));
        }

        public string LogoFile(Game g) { var a = Get(g); return a != null && a.Logo != null && File.Exists(a.Logo) ? a.Logo : null; }

        public string CoverFile(Game g)
        {
            var a = Get(g);
            if (a != null && a.Cover != null && File.Exists(a.Cover)) return a.Cover;
            return g == null ? null : DbFile(g.CoverImage);
        }

        public string WideFile(Game g)
        {
            var a = Get(g);
            if (a != null && a.Wide != null && File.Exists(a.Wide)) return a.Wide;
            return StillHero(g) ?? CoverFile(g);
        }

        // ---------------------------------------------------------------- updating

        public void Stop() { stop.Cancel(); }

        public void UpdateAll(bool force)
        {
            if (Interlocked.Exchange(ref running, 1) == 1) { again |= force; return; }
            var games = api.Database.Games.Where(g => !g.Hidden).OrderByDescending(g => g.LastActivity ?? DateTime.MinValue).ToList();
            Task.Run(async () =>
            {
                var gate = new SemaphoreSlim(3);
                var jobs = games.Select(async g =>
                {
                    await gate.WaitAsync();
                    try { if (!stop.IsCancellationRequested) await Update(g, force); }
                    catch (Exception e) { QuietMotionPlugin.Log.Warn("Artwork failed for " + g.Name + ": " + e.Message); }
                    finally { gate.Release(); }
                }).ToList();
                await Task.WhenAll(jobs);
                Save();
                QuietMotionPlugin.Log.Info("Artwork up to date for " + games.Count + " games.");
                running = 0;
                if (!again || stop.IsCancellationRequested) return;
                again = false;
                await api.MainView.UIDispatcher.BeginInvoke(new Action(() => UpdateAll(true)));
            });
        }

        /// Switch to another hero right now (downloads one if needed).
        public void Shuffle(Game g)
        {
            Task.Run(async () =>
            {
                var a = Get(g);
                if (a == null) return;
                try
                {
                    var before = a.Pick;
                    var file = await DownloadHero(g, a);
                    if (file == null) file = a.Heroes.FirstOrDefault(h => h != before);
                    if (file == null) return;
                    a.Pick = file;
                    Trim(a);
                    Save();
                    Notify(g.Id);
                }
                catch (Exception e) { QuietMotionPlugin.Log.Warn("Shuffle failed: " + e.Message); }
            });
        }

        private void Notify(Guid id)
        {
            api.MainView.UIDispatcher.BeginInvoke(new Action(() => { var h = Changed; if (h != null) h(id); }));
        }

        private void Save()
        {
            lock (saveLock)
            {
                try
                {
                    var tmp = statePath + ".tmp";
                    File.WriteAllText(tmp, JsonConvert.SerializeObject(state.ToDictionary(p => p.Key, p => p.Value), Formatting.Indented));
                    if (File.Exists(statePath)) File.Delete(statePath);
                    File.Move(tmp, statePath);
                }
                catch (Exception e) { QuietMotionPlugin.Log.Warn("Could not save artwork state: " + e.Message); }
            }
        }

        private async Task Update(Game g, bool force)
        {
            var a = state.GetOrAdd(g.Id, _ => new GameArt());
            var sig = "v1|" + string.Join("|", new[] { "styles", "types", "dimensions", "nsfw", "humor", "epilepsy" }.Select(k => Filter(k, "-"))) + "|" + (key != null);
            var fresh = !force && a.Sig == sig && DateTime.UtcNow - a.Checked < Ttl;
            var newSource = a.Sig != null && a.Sig != sig;    // a key was added or removed, or the filters changed
            var changed = false;
            var dir = Path.Combine(root, g.Id.ToString());

            var cover = Size(DbFile(g.CoverImage));
            var needCover = a.Cover == null && (cover == null || cover[0] >= cover[1] || cover[0] < 500);
            var bg = Size(DbFile(g.BackgroundImage));
            var weakBackground = bg == null || bg[0] < 1280;

            if (!fresh)
            {
                await Resolve(g, a);
                Directory.CreateDirectory(dir);
                var assets = a.AppId == null ? null : await SteamAssets(a.AppId);

                if (needCover && !a.NameMatched || needCover && cover == null)
                    changed |= Set(ref a.Cover, await Cover(a, assets, dir));
                if (a.Wide == null) changed |= Set(ref a.Wide, await Wide(a, assets, dir));
                if (a.Logo == null) changed |= Set(ref a.Logo, await LogoArt(a, dir));

                a.Candidates = await Heroes(a, assets) ?? a.Candidates;
                a.Sig = sig;
                a.Checked = DateTime.UtcNow;
            }

            // One new hero per session until a few are on disk; art already on screen is never swapped out.
            var wantsHero = !a.NameMatched || weakBackground;
            if (wantsHero && (newSource || a.Heroes.Count < KeepHeroes))
            {
                var file = await DownloadHero(g, a);
                if (file != null && (newSource || a.Pick == null)) { a.Pick = file; changed = true; }
                if (file != null && newSource) lock (a.Heroes) a.Heroes.RemoveAll(h => h != file);
            }

            await FillLibrary(g, a, cover == null, bg == null);
            if (changed) { Save(); Notify(g.Id); }
        }

        private static bool Set(ref string field, string value)
        {
            if (value == null) return false;
            field = value;
            return true;
        }

        // Only empty library fields are filled; existing covers and backgrounds stay as they are.
        private async Task FillLibrary(Game g, GameArt a, bool noCover, bool noBackground)
        {
            var still = a.Heroes.FirstOrDefault(h => !IsVideo(h));
            if (!(noCover && a.Cover != null) && !(noBackground && still != null)) return;
            await api.MainView.UIDispatcher.InvokeAsync(new Action(() =>
            {
                var game = api.Database.Games.Get(g.Id);
                if (game == null) return;
                if (noCover && a.Cover != null && string.IsNullOrEmpty(game.CoverImage)) game.CoverImage = api.Database.AddFile(a.Cover, game.Id);
                if (noBackground && still != null && string.IsNullOrEmpty(game.BackgroundImage)) game.BackgroundImage = api.Database.AddFile(still, game.Id);
                api.Database.Games.Update(game);
            }));
        }

        // ---------------------------------------------------------------- matching a game to Steam / SteamGridDB

        private async Task Resolve(Game g, GameArt a)
        {
            if (a.SgdbId != 0 || (a.AppId != null && key == null)) return;
            if (a.AppId == null) await FindOnSteam(g, a);
            await FindOnSteamGridDb(g, a);
        }

        private async Task FindOnSteam(Game g, GameArt a)
        {
            if (g.PluginId == SteamPlugin && Regex.IsMatch(g.GameId ?? "", "^\\d+$")) a.AppId = g.GameId;
            var text = new StringBuilder();
            if (g.GameActions != null) foreach (var x in g.GameActions) text.Append(x.Path).Append(' ').Append(x.Arguments).Append(' ');
            if (g.Links != null) foreach (var l in g.Links) text.Append(l.Url).Append(' ');
            if (a.AppId == null)
            {
                var m = Regex.Match(text.ToString(), "steam://(?:rungameid|run|launch)/(\\d+)|store\\.steampowered\\.com/app/(\\d+)|-applaunch\\s+(\\d+)");
                if (m.Success)
                {
                    var v = m.Groups.Cast<System.Text.RegularExpressions.Group>().Skip(1).First(x => x.Success).Value;
                    if (v.Length < 11) a.AppId = v;      // longer ids are non-Steam shortcuts
                }
            }
            if (a.AppId == null) a.AppId = FromInstallDir(g.InstallDirectory);

            if (a.AppId == null)
            {
                a.NameMatched = true;
                var want = Norm(g.Name);
                if (want.Length < 3) return;
                try
                {
                    var j = JObject.Parse(await http.GetStringAsync("https://store.steampowered.com/api/storesearch/?l=english&cc=US&term=" + Uri.EscapeDataString(g.Name)));
                    var hit = (j["items"] as JArray ?? new JArray()).FirstOrDefault(i => (string)i["type"] == "app" && Norm((string)i["name"]) == want);
                    if (hit != null) a.AppId = (string)hit["id"];
                }
                catch (Exception e) { QuietMotionPlugin.Log.Warn("Steam search failed for " + g.Name + ": " + e.Message); }
            }

        }

        private async Task FindOnSteamGridDb(Game g, GameArt a)
        {
            if (key == null) return;
            if (a.AppId != null)
            {
                var j = await Sgdb("games/steam/" + a.AppId);
                if (j != null && j["data"] is JObject) a.SgdbId = (int)j["data"]["id"];
            }
            else if (Norm(g.Name).Length >= 3)
            {
                var j = await Sgdb("search/autocomplete/" + Uri.EscapeDataString(g.Name));
                var hit = j == null ? null : (j["data"] as JArray ?? new JArray()).FirstOrDefault(i => Norm((string)i["name"]) == Norm(g.Name));
                if (hit != null) a.SgdbId = (int)hit["id"];
            }
            QuietMotionPlugin.Log.Info(string.Format("{0}: steam={1} sgdb={2} byName={3}", g.Name, a.AppId ?? "-", a.SgdbId, a.NameMatched));
        }

        private static string Norm(string s) { return Regex.Replace((s ?? "").ToLowerInvariant(), "[^\\p{L}\\p{N}]+", ""); }

        private string FromInstallDir(string dir)
        {
            if (string.IsNullOrEmpty(dir) || dir.IndexOf("steamapps", StringComparison.OrdinalIgnoreCase) < 0) return null;
            lock (saveLock)
            {
                if (installDirs == null)
                {
                    installDirs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var i = dir.IndexOf("steamapps", StringComparison.OrdinalIgnoreCase);
                    var libs = new[] { dir.Substring(0, i + 9), steamPath == null ? null : Path.Combine(steamPath, "steamapps") };
                    foreach (var lib in libs.Where(l => l != null && Directory.Exists(l)).Distinct(StringComparer.OrdinalIgnoreCase))
                        foreach (var f in Directory.GetFiles(lib, "appmanifest_*.acf"))
                        {
                            var t = File.ReadAllText(f);
                            var id = Regex.Match(t, "\"appid\"\\s+\"(\\d+)\"");
                            var d = Regex.Match(t, "\"installdir\"\\s+\"([^\"]+)\"");
                            if (id.Success && d.Success) installDirs[d.Groups[1].Value] = id.Groups[1].Value;
                        }
                }
                var parts = dir.Replace('/', '\\').TrimEnd('\\').Split('\\');
                var c = Array.FindIndex(parts, p => p.Equals("common", StringComparison.OrdinalIgnoreCase));
                string app;
                return c >= 0 && c + 1 < parts.Length && installDirs.TryGetValue(parts[c + 1], out app) ? app : null;
            }
        }

        // ---------------------------------------------------------------- sources

        private async Task<JObject> Sgdb(string path)
        {
            using (var r = new HttpRequestMessage(HttpMethod.Get, "https://www.steamgriddb.com/api/v2/" + path))
            {
                r.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
                using (var res = await http.SendAsync(r, stop.Token))
                    return res.IsSuccessStatusCode ? JObject.Parse(await res.Content.ReadAsStringAsync()) : null;
            }
        }

        private async Task<JObject> SteamAssets(string appid)
        {
            try
            {
                var q = "{\"ids\":[{\"appid\":" + appid + "}],\"context\":{\"language\":\"english\",\"country_code\":\"US\"},\"data_request\":{\"include_assets\":true}}";
                var j = JObject.Parse(await http.GetStringAsync("https://api.steampowered.com/IStoreBrowseService/GetItems/v1?input_json=" + Uri.EscapeDataString(q)));
                return j.SelectToken("response.store_items[0].assets") as JObject;
            }
            catch { return null; }
        }

        private static string AssetUrl(JObject assets, string name)
        {
            if (assets == null || assets[name] == null || assets["asset_url_format"] == null) return null;
            return Cdn + ((string)assets["asset_url_format"]).Replace("${FILENAME}", (string)assets[name]);
        }

        // Steam client cache: covers games whose CDN file names are hashed.
        private string LocalSteam(string appid, params string[] names)
        {
            if (appid == null || steamPath == null) return null;
            var dir = Path.Combine(steamPath, "appcache", "librarycache", appid);
            if (!Directory.Exists(dir)) return null;
            foreach (var n in names)
            {
                var f = Directory.GetFiles(dir, n, SearchOption.AllDirectories).FirstOrDefault();
                if (f != null) return f;
            }
            return null;
        }

        private async Task<string> FirstOf(string dir, string name, params string[] sources)
        {
            foreach (var s in sources)
            {
                if (s == null) continue;
                var f = s.StartsWith("http") ? await Download(s, dir, name) : CopyLocal(s, dir, name);
                if (f != null) return f;
            }
            return null;
        }

        private async Task<string> SgdbFirst(GameArt a, string kind, string query)
        {
            if (key == null || a.SgdbId == 0) return null;
            try
            {
                var j = await Sgdb(kind + "/game/" + a.SgdbId + "?types=static&nsfw=false&humor=false&epilepsy=false" + query);
                var hit = j == null ? null : (j["data"] as JArray ?? new JArray()).FirstOrDefault(d => !((string)d["url"]).EndsWith(".webp"));
                return hit == null ? null : (string)hit["url"];
            }
            catch { return null; }
        }

        private async Task<string> Cover(GameArt a, JObject s, string dir)
        {
            return await FirstOf(dir, "cover", AssetUrl(s, "library_capsule_2x"), AssetUrl(s, "library_capsule"),
                       await SgdbFirst(a, "grids", "&dimensions=600x900"), LocalSteam(a.AppId, "library_600x900*.jpg", "library_capsule*.jpg"));
        }

        private async Task<string> Wide(GameArt a, JObject s, string dir)
        {
            return await FirstOf(dir, "wide", AssetUrl(s, "header_2x"), await SgdbFirst(a, "grids", "&dimensions=920x430"),
                       AssetUrl(s, "header"), LocalSteam(a.AppId, "header.jpg", "library_header.jpg"));
        }

        private async Task<string> LogoArt(GameArt a, string dir)
        {
            var b = a.AppId == null ? null : Cdn + "steam/apps/" + a.AppId + "/";
            return await FirstOf(dir, "logo", b == null ? null : b + "logo_2x.png", LocalSteam(a.AppId, "logo_2x.png", "logo.png"),
                       b == null ? null : b + "logo.png", await SgdbFirst(a, "logos", ""));
        }

        private async Task<List<HeroCandidate>> Heroes(GameArt a, JObject s)
        {
            List<HeroCandidate> list = null;
            if (key != null && a.SgdbId != 0)
            {
                try { list = await TopByHearts(a.SgdbId); }
                catch (Exception e) { QuietMotionPlugin.Log.Warn("SteamGridDB search failed: " + e.Message); }
            }
            if (list != null && list.Count > 0) return list;
            var own = AssetUrl(s, "library_hero_2x") ?? AssetUrl(s, "library_hero") ?? LocalSteam(a.AppId, "library_hero.jpg");
            return own == null ? list : new List<HeroCandidate> { new HeroCandidate { Url = own, Width = 3840, Height = 1240 } };
        }

        private async Task<List<HeroCandidate>> TopByHearts(int gameId)
        {
            var styles = Filter("styles", ""); var types = Filter("types", "static"); var dims = Filter("dimensions", "");
            var found = new List<Tuple<int, int, HeroCandidate>>();
            for (var page = 0; page < MaxPages; page++)
            {
                var body = new JObject(
                    new JProperty("asset_type", "hero"), new JProperty("game_id", new JArray(gameId)), new JProperty("order", "score_desc"),
                    new JProperty("page", page), new JProperty("limit", PageSize), new JProperty("filters", new JObject()));
                using (var res = await http.PostAsync("https://www.steamgriddb.com/api/public/search/assets",
                    new StringContent(body.ToString(), Encoding.UTF8, "application/json"), stop.Token))
                {
                    if (!res.IsSuccessStatusCode) return null;
                    var assets = JObject.Parse(await res.Content.ReadAsStringAsync()).SelectToken("data.assets") as JArray ?? new JArray();
                    foreach (var x in assets)
                    {
                        var url = (string)x["url"];
                        if (url == null || Flag(x, "is_deleted") || Flag(x, "processing")) continue;
                        var animated = Flag(x, "is_animated");
                        if (styles != "" && !styles.Split(',').Contains((string)x["style"])) continue;
                        if (types != "" && !types.Split(',').Contains(animated ? "animated" : "static")) continue;
                        int w = (int?)x["width"] ?? 0, h = (int?)x["height"] ?? 0;
                        if (dims != "" && !dims.Split(',').Contains(w + "x" + h)) continue;
                        if (!Tri(Filter("nsfw", "false"), Flag(x, "nsfw")) || !Tri(Filter("humor", "false"), Flag(x, "humor")) || !Tri(Filter("epilepsy", "false"), Flag(x, "epilepsy"))) continue;
                        if (animated)
                        {
                            url = x["thumb"] == null ? null : x["thumb"].ToString();
                            if (url == null || !url.EndsWith(".webm")) continue;
                        }
                        else if (url.EndsWith(".webp")) continue;
                        found.Add(Tuple.Create((int?)x["hearts"] ?? 0, found.Count, new HeroCandidate { Url = url, Width = w, Height = h, Animated = animated }));
                    }
                    if (assets.Count < PageSize) break;
                }
            }
            return found.OrderByDescending(t => t.Item1).ThenBy(t => t.Item2).Take(TopN).Select(t => t.Item3).ToList();
        }

        private static bool Flag(JToken t, string n) { var v = t[n]; return v != null && v.Type == JTokenType.Boolean && (bool)v; }
        private static bool Tri(string mode, bool value) { return mode == "any" || (mode == "true") == value; }

        // ---------------------------------------------------------------- files

        private static string HashName(string url)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
                return "hero_" + BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(url))).Replace("-", "").Substring(0, 12).ToLowerInvariant();
        }

        private async Task<string> DownloadHero(Game g, GameArt a)
        {
            var dir = Path.Combine(root, g.Id.ToString());
            Directory.CreateDirectory(dir);
            var left = a.Candidates.Where(c => !a.Heroes.Any(h => Path.GetFileNameWithoutExtension(h) == HashName(c.Url))).ToList();
            // Among the most-hearted, prefer 4K-class art: it has to fill the whole screen here.
            var sharp = left.Where(c => c.Animated || c.Width >= 3000).ToList();
            if (sharp.Count > 0) left = sharp;
            for (var tries = 0; tries < 3 && left.Count > 0; tries++)
            {
                HeroCandidate c;
                lock (rng) c = left[rng.Next(left.Count)];
                left.Remove(c);
                var f = c.Url.StartsWith("http") ? await Download(c.Url, dir, HashName(c.Url)) : CopyLocal(c.Url, dir, HashName(c.Url));
                if (f == null) continue;
                lock (a.Heroes) a.Heroes.Add(f);
                return f;
            }
            return null;
        }

        private static void Trim(GameArt a)
        {
            lock (a.Heroes)
                while (a.Heroes.Count > KeepHeroes + 2)
                {
                    var old = a.Heroes.First(h => h != a.Pick);
                    a.Heroes.Remove(old);
                    try { File.Delete(old); if (IsVideo(old)) File.Delete(Stills.FileFor(old)); } catch { }
                }
        }

        private string CopyLocal(string src, string dir, string name)
        {
            try
            {
                var dst = Path.Combine(dir, name + Path.GetExtension(src));
                File.Copy(src, dst, true);
                return Usable(dst) ? dst : null;
            }
            catch { return null; }
        }

        private async Task<string> Download(string url, string dir, string name)
        {
            try
            {
                var ext = Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant();
                if (ext == ".webm") ext = ".mkv";   // same container family; WPF refuses the .webm extension
                var dst = Path.Combine(dir, name + ext);
                using (var res = await http.GetAsync(url, stop.Token))
                {
                    if (!res.IsSuccessStatusCode) return null;
                    var data = await res.Content.ReadAsByteArrayAsync();
                    if (data.Length < 256) return null;
                    var tmp = dst + ".tmp";
                    File.WriteAllBytes(tmp, data);
                    if (File.Exists(dst)) File.Delete(dst);
                    File.Move(tmp, dst);
                }
                if (Usable(dst)) return dst;
                File.Delete(dst);
                return null;
            }
            catch (OperationCanceledException) { return null; }
            catch (HttpRequestException) { return null; }
            catch (IOException) { return null; }
        }

        private bool Usable(string f) { return IsVideo(f) || Size(f) != null; }

        private int[] Size(string f)
        {
            if (f == null) return null;
            int[] s;
            if (sizes.TryGetValue(f, out s)) return s;
            try
            {
                using (var fs = File.OpenRead(f))
                {
                    var d = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                    s = new[] { d.Frames[0].PixelWidth, d.Frames[0].PixelHeight };
                }
                sizes[f] = s;
                return s;
            }
            catch { return null; }
        }
    }
}

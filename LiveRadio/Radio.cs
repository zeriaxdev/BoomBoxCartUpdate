using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using BepInEx;
using Newtonsoft.Json;
using Photon.Pun;
using UnityEngine;
using UnityEngine.InputSystem;

namespace LiveRadio
{
    public class Station
    {
        public string name;
        public string url;
    }

    /// <summary>The stations you saved, in a small JSON file next to the mod's config. Edit it by hand if you like.</summary>
    public static class StationBook
    {
        public static List<Station> Items = new List<Station>();
        private static string path;

        private static readonly Station[] Defaults =
        {
            new Station { name = "Radio Paradise (MP3)", url = "https://stream.radioparadise.com/mp3-128" },
            new Station { name = "SomaFM Groove Salad", url = "https://somafm.com/groovesalad.pls" },
            new Station { name = "SomaFM Secret Agent", url = "https://somafm.com/secretagent.pls" },
            new Station { name = "SomaFM DEF CON Radio", url = "https://somafm.com/defcon.pls" },
        };

        public static void Load()
        {
            path = Path.Combine(Paths.ConfigPath, Plugin.Guid + ".stations.json");
            try
            {
                if (File.Exists(path))
                {
                    Items = JsonConvert.DeserializeObject<List<Station>>(File.ReadAllText(path)) ?? new List<Station>();
                    Items.RemoveAll(s => s == null || string.IsNullOrWhiteSpace(s.url));
                    return;
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Could not read the saved stations, starting with the defaults: " + e.Message); }

            Items = new List<Station>(Defaults);
            Save();
        }

        public static void Save()
        {
            try { File.WriteAllText(path, JsonConvert.SerializeObject(Items, Formatting.Indented)); }
            catch (Exception e) { Plugin.Log.LogWarning("Could not save the stations: " + e.Message); }
        }

        public static bool Has(string url) => Items.Exists(s => string.Equals(s.url, url, StringComparison.OrdinalIgnoreCase));

        public static void Add(string name, string url)
        {
            if (string.IsNullOrWhiteSpace(url) || Has(url)) return;
            Items.Add(new Station { name = string.IsNullOrWhiteSpace(name) ? NameFor(url) : name.Trim(), url = url });
            Save();
        }

        public static void Remove(Station station)
        {
            Items.Remove(station);
            Save();
        }

        public static string NameFor(string url)
        {
            foreach (var s in Items)
                if (string.Equals(s.url, url, StringComparison.OrdinalIgnoreCase)) return s.name;
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;
        }

        public static string Normalize(string url)
        {
            url = (url ?? "").Trim();
            if (url.Length > 0 && !url.Contains("://")) url = "https://" + url;
            return url;
        }

        /// <summary>A web link that is not aimed at this machine or the local network (every player's game will open it).</summary>
        public static bool IsValid(string url)
        {
            if (string.IsNullOrEmpty(url) || url.Length > 500) return false;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https")) return false;

            string host = uri.Host.ToLowerInvariant();
            if (host == "localhost" || host.EndsWith(".local") || host.EndsWith(".internal")) return false;
            if (IPAddress.TryParse(host, out var ip))
            {
                if (IPAddress.IsLoopback(ip)) return false;
                var b = ip.GetAddressBytes();
                if (b.Length == 4 && (b[0] == 10 || b[0] == 127 || b[0] == 0 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254))) return false;
                if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return false;
            }
            return true;
        }
    }

    /// <summary>
    /// One radio per cart. The station is shared through the host: a player asks, the host checks who may change it, then tells everyone who runs the mod.
    /// Each player's game then streams the link itself, so a live station is in step without any clock sync.
    /// </summary>
    public class Radio : MonoBehaviourPun
    {
        internal static readonly List<Radio> All = new List<Radio>();
        private static readonly Dictionary<int, string[]> remembered = new Dictionary<int, string[]>();
        internal static bool Muted;
        private static int lastMuteFrame = -1;

        public string Url { get; private set; } = "";
        public string Title { get; private set; } = "";
        public int Dj { get; private set; } = -1;
        public string Notice = "";
        public bool IsOn => Url.Length > 0;
        internal bool IsDj => Dj >= 0 && Dj == RadioNet.LocalActor;

        internal StreamPlayer Player;
        private string lastTrack = "";

        private void Awake()
        {
            All.Add(this);
            var audio = new GameObject("LiveRadioAudio");
            audio.transform.SetParent(transform, false);
            Player = audio.AddComponent<StreamPlayer>();
            Player.TrackChanged += OnTrack;
            try { RadioModel.Build(this); }
            catch (Exception e) { Plugin.Log.LogWarning("Could not add the radio model to the cart: " + e.Message); }   // the radio works without it
        }

        private void Start()
        {
            // the host starts last level's station again on the new cart; players who join later get it from RadioNet
            if (!Plugin.KeepPlayingNextLevel.Value || !PhotonNetwork.IsMasterClient) return;
            if (!remembered.TryGetValue(All.IndexOf(this), out var saved)) return;
            Broadcast(saved[0], saved[1], -1);
        }

        private void OnDestroy() => All.Remove(this);

        /// <summary>A new song: tell the player, but only if they can actually hear this radio, and not twice for one song.</summary>
        private void OnTrack(string title, string cover)
        {
            if (title == lastTrack) return;   // a reconnect repeats the title
            lastTrack = title;
            if (!Plugin.NowPlayingNotice.Value || Muted || Plugin.Volume.Value <= 0) return;

            Vector3 here = Camera.main != null ? Camera.main.transform.position : transform.position;
            if ((transform.position - here).sqrMagnitude > Plugin.Range.Value * Plugin.Range.Value) return;   // too far away to hear it
            NowPlaying.Show(title, cover, Title);
        }

        private void Update()
        {
            var keyboard = Keyboard.current;
            if (keyboard != null && keyboard[Plugin.MuteKey.Value].wasPressedThisFrame && lastMuteFrame != Time.frameCount)
            {
                lastMuteFrame = Time.frameCount;
                Muted = !Muted;
            }

            float level = Muted ? 0f : Mathf.Clamp(Plugin.Volume.Value, 0, 10) / 10f;
            Player.SetSound(level * 0.7f, Plugin.Range.Value);
        }

        internal static Radio Nearest()
        {
            Radio best = null;
            float bestDistance = float.MaxValue;
            Vector3 here = Camera.main != null ? Camera.main.transform.position : Vector3.zero;
            foreach (var radio in All)
            {
                if (radio == null) continue;
                float distance = (radio.transform.position - here).sqrMagnitude;
                if (distance < bestDistance) { bestDistance = distance; best = radio; }
            }
            return best;
        }

        // ---- what the page shows ----

        // short pieces for the page, so nothing runs off the edge

        internal string Headline()
        {
            if (!IsOn) return "<color=#9AA3B5>RADIO OFF</color>";
            switch (Player.State)
            {
                case RadioState.Live: return "<color=#5FD068>LIVE</color>";
                case RadioState.Looking:
                case RadioState.Connecting: return "<color=#F0B040>CONNECTING...</color>";
                case RadioState.Problem: return "<color=#E5604D>PROBLEM</color>";
                default: return "";
            }
        }

        /// <summary>The song now playing, when the station sends titles.</summary>
        internal string TrackLine() => IsOn && Player.Track.Length > 0 ? Shorten(Player.Track, 34) : "";

        internal string StationName() => IsOn ? Shorten(Title, 26) : "Pick a station below";

        /// <summary>What is wrong, or who the DJ is.</summary>
        internal string Detail()
        {
            if (!string.IsNullOrEmpty(Notice)) return Notice;
            if (IsOn && (Player.State == RadioState.Problem || Player.State == RadioState.Looking || Player.State == RadioState.Connecting) && !string.IsNullOrEmpty(Player.Message)) return Player.Message;
            switch (Plugin.Control.Value)
            {
                case ControlMode.Anyone: return "Anyone can change the station.";
                case ControlMode.HostOnly: return "Only the host can change the station.";
                default: return Dj >= 0 ? "DJ: " + DjName() + (IsDj ? " (you)" : "") : "No DJ yet. Start a station to be the DJ.";
            }
        }

        internal static string Shorten(string text, int length) => text.Length <= length ? text : text.Substring(0, length - 1).TrimEnd() + "...";

        /// <summary>Break text into lines of at most this many characters, at spaces.</summary>
        internal static List<string> Wrap(string text, int width)
        {
            var lines = new List<string>();
            string line = "";
            foreach (string word in (text ?? "").Split(' '))
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > width) { lines.Add(line); line = word; }
                else line = line.Length == 0 ? word : line + " " + word;
            }
            if (line.Length > 0) lines.Add(line);
            return lines;
        }

        private string DjName()
        {
            if (Dj < 0) return "";
            var player = PhotonNetwork.CurrentRoom?.GetPlayer(Dj);
            return player != null ? player.NickName : "someone";
        }

        // ---- asking for a change (any player) ----

        public void RequestPlay(string url, string title)
        {
            url = StationBook.Normalize(url);
            if (!StationBook.IsValid(url)) { Notice = "That is not a usable web link."; return; }
            if (string.IsNullOrWhiteSpace(title)) title = StationBook.NameFor(url);
            Notice = "";

            if (!RadioNet.Online) ApplyLocal(url, title, -1);
            else photonView.RPC(nameof(MasterPlay), RpcTarget.MasterClient, url, title);
        }

        public void RequestStop()
        {
            Notice = "";
            if (!RadioNet.Online) ApplyLocal("", "", -1);
            else photonView.RPC(nameof(MasterStop), RpcTarget.MasterClient);
        }

        public void RequestRelease()
        {
            if (!RadioNet.Online) return;
            photonView.RPC(nameof(MasterRelease), RpcTarget.MasterClient);
        }

        // ---- the host decides ----

        private bool Allowed(int actor)
        {
            int host = PhotonNetwork.MasterClient != null ? PhotonNetwork.MasterClient.ActorNumber : actor;
            switch (Plugin.Control.Value)
            {
                case ControlMode.Anyone: return true;
                case ControlMode.HostOnly: return actor == host;
                default:
                    return Dj < 0 || Dj == actor || actor == host || PhotonNetwork.CurrentRoom?.GetPlayer(Dj) == null;
            }
        }

        private void Broadcast(string url, string title, int dj)
        {
            if (RadioNet.Online) RadioNet.ToUsers(photonView, nameof(ApplyStation), url, title, dj);
            else ApplyLocal(url, title, dj);
        }

        [PunRPC]
        private void MasterPlay(string url, string title, PhotonMessageInfo info)
        {
            if (!PhotonNetwork.IsMasterClient || info.Sender == null) return;
            int actor = info.Sender.ActorNumber;
            title = (title ?? "").Trim();
            if (title.Length > 80) title = title.Substring(0, 80);
            if (!StationBook.IsValid(url)) return;

            if (!Allowed(actor))
            {
                RadioNet.ToPlayer(photonView, nameof(Denied), actor, DjName() + " is the DJ right now.");
                return;
            }
            Broadcast(url, title, Plugin.Control.Value == ControlMode.FirstDJ ? actor : -1);
        }

        [PunRPC]
        private void MasterStop(PhotonMessageInfo info)
        {
            if (!PhotonNetwork.IsMasterClient || info.Sender == null) return;
            if (!Allowed(info.Sender.ActorNumber))
            {
                RadioNet.ToPlayer(photonView, nameof(Denied), info.Sender.ActorNumber, DjName() + " is the DJ right now.");
                return;
            }
            Broadcast("", "", -1);
        }

        [PunRPC]
        private void MasterRelease(PhotonMessageInfo info)
        {
            if (!PhotonNetwork.IsMasterClient || info.Sender == null) return;
            if (Dj == info.Sender.ActorNumber) Broadcast(Url, Title, -1);
        }

        // ---- everyone applies what the host says ----

        [PunRPC]
        private void ApplyStation(string url, string title, int dj, PhotonMessageInfo info)
        {
            if (info.Sender != null && !info.Sender.IsMasterClient) return;   // only the host may set the station
            if (!string.IsNullOrEmpty(url) && !StationBook.IsValid(url)) return;
            ApplyLocal(url ?? "", title ?? "", dj);
        }

        [PunRPC]
        private void Denied(string text, PhotonMessageInfo info)
        {
            if (info.Sender != null && !info.Sender.IsMasterClient) return;
            Notice = text;
        }

        private void ApplyLocal(string url, string title, int dj)
        {
            bool changed = !string.Equals(url, Url, StringComparison.Ordinal);
            Url = url;
            Title = title;
            Dj = dj;
            Notice = "";

            if (changed)
            {
                lastTrack = "";
                if (url.Length == 0) Player.Stop();
                else Player.Play(url);
            }

            if (PhotonNetwork.IsMasterClient || !RadioNet.Online)
            {
                int index = All.IndexOf(this);
                if (index >= 0)
                {
                    if (url.Length == 0) remembered.Remove(index);
                    else remembered[index] = new[] { url, title };
                }
            }
        }

        // ---- called by RadioNet (host only) ----

        internal static void PushStateTo(int actor)
        {
            foreach (var radio in All)
                if (radio != null && radio.IsOn) RadioNet.ToPlayer(radio.photonView, nameof(ApplyStation), actor, radio.Url, radio.Title, radio.Dj);
        }

        internal static void DjLeft(int actor)
        {
            foreach (var radio in All)
                if (radio != null && radio.Dj == actor) radio.Broadcast(radio.Url, radio.Title, -1);
        }
    }

    /// <summary>
    /// The game's own radio model on the cart. It is copied from a prefab the game already has in memory (the museum boombox by default),
    /// keeping only meshes and materials, so it is pure decoration: no scripts, physics, lights or sound come along.
    /// </summary>
    internal static class RadioModel
    {
        private static readonly string[] Fallbacks = { "Valuable Museum Boombox", "Valuable Radio", "Valuable Manor Radio", "Shop Radio" };
        private static GameObject cachedPrefab;
        private static string cachedName;
        private static bool warned;

        private static GameObject FindPrefab()
        {
            string wanted = Plugin.ModelName.Value;
            if (cachedPrefab != null && cachedName == wanted) return cachedPrefab;

            var names = new List<string>();
            if (!string.IsNullOrWhiteSpace(wanted)) names.Add(wanted.Trim());
            names.AddRange(Fallbacks);

            var all = Resources.FindObjectsOfTypeAll<GameObject>();
            foreach (string name in names)
            {
                foreach (var candidate in all)
                {
                    if (candidate == null || candidate.name != name || candidate.scene.IsValid()) continue;   // a prefab asset, not an object in the scene
                    cachedPrefab = candidate;
                    cachedName = wanted;
                    Plugin.Log.LogInfo($"Cart radio model: \"{name}\"");
                    return candidate;
                }
            }

            if (!warned) { warned = true; Plugin.Log.LogWarning("The game's radio model is not loaded right now, so the carts get no radio model. The radio still works."); }
            return null;
        }

        internal static void Build(Radio radio)
        {
            if (Plugin.Model.Value == ModelSide.Off) return;
            var prefab = FindPrefab();
            if (prefab == null) return;

            var cart = radio.transform;
            var cartBounds = CartBounds(radio);
            if (cartBounds == null) return;
            Bounds local = cartBounds.Value;

            // the front of the cart is the end away from the handle
            Vector3 front = Vector3.forward;
            var grab = radio.GetComponent<PhysGrabCart>();
            Transform handle = grab != null ? (grab.handlePoint != null ? grab.handlePoint : grab.cartGrabPoint) : null;
            if (handle != null)
            {
                Vector3 away = local.center - cart.InverseTransformPoint(handle.position);
                away.y = 0f;
                if (away.sqrMagnitude > 0.0001f)
                    front = Mathf.Abs(away.x) > Mathf.Abs(away.z) ? new Vector3(Mathf.Sign(away.x), 0f, 0f) : new Vector3(0f, 0f, Mathf.Sign(away.z));
            }
            Vector3 right = Vector3.Cross(Vector3.up, front);
            Vector3 outward;
            switch (Plugin.Model.Value)
            {
                case ModelSide.Back: outward = -front; break;
                case ModelSide.Right: outward = right; break;
                case ModelSide.Left: outward = -right; break;
                default: outward = front; break;
            }

            var scale = cart.lossyScale;
            Vector3 inverse = new Vector3(1f / Mathf.Max(Mathf.Abs(scale.x), 0.0001f), 1f / Mathf.Max(Mathf.Abs(scale.y), 0.0001f), 1f / Mathf.Max(Mathf.Abs(scale.z), 0.0001f));
            float reach = Mathf.Abs(outward.x) * local.extents.x + Mathf.Abs(outward.z) * local.extents.z;

            var root = new GameObject("LiveRadioModel").transform;
            root.SetParent(cart, false);
            root.localPosition = new Vector3(local.center.x, Mathf.Lerp(local.min.y, local.max.y, Plugin.ModelHeight.Value), local.center.z) + outward * (reach + 0.004f * (Mathf.Abs(outward.x) * inverse.x + Mathf.Abs(outward.z) * inverse.z));
            root.localRotation = Quaternion.LookRotation(outward, Vector3.up);
            root.localScale = inverse;

            var copy = DecorationCopy(prefab);
            copy.transform.SetParent(root, false);
            copy.SetActive(true);

            // turn it so the speakers face outward (+Z), size it, and put its back flat against the wall
            var model = copy.transform;
            Bounds b = Measure(copy, root);
            bool depthIsX = b.size.x < b.size.z;
            Vector3 axis = depthIsX ? Vector3.right : Vector3.forward;
            Vector3 speakers = SpeakerCenter(copy, root, b.center);
            float side = Vector3.Dot(speakers - b.center, axis);
            Vector3 modelFront = axis * (side < -0.001f ? -1f : 1f);
            model.localRotation = Quaternion.FromToRotation(modelFront, Vector3.forward);

            b = Measure(copy, root);
            float k = 0.42f * Plugin.ModelSize.Value / Mathf.Max(b.size.x, 0.0001f);
            model.localScale *= k;

            b = Measure(copy, root);
            model.localPosition -= new Vector3(b.center.x, b.center.y, b.min.z);

            Plugin.Log.LogInfo($"Cart radio placed: front {front}, outward {outward}, at {root.localPosition:0.00} (cart local), model size {b.size:0.00}");
        }

        // ---- helpers ----

        private static Bounds? CartBounds(Radio radio)
        {
            Bounds? result = null;
            var cart = radio.transform;
            foreach (var renderer in radio.GetComponentsInChildren<MeshRenderer>())
            {
                // only what is really drawn counts: hidden parts and shadow-only parts would pull the middle of the cart somewhere else
                if (renderer.sharedMaterial == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                if (renderer.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly) continue;

                Bounds world = renderer.bounds;
                Vector3 size = world.size;
                Plugin.Log.LogInfo($"Cart part \"{renderer.name}\": centre {cart.InverseTransformPoint(world.center):0.00}, size {size:0.00}");
                for (int i = 0; i < 8; i++)
                {
                    var corner = world.center + Vector3.Scale(world.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var point = cart.InverseTransformPoint(corner);
                    if (result == null) result = new Bounds(point, Vector3.zero); else { var r = result.Value; r.Encapsulate(point); result = r; }
                }
            }
            if (result != null) Plugin.Log.LogInfo($"Cart bounds: centre {result.Value.center:0.00}, size {result.Value.size:0.00}");
            return result;
        }

        /// <summary>A copy of the prefab with everything but the drawing parts removed. Built inside an inactive holder so nothing starts running.</summary>
        private static GameObject DecorationCopy(GameObject prefab)
        {
            var holder = new GameObject("LiveRadioHolder");
            holder.SetActive(false);
            var copy = UnityEngine.Object.Instantiate(prefab, holder.transform);
            copy.name = "LiveRadioBoombox";

            // scripts first (they may depend on the other parts), then physics, then everything that is not a mesh
            foreach (var script in copy.GetComponentsInChildren<MonoBehaviour>(true)) if (script != null) UnityEngine.Object.DestroyImmediate(script);
            foreach (var part in copy.GetComponentsInChildren<Joint>(true)) if (part != null) UnityEngine.Object.DestroyImmediate(part);
            foreach (var part in copy.GetComponentsInChildren<Collider>(true)) if (part != null) UnityEngine.Object.DestroyImmediate(part);
            foreach (var part in copy.GetComponentsInChildren<Component>(true))
            {
                if (part == null || part is Transform || part is MeshFilter || part is MeshRenderer) continue;
                UnityEngine.Object.DestroyImmediate(part);
            }

            copy.transform.SetParent(null, false);
            UnityEngine.Object.Destroy(holder);
            copy.SetActive(false);
            return copy;
        }

        /// <summary>The model's size in the root's space, from each mesh's own bounds.</summary>
        private static Bounds Measure(GameObject copy, Transform space)
        {
            Bounds result = default;
            bool any = false;
            foreach (var filter in copy.GetComponentsInChildren<MeshFilter>())
            {
                if (filter.sharedMesh == null) continue;
                var renderer = filter.GetComponent<Renderer>();
                if (renderer == null || !renderer.enabled) continue;
                Bounds mesh = filter.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var corner = mesh.center + Vector3.Scale(mesh.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var point = space.InverseTransformPoint(filter.transform.TransformPoint(corner));
                    if (!any) { result = new Bounds(point, Vector3.zero); any = true; } else result.Encapsulate(point);
                }
            }
            return result;
        }

        private static Vector3 SpeakerCenter(GameObject copy, Transform space, Vector3 fallback)
        {
            Vector3 sum = Vector3.zero;
            int count = 0;
            foreach (var filter in copy.GetComponentsInChildren<MeshFilter>())
            {
                if (filter.sharedMesh == null || filter.name.IndexOf("speaker", StringComparison.OrdinalIgnoreCase) < 0) continue;
                sum += space.InverseTransformPoint(filter.transform.TransformPoint(filter.sharedMesh.bounds.center));
                count++;
            }
            return count > 0 ? sum / count : fallback;
        }
    }
}

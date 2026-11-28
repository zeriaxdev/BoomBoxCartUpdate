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
        private RadioModel model;

        private void Awake()
        {
            All.Add(this);
            var audio = new GameObject("LiveRadioAudio");
            audio.transform.SetParent(transform, false);
            Player = audio.AddComponent<StreamPlayer>();
            model = RadioModel.Build(this);
        }

        private void Start()
        {
            // the host starts last level's station again on the new cart; players who join later get it from RadioNet
            if (!Plugin.KeepPlayingNextLevel.Value || !PhotonNetwork.IsMasterClient) return;
            if (!remembered.TryGetValue(All.IndexOf(this), out var saved)) return;
            Broadcast(saved[0], saved[1], -1);
        }

        private void OnDestroy() => All.Remove(this);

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
            model?.Show(Player.State);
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

        internal string StatusLine()
        {
            if (!IsOn) return "<color=#9AA3B5>Radio is off</color>";
            switch (Player.State)
            {
                case RadioState.Live: return "<color=#5FD068>LIVE</color>  " + Title;
                case RadioState.Looking:
                case RadioState.Connecting: return "<color=#F0B040>" + Player.Message + "</color>  " + Title;
                case RadioState.Problem: return "<color=#E5604D>" + Player.Message + "</color>";
                default: return Title;
            }
        }

        internal string InfoLine()
        {
            if (!string.IsNullOrEmpty(Notice)) return "<color=#F0B040>" + Notice + "</color>";
            switch (Plugin.Control.Value)
            {
                case ControlMode.Anyone: return "Anyone can change the station";
                case ControlMode.HostOnly: return "Only the host can change the station";
                default: return Dj >= 0 ? "DJ: " + DjName() + (IsDj ? " (you)" : "") : "No DJ yet: the next station you start makes you the DJ";
            }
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

    /// <summary>A small radio on the side of the cart, built from simple shapes with the cart's own material so it renders on any graphics backend.</summary>
    internal class RadioModel
    {
        private readonly Material light;
        private RadioState shown = (RadioState)(-1);

        private RadioModel(Material light) { this.light = light; }

        internal static RadioModel Build(Radio radio)
        {
            if (Plugin.Model.Value == ModelSide.Off) return null;

            Material baseMaterial = null;
            Bounds local = default;
            bool any = false;
            var cart = radio.transform;
            foreach (var renderer in radio.GetComponentsInChildren<MeshRenderer>())
            {
                if (renderer.sharedMaterial == null) continue;
                if (baseMaterial == null) baseMaterial = renderer.sharedMaterial;
                Bounds world = renderer.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var corner = world.center + Vector3.Scale(world.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var point = cart.InverseTransformPoint(corner);
                    if (!any) { local = new Bounds(point, Vector3.zero); any = true; } else local.Encapsulate(point);
                }
            }
            if (!any || baseMaterial == null) return null;

            float size = Plugin.ModelSize.Value;
            var scale = cart.lossyScale;
            Vector3 inverse = new Vector3(1f / Mathf.Max(Mathf.Abs(scale.x), 0.0001f), 1f / Mathf.Max(Mathf.Abs(scale.y), 0.0001f), 1f / Mathf.Max(Mathf.Abs(scale.z), 0.0001f));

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

            // flush against that wall, facing outward
            float reach = Mathf.Abs(outward.x) * local.extents.x + Mathf.Abs(outward.z) * local.extents.z;
            float depth = (0.045f * size + 0.004f) * (Mathf.Abs(outward.x) * inverse.x + Mathf.Abs(outward.z) * inverse.z);

            var root = new GameObject("LiveRadioModel").transform;
            root.SetParent(cart, false);
            root.localPosition = new Vector3(local.center.x, Mathf.Lerp(local.min.y, local.max.y, Plugin.ModelHeight.Value), local.center.z) + outward * (reach + depth);
            root.localRotation = Quaternion.LookRotation(outward, Vector3.up);
            root.localScale = inverse * size;

            var body = new Color(0.17f, 0.19f, 0.23f);
            var dark = new Color(0.05f, 0.05f, 0.06f);
            var steel = new Color(0.72f, 0.75f, 0.8f);

            // a compact boombox: body, two speakers, a display strip, a carry handle and a status light
            Part(root, baseMaterial, PrimitiveType.Cube, new Vector3(0f, 0f, 0f), new Vector3(0.32f, 0.19f, 0.09f), Vector3.zero, body);
            Part(root, baseMaterial, PrimitiveType.Cylinder, new Vector3(-0.078f, -0.012f, 0.047f), new Vector3(0.105f, 0.004f, 0.105f), new Vector3(90f, 0f, 0f), dark);
            Part(root, baseMaterial, PrimitiveType.Cylinder, new Vector3(0.078f, -0.012f, 0.047f), new Vector3(0.105f, 0.004f, 0.105f), new Vector3(90f, 0f, 0f), dark);
            Part(root, baseMaterial, PrimitiveType.Cube, new Vector3(0f, 0.062f, 0.047f), new Vector3(0.18f, 0.02f, 0.004f), Vector3.zero, steel);
            Part(root, baseMaterial, PrimitiveType.Cube, new Vector3(0f, 0.112f, 0f), new Vector3(0.17f, 0.012f, 0.014f), Vector3.zero, steel);
            Part(root, baseMaterial, PrimitiveType.Cube, new Vector3(-0.085f, 0.1f, 0f), new Vector3(0.012f, 0.03f, 0.014f), Vector3.zero, steel);
            Part(root, baseMaterial, PrimitiveType.Cube, new Vector3(0.085f, 0.1f, 0f), new Vector3(0.012f, 0.03f, 0.014f), Vector3.zero, steel);
            var lightPart = Part(root, baseMaterial, PrimitiveType.Sphere, new Vector3(0.12f, 0.062f, 0.049f), new Vector3(0.024f, 0.024f, 0.01f), Vector3.zero, Color.gray);

            return new RadioModel(lightPart.GetComponent<Renderer>().material);
        }

        private static GameObject Part(Transform parent, Material baseMaterial, PrimitiveType type, Vector3 position, Vector3 size, Vector3 euler, Color color)
        {
            var part = GameObject.CreatePrimitive(type);
            var collider = part.GetComponent<Collider>();
            if (collider != null) UnityEngine.Object.Destroy(collider);   // decoration only: must not touch the cart's physics
            part.transform.SetParent(parent, false);
            part.transform.localPosition = position;
            part.transform.localScale = size;
            part.transform.localRotation = Quaternion.Euler(euler);

            var material = new Material(baseMaterial);
            Tint(material, color);
            part.GetComponent<Renderer>().material = material;
            return part;
        }

        private static void Tint(Material material, Color color)
        {
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        }

        internal void Show(RadioState state)
        {
            if (state == shown || light == null) return;
            shown = state;
            switch (state)
            {
                case RadioState.Live: Tint(light, new Color(0.25f, 0.95f, 0.4f)); break;
                case RadioState.Looking:
                case RadioState.Connecting: Tint(light, new Color(1f, 0.72f, 0.2f)); break;
                case RadioState.Problem: Tint(light, new Color(0.95f, 0.25f, 0.2f)); break;
                default: Tint(light, new Color(0.3f, 0.32f, 0.36f)); break;
            }
        }
    }
}

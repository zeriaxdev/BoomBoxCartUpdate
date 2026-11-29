using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Photon.Pun;
using UnityEngine;
using UnityEngine.InputSystem;

namespace LiveRadio
{
    /// <summary>Who may change the station while a radio is playing. The host's setting is the one that counts.</summary>
    public enum ControlMode
    {
        /// <summary>The first player to start a station becomes the DJ. Others wait until the DJ stops, lets go or leaves. The host can always take over.</summary>
        FirstDJ,
        /// <summary>Anyone can change the station at any time.</summary>
        Anyone,
        /// <summary>Only the host can change the station.</summary>
        HostOnly
    }

    /// <summary>Where the small radio sits on the cart. Front is the end away from the handle.</summary>
    public enum ModelSide { Front, Back, Left, Right, Off }

    [BepInPlugin(Guid, Name, Version)]
    [BepInDependency("nickklmao.menulib", BepInDependency.DependencyFlags.HardDependency)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "zeriaxdev.LiveRadio";
        public const string Name = "Live Radio";
        public const string Version = "0.1.2";

        internal static Plugin Instance;
        internal static ManualLogSource Log;

        internal static ConfigEntry<Key> OpenKey, MuteKey;
        internal static ConfigEntry<ControlMode> Control;
        internal static ConfigEntry<bool> KeepPlayingNextLevel;
        internal static ConfigEntry<int> Volume;
        internal static ConfigEntry<float> Range;
        internal static ConfigEntry<ModelSide> Model;
        internal static ConfigEntry<float> ModelHeight, ModelSize;
        internal static ConfigEntry<string> ModelName;
        internal static ConfigEntry<bool> NowPlayingNotice, ShowCover;
        internal static ConfigEntry<ToastPosition> NoticePosition;
        internal static ConfigEntry<float> NoticeSeconds;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            OpenKey = Config.Bind("Controls", "OpenKey", Key.Y, "Hold a cart and press this key to open the radio page. The pause menu has a Radio button too.");
            MuteKey = Config.Bind("Controls", "MuteKey", Key.F7, "Mute or unmute the radio for yourself.");

            Control = Config.Bind("Sharing", "WhoCanChangeTheLink", ControlMode.FirstDJ,
                "FirstDJ: the first player to start a station is the DJ; others wait until the DJ stops, lets go or leaves (the host can always take over). Anyone: everyone can change it. HostOnly: only the host. The host's setting is the one that counts.");
            KeepPlayingNextLevel = Config.Bind("Sharing", "KeepPlayingNextLevel", true, "Start the same station again on the carts of the next level (the host decides).");

            Volume = Config.Bind("Sound", "Volume", 4, new ConfigDescription("Your own radio volume, 0 to 10. Only you hear this change.", new AcceptableValueRange<int>(0, 10)));
            Range = Config.Bind("Sound", "HearingRange", 24f, new ConfigDescription("How far away the radio can be heard, in metres.", new AcceptableValueRange<float>(6f, 80f)));

            Model = Config.Bind("Look", "RadioOnCart", ModelSide.Front, "Where the radio sits on the cart: Front (away from the handle), Back, Left, Right, or Off.");
            ModelHeight = Config.Bind("Look", "RadioHeight", 0.5f, new ConfigDescription("How high on the cart the radio sits: 0 low, 1 high.", new AcceptableValueRange<float>(0f, 1f)));
            ModelSize = Config.Bind("Look", "RadioSize", 1f, new ConfigDescription("Size of the cart radio, 1 is a normal boombox.", new AcceptableValueRange<float>(0.4f, 2f)));
            ModelName = Config.Bind("Look", "RadioModel", "Valuable Museum Boombox", "Which of the game's own radios to show: Valuable Museum Boombox, Valuable Radio, Valuable Manor Radio or Shop Radio. Needs a new level to change.");

            NowPlayingNotice = Config.Bind("Notice", "NowPlayingNotice", true, "Show a small notice on screen when a new song starts. Only works for stations that send song titles.");
            NoticePosition = Config.Bind("Notice", "NoticePosition", ToastPosition.TopLeft, "Where the notice appears: TopLeft (under your health and stamina), TopRight, TopCenter or BottomLeft.");
            NoticeSeconds = Config.Bind("Notice", "NoticeSeconds", 6f, new ConfigDescription("How long the notice stays on screen, in seconds.", new AcceptableValueRange<float>(2f, 15f)));
            ShowCover = Config.Bind("Notice", "ShowCoverPicture", true, "Show the cover picture when the station gives a link to one. The picture is loaded from the address the station supplies. Off shows only the spinning disc.");

            StationBook.Load();
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
            RadioMenu.Register();

            Log.LogInfo($"{Name} {Version} loaded.");
        }
    }

    // A cart gets a radio when it appears (not in the shop).
    [HarmonyPatch(typeof(PhysGrabCart), "Start")]
    internal static class CartStartPatch
    {
        private static void Postfix(PhysGrabCart __instance)
        {
            if (!RadioNet.Enabled) return;
            if (RunManager.instance != null && RunManager.instance.levelShop.Contains(RunManager.instance.levelCurrent)) return;
            if (__instance.GetComponent<Radio>() != null) return;

            __instance.gameObject.AddComponent<Radio>();
            __instance.GetComponent<PhotonView>()?.RefreshRpcMonoBehaviourCache();   // the view was set up before our component existed
        }
    }

    // Each level (re)starts the check of who in the room runs the same version of this mod.
    [HarmonyPatch(typeof(LevelGenerator), "Start")]
    internal static class LevelStartPatch
    {
        private static void Postfix(LevelGenerator __instance) => RadioNet.OnLevelStart(__instance.gameObject);
    }

    // Hold a cart and press the key: open the radio page for that cart.
    [HarmonyPatch(typeof(PlayerController), "Update")]
    internal static class OpenKeyPatch
    {
        private static void Postfix(PlayerController __instance)
        {
            if (!RadioNet.Enabled || __instance.physGrabObject == null) return;
            var keyboard = Keyboard.current;
            if (keyboard == null || !keyboard[Plugin.OpenKey.Value].wasPressedThisFrame) return;

            var radio = __instance.physGrabObject.GetComponent<Radio>();
            if (radio != null) RadioMenu.Open(radio, fromHotkey: true);
        }
    }
}

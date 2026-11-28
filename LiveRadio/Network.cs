using System.Collections.Generic;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LiveRadio
{
    /// <summary>
    /// Keeps track of which players in the room run the same version of this mod (only they get radio messages), the way the original
    /// BoomboxCartUpgrade did: the host asks at the start of every level, each player answers with their version, the host shares the list.
    /// In a true single-player game there is no network and everything is applied locally.
    /// </summary>
    public class RadioNet : MonoBehaviourPunCallbacks
    {
        internal static RadioNet Instance;

        /// <summary>False when the host runs a different version: then this mod stays out of the way for this client.</summary>
        internal static bool Enabled = true;

        internal static bool Online => PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode;
        internal static int LocalActor => Online ? PhotonNetwork.LocalPlayer.ActorNumber : 0;

        private readonly List<int> users = new List<int>();

        internal static void OnLevelStart(GameObject levelGenerator)
        {
            if (levelGenerator == null) return;
            if (Instance == null)
            {
                Instance = levelGenerator.AddComponent<RadioNet>();
                Instance.photonView?.RefreshRpcMonoBehaviourCache();
            }

            Instance.users.Clear();
            Enabled = true;
            if (!Online) return;

            if (PhotonNetwork.IsMasterClient)
            {
                Instance.photonView?.RPC(nameof(Hello), RpcTarget.Others, Plugin.Version);
                Instance.AddUser(PhotonNetwork.LocalPlayer.ActorNumber);
            }
        }

        // ---- sending to the players who run the mod ----

        internal static void ToUsers(PhotonView view, string method, params object[] args)
        {
            if (view == null || Instance == null || PhotonNetwork.CurrentRoom == null) return;
            foreach (var player in PhotonNetwork.CurrentRoom.Players.Values)
                if (Instance.users.Contains(player.ActorNumber)) view.RPC(method, player, args);
        }

        internal static void ToPlayer(PhotonView view, string method, int actor, params object[] args)
        {
            if (view == null || Instance == null || PhotonNetwork.CurrentRoom == null || !Instance.users.Contains(actor)) return;
            var player = PhotonNetwork.CurrentRoom.GetPlayer(actor);
            if (player != null) view.RPC(method, player, args);
        }

        // ---- the version handshake ----

        private void AddUser(int actor)
        {
            if (users.Contains(actor)) return;
            users.Add(actor);
            if (!PhotonNetwork.IsMasterClient) return;

            photonView?.RPC(nameof(UpdateUsers), RpcTarget.Others, users.ToArray());
            Radio.PushStateTo(actor);   // a player who just joined gets what is playing now
        }

        private void RemoveUser(int actor)
        {
            if (!users.Remove(actor) || !PhotonNetwork.IsMasterClient) return;
            photonView?.RPC(nameof(UpdateUsers), RpcTarget.Others, users.ToArray());
        }

        [PunRPC]
        private void Hello(string version, PhotonMessageInfo info)
        {
            if (info.Sender == null) return;

            if (PhotonNetwork.IsMasterClient)
            {
                // an answer from a player: trust who Photon says sent it, not a number they claim
                if (version == Plugin.Version) AddUser(info.Sender.ActorNumber); else RemoveUser(info.Sender.ActorNumber);
                return;
            }

            if (!info.Sender.IsMasterClient) return;   // only the host starts the check
            Enabled = version == Plugin.Version;
            Plugin.Log.LogInfo($"Radio {(Enabled ? "on" : "off")}: host runs {version}, this game runs {Plugin.Version}.");
            photonView?.RPC(nameof(Hello), RpcTarget.MasterClient, Plugin.Version);
        }

        [PunRPC]
        private void UpdateUsers(int[] list, PhotonMessageInfo info)
        {
            if (PhotonNetwork.IsMasterClient || info.Sender == null || !info.Sender.IsMasterClient) return;
            users.Clear();
            users.AddRange(list);
        }

        public override void OnPlayerLeftRoom(Player otherPlayer)
        {
            base.OnPlayerLeftRoom(otherPlayer);
            RemoveUser(otherPlayer.ActorNumber);
            if (PhotonNetwork.IsMasterClient) Radio.DjLeft(otherPlayer.ActorNumber);
        }
    }
}

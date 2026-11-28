# Live Radio

Put an internet radio on your cart. Paste a stream, `.m3u` or `.pls` link, and everyone in the lobby with the mod hears the same station from the cart. No downloading, no YouTube tools, so it also works on **macOS** native ports.

## How to use

1. Grab a cart and press **Y**, or open the pause menu and press **Radio**.
2. Press **Paste a link...** and enter a link, or **Play the link in my clipboard**, or pick one of your **saved stations**.
3. The cart's radio starts for everyone who runs the mod. A small radio on the side of the cart has a light: green is live, amber is connecting, red is a problem.

The radio page also has **Stop the radio**, **Let someone else DJ**, a **Volume** slider (only you hear that), **Mute for me** (or press **F7**), **Save this station for me**, **Copy the link**, and a switch to remove saved stations.

## Who changes the station

`Sharing > WhoCanChangeTheLink` (the host's setting counts):

| Mode | What happens |
|---|---|
| **FirstDJ** (default) | The first player to start a station is the DJ. Nobody else can change it until the DJ stops, presses *Let someone else DJ*, or leaves. The host can always take over. |
| **Anyone** | Everyone can change it any time. |
| **HostOnly** | Only the host can. |

Everyone can press **Save this station for me** on what is playing, so good links spread without copying them by hand. Your saved stations live in `BepInEx/config/zeriaxdev.LiveRadio.stations.json`; edit it by hand if you like. A late joiner hears the current station right away, and with `KeepPlayingNextLevel` the station carries on to the next level.

## What links work

- **MP3 and Ogg Vorbis streams**, for example `https://stream.radioparadise.com/mp3-128`.
- **`.m3u` and `.pls` playlists**: the first playable stream inside is used, and AAC entries are skipped.
- **Not supported:** AAC streams and HLS (`.m3u8`). The game's Unity cannot decode them; the radio tells you when a link is one of those. Most stations offer an MP3 stream.
- Plain `http://` links are retried as `https://` if the game refuses them.

## Settings

All in the mod list (REPOConfig) or `BepInEx/config/zeriaxdev.LiveRadio.cfg`: keys, who may change the link, volume (0 to 10), hearing range in metres, where the small radio sits on the cart (front, back, left, right or off), how high and how big, and whether the station carries on in the next level.

## Good to know

- **Everyone needs the same version** of this mod to hear the radio. Players without it can still play; they just hear nothing.
- **Privacy:** each player's game connects to the station's server, so the station can see everyone's IP address, like any radio stream. Only play links you trust, or set the mode to *HostOnly*. Links that point at your own computer or local network are refused.
- Works in single-player too (it plays only for you).
- The radio is built from simple shapes and the cart's own material. If it sits in the wrong place on a cart, change `RadioOnCart`, `RadioHeight` and `RadioSize`.

## Requirements

BepInExPack and **MenuLib** (the game-style menu library, also used by REPOConfig).

## Credits

Based on [BoomboxCartUpgrade](https://github.com/Doppelclick/BoomBoxCartUpdate) by Doppelclick, MIT licensed: the idea, the cart attachment and the player check come from there. The song downloader, queue and visuals were replaced by live-stream playback, the DJ rules and a MenuLib page. Source: [zeriaxdev/BoomBoxCartUpdate](https://github.com/zeriaxdev/BoomBoxCartUpdate), branch `radio-streams`.

This mod is not affiliated with the game's developers.

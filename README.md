# Live Radio

Put an internet radio on your cart. Paste a stream, `.m3u` or `.pls` link, and everyone in the lobby with the mod hears the same station from the cart. No downloading, no YouTube tools, so it also works on **macOS** native ports.

## How to use

1. Grab a cart and press **Y**, or open the pause menu and press **Radio**.
2. Press **Paste a link...** and enter a link, or **Play the link in my clipboard**, or pick one of your **saved stations**.
3. The cart's radio starts for everyone who runs the mod. The game's own boombox sits on the front of the cart while it plays.

The radio page also has **Stop the radio**, **Let someone else DJ**, a **Volume** slider (only you hear that), **Mute for me** (or press **F7**), **Save this station for me**, **Copy the link**, and a switch to remove saved stations.

## Now playing

When a new song starts on a station that sends song titles, a small notice slides in under your health and stamina, like a game toast: a square cover picture (or a spinning record) on the left, the song in big letters and the artist under it. Names that are too long scroll sideways. It shows only for a radio you can actually hear, only when the song changes, and fades after a few seconds. The current song is also on the radio page. Some stations, such as Radio Paradise, send titles and covers; others send none, and then nothing appears.

Settings under `Notice`: on or off, position (TopLeft, TopRight, TopCenter, BottomLeft), seconds, and whether to show the cover picture. The picture is loaded from the address the station supplies, so that image server sees your IP address; turn `ShowCoverPicture` off to keep only the spinning disc.

## Who changes the station

`Sharing > WhoCanChangeTheLink` (the host's setting counts):

| Mode | What happens |
|---|---|
| **FirstDJ** (default) | The first player to start a station is the DJ. Nobody else can change it until the DJ stops, presses *Let someone else DJ*, or leaves. The host can always take over. |
| **Anyone** | Everyone can change it any time. |
| **HostOnly** | Only the host can. |

Everyone can press **Save this station for me** on what is playing, so good links spread without copying them by hand. Your saved stations live in `BepInEx/config/zeriaxdev.LiveRadio.stations.json`; edit it by hand if you like. A late joiner hears the current station right away, and with `KeepPlayingNextLevel` the station carries on to the next level.

## What links work

- **MP3 streams**, for example `https://stream.radioparadise.com/mp3-128` or `https://stream.radiohelsinki.fi/`.
- **HLS streams (`.m3u8`)**, for example Yle's `https://yleradiolive5.akamaized.net/hls/live/20000872/yleklassinen/master.m3u8`. The radio reads the playlist, picks the 128 kbps audio version and plays the chunks one after another. This works for the common kind (MPEG transport stream chunks with AAC or MP3 audio).
- **`.m3u` and `.pls` playlists**: the first playable stream inside is used.
- **Not supported:** a bare AAC stream (not inside HLS), Ogg streams, encrypted HLS, and HLS with MP4 chunks (`.m4s`). The radio tells you when a link is one of those.
- The game does not allow plain `http://` links, so an `http://` link is tried as `https://` first. Stations that only offer plain http cannot be played.
- MP3 is decoded by [NLayer](https://github.com/naudio/NLayer) and AAC by [SharpJaad](https://github.com/jimm98y/SharpJaad), both built into the mod, because the game's own audio loader cannot play live streams. Song titles and cover pictures need the station to send them; HLS streams usually do not.

## Settings

All in the mod list (REPOConfig) or `BepInEx/config/zeriaxdev.LiveRadio.cfg`: keys, who may change the link, volume (0 to 10), hearing range in metres, where the radio sits on the cart (front, back, left, right or off), how high, how big, and which of the game's own radios to show, and whether the station carries on in the next level.

## Good to know

- **Everyone needs the same version** of this mod to hear the radio. Players without it can still play; they just hear nothing.
- **Privacy:** each player's game connects to the station's server, so the station can see everyone's IP address, like any radio stream. Only play links you trust, or set the mode to *HostOnly*. Links that point at your own computer or local network are refused.
- Works in single-player too (it plays only for you).
- The cart's radio is a copy of the game's own boombox (only the look: no scripts, physics or sound come with it). If it sits in the wrong place, change `RadioOnCart`, `RadioHeight` and `RadioSize`; `RadioModel` picks another of the game's radios.

## Requirements

BepInExPack and **MenuLib** (the game-style menu library, also used by REPOConfig).

## Credits

Based on [BoomboxCartUpgrade](https://github.com/Doppelclick/BoomBoxCartUpdate) by Doppelclick, MIT licensed: the idea, the cart attachment and the player check come from there. The song downloader, queue and visuals were replaced by live-stream playback, the DJ rules and a MenuLib page. MP3 decoding uses [NLayer](https://github.com/naudio/NLayer) (MIT, copyright 2018 Mark Heath, Andrew Ward and contributors) and AAC decoding uses [SharpJaad](https://github.com/jimm98y/SharpJaad) (MIT, copyright 2023 Lukas Volf, a C# port of the JAAD decoder), both bundled as source; their licenses are in `LICENSE-NLayer.txt` and `LICENSE-SharpJaad.txt`. Source: [zeriaxdev/BoomBoxCartUpdate](https://github.com/zeriaxdev/BoomBoxCartUpdate), branch `radio-streams`.

This mod is not affiliated with the game's developers.

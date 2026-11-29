# Changelog

## 0.1.2
- A "now playing" notice when a new song starts: spinning record or the station's cover picture, artist and title, only for a radio you can hear and only on a new song. The current song shows on the radio page too. Settings under `Notice`.
- Song titles come from the station's own metadata (ICY), which is now removed from the audio before decoding. Checked on real Radio Paradise audio outside the game.

## 0.1.1
- Live stations now play: the radio collects the stream itself and decodes MP3 with NLayer, instead of relying on the game's audio loader, which cannot play endless live streams. Checked on the real bytes of an MP3 station outside the game; not yet heard in the game.
- The cart radio is now the game's own boombox, on the front of the cart; `RadioModel` and `RadioSize` settings. The block model and its light are gone.
- The radio page opens in the centre, hides the pause menu behind it, and uses short lines so nothing is cut off.
- Ogg streams are not supported for now (MP3 only).

## 0.1.0
First version, a rework of BoomboxCartUpgrade 1.3.5 (MIT) into a live radio.
- Play MP3 and Ogg streams and `.m3u` / `.pls` playlists straight from the internet; no yt-dlp or ffmpeg, so it runs on macOS.
- The host decides who may change the station: first DJ, anyone, or host only.
- Saved stations (a JSON file), save what is playing, copy the link.
- The radio page uses MenuLib so it looks like the game's own menus; a Radio button in the pause menu, or hold a cart and press Y.
- Per-player volume 0 to 10, mute key, hearing range.
- A small radio on the side of the cart with a status light.
- Late joiners hear the current station; the station can carry on in the next level.
- Not yet tested in the game: everything above was written and compiled, not played.

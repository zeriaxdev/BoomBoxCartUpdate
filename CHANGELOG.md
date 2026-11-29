# Changelog

## 0.1.6
- HLS (`.m3u8`) streams now play: the radio reads the master and media playlists, picks a 128 kbps audio-only version, downloads the chunks one after another (about 14 seconds ahead at most), takes the audio out of the MPEG transport stream and decodes AAC (SharpJaad) or MP3. Checked outside the game on the real Yle Klassinen stream: 24.0 s of sound from 24.0 s of chunks, 48 kHz stereo.
- Not supported yet: encrypted HLS and HLS with MP4 chunks.

## 0.1.5
- The cart radio now ignores hidden and shadow-only parts when it measures the cart, and the log lists every part it measured and where the radio was placed (lines starting with "Cart part", "Cart bounds" and "Cart radio placed"), to find out why it can end up in the wrong place.

## 0.1.4
- The now-playing notice is redrawn like a game toast: a square cover picture (or the spinning record) on the left, the song in big letters and the artist under it ("Artist - Song" is split; a title without a dash shows the station name instead). Names that are too long scroll sideways.
- Its texts are copies of texts the game's own HUD draws, so the font, material and screen effects are the HUD's. This is meant to fix the missing text seen in 0.1.2.

## 0.1.3
- Fix: a plain `http://` link made the radio hang on "Connecting" for ever, because the game refuses plain http by throwing an error that ended the radio's work silently. Any error now shows as a problem on the page, and an `http://` link is tried as `https://` first.
- The now-playing notice is part of the game's own HUD: it sits in the HUD canvas, uses the HUD's font and material (so it gets the same screen effects as health and stamina) and hides with the HUD.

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

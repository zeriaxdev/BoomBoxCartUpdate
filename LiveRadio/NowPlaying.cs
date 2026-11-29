using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using TMPro;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace LiveRadio
{
    public enum ToastPosition { TopLeft, TopRight, TopCenter, BottomLeft }

    /// <summary>
    /// A "now playing" notice for when the station announces a new song, in the style of a game toast: a square cover picture (or a
    /// spinning record) on the left, the song in big letters and the artist under it. Long names scroll sideways. It lives inside the
    /// game's own HUD canvas and its texts are copies of the HUD's own, so it gets the same look and screen effects as health and stamina.
    /// </summary>
    internal sealed class NowPlaying : MonoBehaviour
    {
        private const float DesignHeight = 1080f;     // sizes below are for a screen 1080 units high; they are scaled to the HUD canvas
        private const float PanelWidth = 440f, PanelHeight = 86f, Slot = 70f, TextLeft = 92f, TextWidth = 332f;
        private const float ScrollSpeed = 48f, PauseStart = 1.3f, PauseEnd = 1.0f;

        private static NowPlaying instance;

        /// <summary>One line of text in a clipping window; if it is wider than the window it scrolls.</summary>
        private sealed class Line
        {
            public RectTransform window;
            public TextMeshProUGUI text;
            public float overflow;
            public float height;
        }

        private CanvasGroup holderGroup, group;
        private RectTransform holder, panel, disc;
        private RawImage discImage, coverImage;
        private TextMeshProUGUI header;
        private readonly Line song = new Line(), artist = new Line();
        private Texture2D discTexture, coverTexture;
        private Coroutine routine, coverRoutine;
        private string current = "";
        private float unit = 1f, startedAt;

        internal static void Show(string title, string coverUrl, string station)
        {
            if (instance == null)
            {
                var hud = HUDCanvas.instance;
                if (hud == null) return;   // no HUD (for example in a menu): nothing to show it on

                var canvas = hud.GetComponentInParent<Canvas>() ?? hud.GetComponentInChildren<Canvas>();
                Transform parent = canvas != null ? canvas.rootCanvas.transform : hud.transform;

                var host = new GameObject("LiveRadioHud", typeof(RectTransform));
                var rect = (RectTransform)host.transform;
                rect.SetParent(parent, false);
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.offsetMin = rect.offsetMax = Vector2.zero;
                rect.localScale = Vector3.one;
                instance = host.AddComponent<NowPlaying>();
                instance.Build(rect);
            }
            instance.Display(title, coverUrl, station);
        }

        // ---- building the panel ----

        private void Build(RectTransform root)
        {
            holder = root;
            holderGroup = gameObject.AddComponent<CanvasGroup>();
            holderGroup.blocksRaycasts = false;
            holderGroup.interactable = false;

            panel = NewRect("Panel", holder);
            panel.sizeDelta = new Vector2(PanelWidth, PanelHeight);
            group = panel.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0f;

            var back = NewRect("Back", panel);
            back.anchorMin = Vector2.zero; back.anchorMax = Vector2.one; back.offsetMin = back.offsetMax = Vector2.zero;
            Paint(back, new Color(0.04f, 0.045f, 0.06f, 0.72f));

            var accent = NewRect("Accent", panel);
            accent.anchorMin = new Vector2(0f, 0f); accent.anchorMax = new Vector2(0f, 1f); accent.pivot = new Vector2(0f, 0.5f);
            accent.offsetMin = new Vector2(0f, 0f); accent.offsetMax = new Vector2(3f, 0f);
            Paint(accent, new Color(1f, 0.5f, 0.1f, 1f));

            // the square on the left: a spinning record, or the cover picture
            float pad = (PanelHeight - Slot) / 2f;
            disc = NewRect("Disc", panel);
            disc.pivot = new Vector2(0.5f, 0.5f);
            disc.sizeDelta = new Vector2(Slot - 8f, Slot - 8f);
            disc.anchoredPosition = new Vector2(10f + Slot / 2f, -(pad + Slot / 2f));
            discTexture = MakeDisc();
            discImage = disc.gameObject.AddComponent<RawImage>();
            discImage.texture = discTexture;
            discImage.raycastTarget = false;

            var cover = NewRect("Cover", panel);
            Place(cover, 10f, pad, Slot, Slot);
            coverImage = cover.gameObject.AddComponent<RawImage>();
            coverImage.raycastTarget = false;
            coverImage.gameObject.SetActive(false);

            // texts: copies of the game's own HUD text, so the font, material and effects match
            TextMeshProUGUI template = HudTemplate(out TMP_FontAsset fallbackFont);
            header = MakeText("Header", panel, template, fallbackFont, 14f, new Color(1f, 0.5f, 0.1f), TextLeft, 8f, TextWidth, 18f);
            header.text = "NOW PLAYING";
            MakeLine(song, "Song", template, fallbackFont, 29f, new Color(0.96f, 0.96f, 0.92f), TextLeft, 25f, 36f);
            MakeLine(artist, "Artist", template, fallbackFont, 20f, new Color(0.72f, 0.75f, 0.8f), TextLeft, 58f, 24f);

            unit = holder.rect.height > 1f ? holder.rect.height / DesignHeight : 1f;
            panel.localScale = Vector3.one * unit;
            Plugin.Log.LogInfo($"Radio notice: HUD canvas {holder.rect.width:0}x{holder.rect.height:0}, scale {unit:0.00}, texts copied from {(template != null ? template.name : "(none, default font)")}");
        }

        private static RectTransform NewRect(string name, Transform parent)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            return rect;
        }

        private static void Place(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
        }

        private static void Paint(RectTransform rect, Color color)
        {
            var image = rect.gameObject.AddComponent<RawImage>();
            image.texture = Texture2D.whiteTexture;
            image.color = color;
            image.raycastTarget = false;
        }

        /// <summary>A text for the notice: a copy of a text the game's HUD already draws (so it renders exactly like the HUD), or a plain one as a fallback.</summary>
        private static TextMeshProUGUI MakeText(string name, Transform parent, TextMeshProUGUI template, TMP_FontAsset fallbackFont, float size, Color color, float x, float y, float width, float height)
        {
            TextMeshProUGUI text;
            if (template != null)
            {
                var copy = UnityEngine.Object.Instantiate(template.gameObject, parent, false);
                copy.name = name;
                copy.SetActive(true);
                foreach (Transform child in copy.transform) UnityEngine.Object.Destroy(child.gameObject);
                foreach (var script in copy.GetComponents<MonoBehaviour>()) if (!(script is TextMeshProUGUI)) UnityEngine.Object.Destroy(script);
                text = copy.GetComponent<TextMeshProUGUI>();
            }
            else
            {
                var rect = NewRect(name, parent);
                text = rect.gameObject.AddComponent<TextMeshProUGUI>();
                if (fallbackFont != null) text.font = fallbackFont;
            }

            var r = text.rectTransform;
            r.SetParent(parent, false);
            r.anchorMin = r.anchorMax = new Vector2(0f, 1f);
            r.pivot = new Vector2(0f, 1f);
            r.localScale = Vector3.one;
            Place(r, x, y, width, height);

            text.enableAutoSizing = false;
            text.fontSize = size;
            text.color = color;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.overflowMode = TextOverflowModes.Overflow;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.margin = Vector4.zero;
            text.raycastTarget = false;
            return text;
        }

        private void MakeLine(Line line, string name, TextMeshProUGUI template, TMP_FontAsset fallbackFont, float size, Color color, float x, float y, float height)
        {
            line.height = height;
            line.window = NewRect(name + " window", panel);
            Place(line.window, x, y, TextWidth, height);
            line.window.gameObject.AddComponent<RectMask2D>();
            line.text = MakeText(name, line.window, template, fallbackFont, size, color, 0f, 0f, 2400f, height);
        }

        /// <summary>The game HUD text to copy: one that shows letters if possible (so the font has them), otherwise the most common.</summary>
        private static TextMeshProUGUI HudTemplate(out TMP_FontAsset fallbackFont)
        {
            fallbackFont = TMP_Settings.defaultFontAsset;
            try
            {
                TextMeshProUGUI withLetters = null, common = null;
                var counts = new Dictionary<TMP_FontAsset, int>();
                var first = new Dictionary<TMP_FontAsset, TextMeshProUGUI>();
                foreach (var ui in UnityEngine.Object.FindObjectsOfType<SemiUI>())
                {
                    var text = ui != null ? ui.uiText : null;
                    if (text == null || text.font == null) continue;
                    if (withLetters == null && Regex.IsMatch(text.text ?? "", "[A-Za-z]{3,}")) withLetters = text;
                    counts.TryGetValue(text.font, out int n);
                    counts[text.font] = n + 1;
                    if (!first.ContainsKey(text.font)) first[text.font] = text;
                }
                int most = 0;
                foreach (var pair in counts) if (pair.Value > most) { most = pair.Value; common = first[pair.Key]; }
                var pick = withLetters ?? common;
                if (pick != null) { Plugin.Log.LogInfo($"Radio notice copies the HUD text \"{pick.name}\" (font {pick.font.name})"); return pick; }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Could not read the game's HUD texts: " + e.Message); }
            return null;
        }

        /// <summary>A vinyl record: dark grooves, an orange label and two glints, so the spin can be seen.</summary>
        private static Texture2D MakeDisc()
        {
            const int size = 128;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
            var pixels = new Color32[size * size];
            float c = (size - 1) / 2f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - c, dy = y - c, r = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.Clamp01(62.5f - r);
                    Color color;
                    if (r < 3f) color = new Color(0.02f, 0.02f, 0.03f);
                    else if (r < 21f) color = Color.Lerp(new Color(1f, 0.52f, 0.08f), new Color(0.95f, 0.4f, 0.05f), r / 21f);
                    else
                    {
                        float groove = ((int)(r * 1.7f) & 1) == 0 ? 0.075f : 0.115f;
                        color = new Color(groove, groove, groove + 0.01f);
                        float angle = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
                        float glint = Mathf.Max(Mathf.Clamp01(1f - Mathf.Abs(Mathf.DeltaAngle(angle, 40f)) / 22f), Mathf.Clamp01(1f - Mathf.Abs(Mathf.DeltaAngle(angle, 220f)) / 22f));
                        color += new Color(1f, 1f, 1f) * glint * 0.2f;
                    }
                    pixels[y * size + x] = new Color(color.r, color.g, color.b, alpha);
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply();
            return texture;
        }

        // ---- showing a song ----

        /// <summary>"Artist - Song" becomes the song (big) and the artist (small); a title without a dash shows the station under it.</summary>
        private static void Split(string title, string station, out string big, out string small)
        {
            int dash = title.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0 && dash < title.Length - 3) { small = title.Substring(0, dash).Trim(); big = title.Substring(dash + 3).Trim(); }
            else { big = title.Trim(); small = station ?? ""; }
        }

        private void Display(string title, string coverUrl, string station)
        {
            current = title;
            Split(title, station, out string big, out string small);
            SetLine(song, big);
            SetLine(artist, small);
            artist.window.gameObject.SetActive(small.Length > 0);
            Corner(Plugin.NoticePosition.Value);

            // the record until a cover arrives
            discImage.gameObject.SetActive(true);
            coverImage.gameObject.SetActive(false);
            if (coverRoutine != null) StopCoroutine(coverRoutine);
            if (Plugin.ShowCover.Value && !string.IsNullOrWhiteSpace(coverUrl)) coverRoutine = StartCoroutine(LoadCover(coverUrl.Trim(), title));

            if (routine != null) StopCoroutine(routine);
            routine = StartCoroutine(Animate());
        }

        private static void SetLine(Line line, string value)
        {
            line.text.text = value;
            line.text.ForceMeshUpdate();
            line.overflow = Mathf.Max(0f, line.text.preferredWidth - TextWidth + 6f);
            line.text.rectTransform.anchoredPosition = Vector2.zero;
        }

        private void Corner(ToastPosition where)
        {
            var anchor = where == ToastPosition.TopRight ? new Vector2(1f, 1f) : where == ToastPosition.TopCenter ? new Vector2(0.5f, 1f) : where == ToastPosition.BottomLeft ? new Vector2(0f, 0f) : new Vector2(0f, 1f);
            panel.anchorMin = panel.anchorMax = anchor;
            panel.pivot = anchor;
            // the game's health and stamina sit in the top left corner, so the notice goes below them
            float x = where == ToastPosition.TopRight ? -48f : where == ToastPosition.TopCenter ? 0f : 48f;
            float y = where == ToastPosition.BottomLeft ? 210f : -290f;
            if (where == ToastPosition.TopRight || where == ToastPosition.TopCenter) y = -60f;
            panel.anchoredPosition = new Vector2(x, y) * unit;
        }

        private IEnumerator Animate()
        {
            Vector2 rest = panel.anchoredPosition;
            Vector2 start = rest + new Vector2(-80f, 0f) * unit;
            float longest = Mathf.Max(song.overflow, artist.overflow);
            float scrolling = longest > 0f ? PauseStart + longest / ScrollSpeed + PauseEnd : 0f;
            float hold = Mathf.Min(18f, Mathf.Max(2f, Plugin.NoticeSeconds.Value, scrolling + 0.8f));
            startedAt = Time.unscaledTime;

            for (float t = 0f; t < 0.35f; t += Time.unscaledDeltaTime)
            {
                float k = Mathf.SmoothStep(0f, 1f, t / 0.35f);
                panel.anchoredPosition = Vector2.Lerp(start, rest, k);
                group.alpha = k;
                yield return null;
            }
            panel.anchoredPosition = rest;
            group.alpha = 1f;
            startedAt = Time.unscaledTime;   // the scrolling starts once it has slid in

            for (float shown = 0f; shown < hold; shown += Time.unscaledDeltaTime) yield return null;

            for (float t = 0f; t < 0.6f; t += Time.unscaledDeltaTime)
            {
                group.alpha = 1f - t / 0.6f;
                yield return null;
            }
            group.alpha = 0f;
            routine = null;
        }

        private void Update()
        {
            if (holderGroup != null) holderGroup.alpha = HUD.instance != null && HUD.instance.hidden ? 0f : 1f;   // hide together with the HUD
            if (group == null || group.alpha <= 0f) return;

            disc.Rotate(0f, 0f, -150f * Time.unscaledDeltaTime);
            Scroll(song);
            Scroll(artist);
        }

        /// <summary>Wait, slide the text left until its end shows, wait, then start again.</summary>
        private void Scroll(Line line)
        {
            if (line.overflow <= 0f) return;
            float travel = line.overflow / ScrollSpeed;
            float cycle = PauseStart + travel + PauseEnd;
            float m = (Time.unscaledTime - startedAt) % cycle;
            float x = m < PauseStart ? 0f : m < PauseStart + travel ? -line.overflow * ((m - PauseStart) / travel) : -line.overflow;
            line.text.rectTransform.anchoredPosition = new Vector2(x, 0f);
        }

        // ---- the cover picture, when the station gives a link to one ----

        private IEnumerator LoadCover(string url, string forTitle)
        {
            var tries = new List<string>();
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) tries.Add("https://" + url.Substring(7));   // the game blocks plain http
            tries.Add(url);

            foreach (string address in tries)
            {
                if (!StationBook.IsValid(address)) continue;
                string path = Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.AbsolutePath.ToLowerInvariant() : "";
                if (!(path.EndsWith(".jpg") || path.EndsWith(".jpeg") || path.EndsWith(".png"))) yield break;   // only pictures

                UnityWebRequest request = null;
                string sendError = null;
                try { request = UnityWebRequestTexture.GetTexture(address); request.timeout = 8; request.SendWebRequest(); }
                catch (Exception e) { sendError = e.Message; }
                if (sendError != null) { request?.Dispose(); continue; }

                using (request)
                {
                    while (!request.isDone)
                    {
                        if (request.downloadedBytes > 3000000UL) { request.Abort(); break; }   // a cover is never this big
                        yield return null;
                    }
                    if (request.result != UnityWebRequest.Result.Success) continue;

                    var texture = DownloadHandlerTexture.GetContent(request);
                    if (texture == null) continue;
                    if (texture.width > 4096 || texture.height > 4096 || current != forTitle) { UnityEngine.Object.Destroy(texture); yield break; }

                    if (coverTexture != null) UnityEngine.Object.Destroy(coverTexture);
                    coverTexture = texture;
                    coverImage.texture = texture;
                    coverImage.gameObject.SetActive(true);
                    discImage.gameObject.SetActive(false);
                    yield break;
                }
            }
        }
    }
}

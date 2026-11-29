using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace LiveRadio
{
    public enum ToastPosition { TopLeft, TopRight, TopCenter, BottomLeft }

    /// <summary>
    /// A small "now playing" notice on the screen when the station announces a new song: a spinning disc (or the cover picture
    /// when the station supplies one), then the artist and title. It slides in, stays a few seconds and fades out.
    /// </summary>
    internal sealed class NowPlaying : MonoBehaviour
    {
        private static NowPlaying instance;

        private CanvasGroup group;
        private RectTransform panel, disc;
        private RawImage discImage, coverImage;
        private TextMeshProUGUI header, line;
        private Texture2D discTexture, coverTexture;
        private Coroutine routine, coverRoutine;
        private string current = "";
        private float shownFor;

        internal static void Show(string title, string coverUrl)
        {
            if (instance == null)
            {
                var host = new GameObject("LiveRadioHud");
                DontDestroyOnLoad(host);
                instance = host.AddComponent<NowPlaying>();
                instance.Build();
            }
            instance.Display(title, coverUrl);
        }

        // ---- building the little panel ----

        private void Build()
        {
            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 60;
            var scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            panel = NewRect("Panel", transform);
            panel.sizeDelta = new Vector2(470f, 78f);
            group = panel.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            group.blocksRaycasts = false;
            group.interactable = false;

            var back = NewRect("Back", panel);
            back.anchorMin = Vector2.zero; back.anchorMax = Vector2.one; back.offsetMin = back.offsetMax = Vector2.zero;
            Paint(back, new Color(0.03f, 0.04f, 0.06f, 0.8f));

            var accent = NewRect("Accent", panel);
            accent.anchorMin = new Vector2(0f, 0f); accent.anchorMax = new Vector2(0f, 1f); accent.pivot = new Vector2(0f, 0.5f);
            accent.offsetMin = new Vector2(0f, 0f); accent.offsetMax = new Vector2(4f, 0f);
            Paint(accent, new Color(1f, 0.55f, 0.08f, 1f));

            disc = NewRect("Disc", panel);
            Place(disc, 18f, 11f, 56f, 56f);
            disc.pivot = new Vector2(0.5f, 0.5f);
            disc.anchoredPosition = new Vector2(18f + 28f, -(11f + 28f));
            discTexture = MakeDisc();
            discImage = disc.gameObject.AddComponent<RawImage>();
            discImage.texture = discTexture;
            discImage.raycastTarget = false;

            var cover = NewRect("Cover", panel);
            Place(cover, 18f, 11f, 56f, 56f);
            coverImage = cover.gameObject.AddComponent<RawImage>();
            coverImage.raycastTarget = false;
            coverImage.gameObject.SetActive(false);

            var font = GameFont();
            header = NewText("Header", panel, font, 15f, new Color(1f, 0.55f, 0.08f), 88f, 12f, 360f, 20f);
            header.text = "NOW PLAYING";
            line = NewText("Line", panel, font, 25f, Color.white, 88f, 33f, 372f, 34f);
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

        private static TextMeshProUGUI NewText(string name, Transform parent, TMP_FontAsset font, float size, Color color, float x, float y, float width, float height)
        {
            var rect = NewRect(name, parent);
            Place(rect, x, y, width, height);
            var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
            if (font != null) text.font = font;
            text.fontSize = size;
            text.color = color;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.overflowMode = TextOverflowModes.Ellipsis;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.raycastTarget = false;
            return text;
        }

        /// <summary>The font most of the texts on screen already use, so the notice looks like part of the game's HUD.</summary>
        private static TMP_FontAsset GameFont()
        {
            try
            {
                var counts = new Dictionary<TMP_FontAsset, int>();
                foreach (var text in Resources.FindObjectsOfTypeAll<TextMeshProUGUI>())
                {
                    if (text == null || text.font == null || !text.gameObject.scene.IsValid() || !text.isActiveAndEnabled) continue;
                    counts.TryGetValue(text.font, out int n);
                    counts[text.font] = n + 1;
                }
                TMP_FontAsset best = null;
                int most = 0;
                foreach (var pair in counts) if (pair.Value > most) { most = pair.Value; best = pair.Key; }
                if (best != null) { Plugin.Log.LogInfo("Radio notice font: " + best.name); return best; }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Could not pick the game's font: " + e.Message); }
            return TMP_Settings.defaultFontAsset;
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

        private void Display(string title, string coverUrl)
        {
            current = title;
            line.text = Radio.Shorten(title, 40);
            Corner(Plugin.NoticePosition.Value);

            // the disc until a cover arrives
            discImage.gameObject.SetActive(true);
            coverImage.gameObject.SetActive(false);
            if (coverRoutine != null) StopCoroutine(coverRoutine);
            if (Plugin.ShowCover.Value && !string.IsNullOrWhiteSpace(coverUrl)) coverRoutine = StartCoroutine(LoadCover(coverUrl.Trim(), title));

            if (routine != null) StopCoroutine(routine);
            routine = StartCoroutine(Animate());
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
            panel.anchoredPosition = new Vector2(x, y);
        }

        private IEnumerator Animate()
        {
            Vector2 rest = panel.anchoredPosition;
            Vector2 start = rest + new Vector2(-70f, 0f);
            float hold = Mathf.Max(2f, Plugin.NoticeSeconds.Value);
            shownFor = 0f;

            for (float t = 0f; t < 0.35f; t += Time.unscaledDeltaTime)
            {
                float k = Mathf.SmoothStep(0f, 1f, t / 0.35f);
                panel.anchoredPosition = Vector2.Lerp(start, rest, k);
                group.alpha = k;
                yield return null;
            }
            panel.anchoredPosition = rest;
            group.alpha = 1f;

            while (shownFor < hold) { shownFor += Time.unscaledDeltaTime; yield return null; }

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
            if (group != null && group.alpha > 0f) disc.Rotate(0f, 0f, -150f * Time.unscaledDeltaTime);
        }

        // ---- the cover picture, when the station gives a link to one ----

        private IEnumerator LoadCover(string url, string forTitle)
        {
            var tries = new List<string> { url };
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) tries.Add("https://" + url.Substring(7));

            foreach (string address in tries)
            {
                if (!StationBook.IsValid(address)) continue;
                string path = Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.AbsolutePath.ToLowerInvariant() : "";
                if (!(path.EndsWith(".jpg") || path.EndsWith(".jpeg") || path.EndsWith(".png"))) yield break;   // only pictures

                using (var request = UnityWebRequestTexture.GetTexture(address))
                {
                    request.timeout = 8;
                    var op = request.SendWebRequest();
                    while (!op.isDone)
                    {
                        if (request.downloadedBytes > 3000000UL) { request.Abort(); break; }   // a cover is never this big
                        yield return null;
                    }
                    if (request.result != UnityWebRequest.Result.Success) continue;

                    var texture = DownloadHandlerTexture.GetContent(request);
                    if (texture == null) continue;
                    if (texture.width > 4096 || texture.height > 4096 || current != forTitle) { Destroy(texture); yield break; }

                    if (coverTexture != null) Destroy(coverTexture);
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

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
    /// when the station supplies one), then the artist and title. It lives inside the game's own HUD canvas and uses the HUD's
    /// font and material, so it gets the same screen effects as the health and stamina. It slides in, stays a few seconds and fades out.
    /// </summary>
    internal sealed class NowPlaying : MonoBehaviour
    {
        private const float DesignHeight = 1080f;   // the sizes below are for a screen 1080 units high; they are scaled to the HUD canvas

        private static NowPlaying instance;

        private CanvasGroup holderGroup, group;
        private RectTransform holder, panel, disc;
        private RawImage discImage, coverImage;
        private TextMeshProUGUI header, line;
        private Texture2D discTexture, coverTexture;
        private Coroutine routine, coverRoutine;
        private string current = "";
        private float shownFor, unit = 1f;

        internal static void Show(string title, string coverUrl)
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
            instance.Display(title, coverUrl);
        }

        // ---- building the little panel ----

        private void Build(RectTransform root)
        {
            holder = root;
            holderGroup = gameObject.AddComponent<CanvasGroup>();
            holderGroup.blocksRaycasts = false;
            holderGroup.interactable = false;

            panel = NewRect("Panel", holder);
            panel.sizeDelta = new Vector2(470f, 78f);
            group = panel.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0f;

            var back = NewRect("Back", panel);
            back.anchorMin = Vector2.zero; back.anchorMax = Vector2.one; back.offsetMin = back.offsetMax = Vector2.zero;
            Paint(back, new Color(0f, 0f, 0f, 0.45f));

            var accent = NewRect("Accent", panel);
            accent.anchorMin = new Vector2(0f, 0f); accent.anchorMax = new Vector2(0f, 1f); accent.pivot = new Vector2(0f, 0.5f);
            accent.offsetMin = new Vector2(0f, 0f); accent.offsetMax = new Vector2(3f, 0f);
            Paint(accent, new Color(1f, 0.5f, 0.1f, 1f));

            disc = NewRect("Disc", panel);
            disc.pivot = new Vector2(0.5f, 0.5f);
            disc.sizeDelta = new Vector2(56f, 56f);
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

            HudStyle(out TMP_FontAsset font, out Material material);
            header = NewText("Header", panel, font, material, 17f, new Color(1f, 0.5f, 0.1f), 88f, 11f, 360f, 22f);
            header.text = "NOW PLAYING";
            line = NewText("Line", panel, font, material, 30f, new Color(0.95f, 0.95f, 0.9f), 88f, 32f, 372f, 38f);

            var canvasRect = holder.rect;
            unit = canvasRect.height > 1f ? canvasRect.height / DesignHeight : 1f;
            panel.localScale = Vector3.one * unit;
            Plugin.Log.LogInfo($"Radio notice: HUD canvas {holder.rect.width:0}x{holder.rect.height:0}, scale {unit:0.00}");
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

        private static TextMeshProUGUI NewText(string name, Transform parent, TMP_FontAsset font, Material material, float size, Color color, float x, float y, float width, float height)
        {
            var rect = NewRect(name, parent);
            Place(rect, x, y, width, height);
            var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
            if (font != null) text.font = font;
            if (material != null) text.fontSharedMaterial = material;
            text.fontSize = size;
            text.color = color;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.overflowMode = TextOverflowModes.Ellipsis;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.raycastTarget = false;
            return text;
        }

        /// <summary>The font and material most of the game's own HUD texts use (health, stamina, money, goals).</summary>
        private static void HudStyle(out TMP_FontAsset font, out Material material)
        {
            font = null;
            material = null;
            try
            {
                var counts = new Dictionary<TMP_FontAsset, int>();
                var materials = new Dictionary<TMP_FontAsset, Material>();
                foreach (var ui in UnityEngine.Object.FindObjectsOfType<SemiUI>())
                {
                    var text = ui != null ? ui.uiText : null;
                    if (text == null || text.font == null) continue;
                    counts.TryGetValue(text.font, out int n);
                    counts[text.font] = n + 1;
                    if (!materials.ContainsKey(text.font)) materials[text.font] = text.fontSharedMaterial;
                }
                int most = 0;
                foreach (var pair in counts) if (pair.Value > most) { most = pair.Value; font = pair.Key; }
                if (font != null) { materials.TryGetValue(font, out material); Plugin.Log.LogInfo("Radio notice font: " + font.name + (material != null ? " / " + material.name : "")); return; }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Could not read the game's HUD font: " + e.Message); }
            font = TMP_Settings.defaultFontAsset;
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
            line.text = Radio.Shorten(title, 36);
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
            panel.anchoredPosition = new Vector2(x, y) * unit;
        }

        private IEnumerator Animate()
        {
            Vector2 rest = panel.anchoredPosition;
            Vector2 start = rest + new Vector2(-70f, 0f) * unit;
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
            if (holderGroup != null) holderGroup.alpha = HUD.instance != null && HUD.instance.hidden ? 0f : 1f;   // hide together with the HUD
            if (group != null && group.alpha > 0f) disc.Rotate(0f, 0f, -150f * Time.unscaledDeltaTime);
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

using System;
using System.Collections;
using MenuLib;
using MenuLib.MonoBehaviors;
using UnityEngine;

namespace LiveRadio
{
    /// <summary>
    /// The radio page, built with MenuLib so it looks like the game's own menus. Open it by holding a cart and pressing the key,
    /// or with the Radio button in the pause menu. It has the link box, saved stations, volume, and who the DJ is.
    /// </summary>
    internal static class RadioMenu
    {
        private static REPOPopupPage page;
        private static Radio target;
        private static REPOLabel statusLabel, infoLabel;
        private static bool removeMode;
        private static bool opening;

        internal static void Register() =>
            MenuAPI.AddElementToEscapeMenu(parent => MenuAPI.CreateREPOButton("Radio", () => Open(Radio.Nearest(), false), parent, new Vector2(126f, 25f)));

        internal static void Open(Radio radio, bool fromHotkey)
        {
            if (opening) return;
            var menu = MenuManager.instance;
            if (menu == null) return;

            if (radio == null)
            {
                menu.PagePopUp("Live Radio", new Color(0.95f, 0.75f, 0.3f), "There is no cart radio here. Radios sit on carts during a level.", "OK", false);
                return;
            }

            target = radio;
            if (fromHotkey)
            {
                // from the game world: open the pause menu first, then our page on top of it, the way a button in that menu would
                opening = true;
                menu.PageOpen(MenuPageIndex.Escape, false);
                Plugin.Instance.StartCoroutine(OpenWhenReady());
            }
            else Show();
        }

        private static IEnumerator OpenWhenReady()
        {
            for (int i = 0; i < 3; i++) yield return null;
            opening = false;
            Show();
        }

        private static void Show()
        {
            if (target == null) return;

            page = MenuAPI.CreateREPOPopupPage("Live Radio", REPOPopupPage.PresetSide.Left, false, true, 1.5f);
            page.scrollView.scrollSpeed = 3f;
            page.maskPadding = page.maskPadding with { top = 35 };
            Fill(page, target);
            page.OpenPage(true);
            Plugin.Instance.StartCoroutine(Refresh(page));
        }

        private static void Fill(REPOPopupPage p, Radio radio)
        {
            p.AddElementToScrollView(s => { statusLabel = MenuAPI.CreateREPOLabel("", s); return statusLabel.rectTransform; });
            p.AddElementToScrollView(s => { infoLabel = MenuAPI.CreateREPOLabel("", s); return infoLabel.rectTransform; });

            AddButton(p, "Paste a link...", AskForLink);
            AddButton(p, "Play the link in my clipboard", () => radio.RequestPlay(GUIUtility.systemCopyBuffer, null));
            AddButton(p, "Stop the radio", radio.RequestStop);
            AddButton(p, "Let someone else DJ", radio.RequestRelease);

            p.AddElementToScrollView(s => MenuAPI.CreateREPOSlider("Volume", "Only you hear this", (int v) => Plugin.Volume.Value = v, s, min: 0, max: 10, defaultValue: Plugin.Volume.Value, prefix: "", postfix: "/10").rectTransform);
            p.AddElementToScrollView(s => MenuAPI.CreateREPOToggle("Mute for me", (bool on) => Radio.Muted = on, s, defaultValue: Radio.Muted).rectTransform);

            p.AddElementToScrollView(s => MenuAPI.CreateREPOLabel("- Saved stations -", s).rectTransform);
            foreach (var station in StationBook.Items.ToArray())
            {
                var chosen = station;
                AddButton(p, removeMode ? "Remove: " + chosen.name : chosen.name, () =>
                {
                    if (removeMode) { StationBook.Remove(chosen); Rebuild(); }
                    else radio.RequestPlay(chosen.url, chosen.name);
                });
            }

            if (radio.IsOn && !StationBook.Has(radio.Url))
                AddButton(p, "Save this station for me", () => { StationBook.Add(radio.Title, radio.Url); Rebuild(); });
            if (radio.IsOn)
                AddButton(p, "Copy the link", () => GUIUtility.systemCopyBuffer = radio.Url);

            p.AddElementToScrollView(s => MenuAPI.CreateREPOToggle("Remove saved stations", (bool on) => { removeMode = on; Rebuild(); }, s, defaultValue: removeMode).rectTransform);
        }

        private static void AddButton(REPOPopupPage p, string text, Action click) =>
            p.AddElementToScrollView(s => MenuAPI.CreateREPOButton(text, click, s).rectTransform);

        private static void AskForLink()
        {
            var radio = target;
            if (radio == null || MenuManager.instance == null) return;
            MenuManager.instance.PagePopUpTextInput("Radio link", null, new Color(0.45f, 0.7f, 1f), "Paste a stream, .m3u or .pls link:", null, radio.Url, "Play", null, false, 400, false,
                text => radio.RequestPlay(text, null), () => { });
        }

        // the lists changed: close the page and open a fresh one
        private static void Rebuild()
        {
            if (page == null) return;
            page.ClosePage(false);
            Plugin.Instance.StartCoroutine(ReopenSoon());
        }

        private static IEnumerator ReopenSoon()
        {
            yield return new WaitForSecondsRealtime(0.35f);
            Show();
        }

        // keep the status lines current while the page is open
        private static IEnumerator Refresh(REPOPopupPage mine)
        {
            while (mine != null && target != null)
            {
                if (statusLabel != null) statusLabel.labelTMP.text = target.StatusLine();
                if (infoLabel != null) infoLabel.labelTMP.text = target.InfoLine();
                yield return new WaitForSecondsRealtime(0.4f);
            }
        }
    }
}

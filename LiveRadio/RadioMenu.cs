using System;
using System.Collections;
using System.Collections.Generic;
using MenuLib;
using MenuLib.MonoBehaviors;
using UnityEngine;

namespace LiveRadio
{
    /// <summary>
    /// The radio page, built with MenuLib so it looks like the game's own menus. Open it by holding a cart and pressing the key,
    /// or with the Radio button in the pause menu. Top to bottom: what is playing and who the DJ is, the buttons to play or stop,
    /// your volume, and your saved stations.
    /// </summary>
    internal static class RadioMenu
    {
        // the page sits in the middle of the screen: MenuLib's left preset is x = -280 and its right preset x = 40, so the middle is -120
        private static readonly Vector2 Center = new Vector2(-120f, 0f);
        private const int DetailLines = 3;
        private const int LineWidth = 30;

        private static REPOPopupPage page;
        private static Radio target;
        private static REPOLabel headLabel, stationLabel, trackLabel;
        private static readonly REPOLabel[] detailLabels = new REPOLabel[DetailLines];
        private static bool removeMode;
        private static bool opening;

        // the pause menu rows are about 40 units apart: QUIT GAME at y 25, MODS (REPOConfig) at y 65, so the free slot above MODS is 105
        private static readonly Vector2 PauseMenuButton = new Vector2(126f, 105f);

        internal static void Register() =>
            MenuAPI.AddElementToEscapeMenu(parent => MenuAPI.CreateREPOButton("Radio", () => Open(Radio.Nearest(), false), parent, PauseMenuButton));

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

            page = MenuAPI.CreateREPOPopupPage("Live Radio", false, true, 0.5f, Center);
            page.pageDimmerOpacity = 0.92f;                 // hides the pause menu behind the page
            page.scrollView.scrollSpeed = 3f;
            page.maskPadding = page.maskPadding with { top = 35 };
            Fill(page, target);
            page.OpenPage(true);
            Plugin.Instance.StartCoroutine(Refresh(page));
        }

        // ---- building the page ----

        private static void Fill(REPOPopupPage p, Radio radio)
        {
            // now playing
            AddLabel(p, 30f, 34f, l => headLabel = l);
            AddLabel(p, 24f, 28f, l => stationLabel = l);
            AddLabel(p, 19f, 22f, l => trackLabel = l);
            for (int i = 0; i < DetailLines; i++) { int slot = i; AddLabel(p, 19f, 20f, l => detailLabels[slot] = l); }
            AddSpace(p, 6f);

            // what to play
            AddButton(p, "Paste a link...", AskForLink);
            AddButton(p, "Play the link in my clipboard", () => radio.RequestPlay(GUIUtility.systemCopyBuffer, null));
            AddButton(p, "Stop the radio", radio.RequestStop);
            AddButton(p, "Let someone else DJ", radio.RequestRelease);
            AddSpace(p, 6f);

            // sound
            p.AddElementToScrollView(s => MenuAPI.CreateREPOSlider("Volume", "Only you hear this", (int v) => Plugin.Volume.Value = v, s, min: 0, max: 10, defaultValue: Plugin.Volume.Value, prefix: "", postfix: "/10").rectTransform);
            p.AddElementToScrollView(s => MenuAPI.CreateREPOToggle("Mute for me", (bool on) => Radio.Muted = on, s, defaultValue: Radio.Muted).rectTransform);
            AddSpace(p, 6f);

            // saved stations
            AddLabel(p, 18f, 22f, l => l.labelTMP.text = "<color=#9AA3B5>SAVED STATIONS</color>");
            foreach (var station in StationBook.Items.ToArray())
            {
                var chosen = station;
                string name = Radio.Shorten(chosen.name, 28);
                AddButton(p, removeMode ? "Remove: " + name : name, () =>
                {
                    if (removeMode) { StationBook.Remove(chosen); Rebuild(); }
                    else radio.RequestPlay(chosen.url, chosen.name);
                });
            }
            if (StationBook.Items.Count == 0) AddLabel(p, 18f, 22f, l => l.labelTMP.text = "<color=#9AA3B5>None yet. Paste a link, then save it.</color>");

            AddSpace(p, 4f);
            if (radio.IsOn && !StationBook.Has(radio.Url))
                AddButton(p, "Save this station for me", () => { StationBook.Add(radio.Title, radio.Url); Rebuild(); });
            if (radio.IsOn)
                AddButton(p, "Copy the link", () => GUIUtility.systemCopyBuffer = radio.Url);
            p.AddElementToScrollView(s => MenuAPI.CreateREPOToggle("Remove saved stations", (bool on) => { removeMode = on; Rebuild(); }, s, defaultValue: removeMode).rectTransform);
        }

        // MenuLib gives every label a 30-unit row whatever its font; the scroll view uses the row height, so set it to fit the text
        private static void AddLabel(REPOPopupPage p, float size, float height, Action<REPOLabel> keep) =>
            p.AddElementToScrollView(s =>
            {
                var label = MenuAPI.CreateREPOLabel("", s);
                label.labelTMP.fontSize = size;
                label.rectTransform.sizeDelta = new Vector2(200f, height);
                label.labelTMP.rectTransform.sizeDelta = new Vector2(200f, height);
                keep(label);
                return label.rectTransform;
            });

        private static void AddSpace(REPOPopupPage p, float height) =>
            p.AddElementToScrollView(s => MenuAPI.CreateREPOSpacer(s, size: new Vector2(0f, height)).rectTransform);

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

        // keep the lines at the top current while the page is open
        private static IEnumerator Refresh(REPOPopupPage mine)
        {
            while (mine != null && target != null)
            {
                if (headLabel != null) headLabel.labelTMP.text = target.Headline();
                if (stationLabel != null) stationLabel.labelTMP.text = target.StationName();
                if (trackLabel != null) trackLabel.labelTMP.text = "<color=#C9CEDA>" + target.TrackLine() + "</color>";

                List<string> lines = Radio.Wrap(target.Detail(), LineWidth);
                for (int i = 0; i < DetailLines; i++)
                    if (detailLabels[i] != null) detailLabels[i].labelTMP.text = i < lines.Count ? "<color=#C9CEDA>" + lines[i] + "</color>" : "";

                yield return new WaitForSecondsRealtime(0.4f);
            }
        }
    }
}

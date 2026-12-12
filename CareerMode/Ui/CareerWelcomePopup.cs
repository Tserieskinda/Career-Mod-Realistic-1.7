using System.Collections.Generic;
using CareerMode.Core;
using HarmonyLib;
using SFS;
using SFS.Career;
using SFS.UI.ModGUI;
using UITools;
using UnityEngine;
using UnityEngine.UI;
using Type = SFS.UI.ModGUI.Type;

namespace CareerMode.Ui
{
    /// <summary>
    /// Native SFS ModGUI Welcome & Rules briefing window matching SFS's Challenges window style
    /// (frosted slate-blue panel with rounded translucent cards and SFS pill button).
    /// Uses zero separate Canvases, zero EventSystems, and zero TouchBlockers so Hub controls
    /// remain 100% clickable immediately after closing.
    /// </summary>
    public static class CareerWelcomePopup
    {
        public const string SeenUpgradeKey = "__career:seen_welcome";
        private const int WindowId = 0x43484D52;

        private static readonly Color CardTint = new Color(0.05f, 0.08f, 0.14f, 0.52f);
        private static readonly Color WarnCardTint = new Color(0.28f, 0.09f, 0.11f, 0.68f);

        private static GameObject holderGo;
        private static ClosableWindow window;
        private static GameObject windowGo;
        private static bool isOpen;

        public static bool IsOpen => isOpen && windowGo != null && windowGo.activeSelf;

        public static void ResetForScene()
        {
            if (holderGo != null)
                Object.Destroy(holderGo);
            holderGo = null;
            window = null;
            windowGo = null;
            isOpen = false;
        }

        public static bool HasSeenWelcome()
        {
            if (CareerState.main == null || CareerState.main.state == null || CareerState.main.state.unlocked_Upgrades == null)
                return false;
            return CareerState.main.state.unlocked_Upgrades.Contains(SeenUpgradeKey);
        }

        public static void MarkSeen()
        {
            if (CareerState.main == null || CareerState.main.state == null) return;
            if (CareerState.main.state.unlocked_Upgrades == null)
                CareerState.main.state.unlocked_Upgrades = new List<string>();
            if (!CareerState.main.state.unlocked_Upgrades.Contains(SeenUpgradeKey))
            {
                CareerState.main.state.unlocked_Upgrades.Add(SeenUpgradeKey);
                if (HubManager.main != null)
                {
                    try { AccessTools.Method(typeof(HubManager), "UpdatePersistent")?.Invoke(HubManager.main, null); }
                    catch { }
                }
            }
        }

        public static void TryShowFirstTime()
        {
            if (Base.worldBase == null || !Base.worldBase.IsCareer) return;
            CareerEconomy.EnsureInitialized();
            if (!HasSeenWelcome())
            {
                MarkSeen();
                Open(playSound: false);
            }
        }

        public static void Open(bool playSound = true)
        {
            if (Base.worldBase == null || !Base.worldBase.IsCareer) return;
            if (windowGo == null)
                Build();
            if (windowGo == null) return;

            windowGo.SetActive(true);
            windowGo.transform.SetAsLastSibling();
            isOpen = true;
            if (playSound)
                CareerAudio.PlayClick();
        }

        public static void Close()
        {
            if (!isOpen && (windowGo == null || !windowGo.activeSelf)) return;
            MarkSeen();
            CareerAudio.PlaySuccess();
            isOpen = false;
            if (windowGo != null)
                windowGo.SetActive(false);
        }

        private static void Build()
        {
            ResetForScene();

            holderGo = UiHost.CreateHolder("Hub_PC", "CareerMode Welcome");
            window = UIToolsBuilder.CreateClosableWindow(
                holderGo.transform, WindowId, 960, 790, 0, 0, true, false, 0.96f, "Welcome to Realistic Career Mode", false);
            window.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 12f, new RectOffset(24, 24, 16, 18), true);

            windowGo = window.gameObject;

            // Resolve SFS's native rounded sprite and the window's inner layout parent
            Label probe = Builder.CreateLabel(window, 10, 10, 0, 0, "");
            Transform contentParent = probe.gameObject.transform.parent;
            Object.Destroy(probe.gameObject);

            Image winImg = windowGo.GetComponentInChildren<Image>(true);
            Sprite cardSprite = winImg != null ? winImg.sprite : null;

            AddCard(window, contentParent, cardSprite, 910, 104, CardTint,
                "Funds & Recovery", new Color(0.55f, 0.92f, 0.72f, 1f),
                "Parts cost Funds on launch. Recover crafts on Earth to refund 85% near the Space Center or 60% elsewhere on Earth.");

            AddCard(window, contentParent, cardSprite, 910, 104, CardTint,
                "VAB Part Limits", new Color(0.58f, 0.85f, 1.00f, 1f),
                "VAB starts at Tier 1 (10 parts max). Upgrade through 5 tiers up to Unlimited parts as your Funds grow.");

            AddCard(window, contentParent, cardSprite, 910, 104, CardTint,
                "Recovery-Only Science", new Color(0.98f, 0.85f, 0.45f, 1f),
                "Run science in flight (>5 km AGL for Atmospheric Flight), orbit, and landings. Science banks when recovered on Earth.");

            AddCard(window, contentParent, cardSprite, 910, 104, CardTint,
                "Missions & Pod Transfers", new Color(0.80f, 0.74f, 1.00f, 1f),
                "Docking never clones mission logs or science. Open Pending Science to transfer data, or right-click a pod to inspect it.");

            AddCard(window, contentParent, cardSprite, 910, 138, WarnCardTint,
                "Notice: BP Editing & Part Clipping Are Not Supported", new Color(1.00f, 0.78f, 0.36f, 1f),
                "BP editing and Part Clipping are unsupported for Career Mode. PartEditor, PartText, and BuildSettings are automatically disabled in Career worlds only (Sandbox & Challenge remain untouched).");

            Builder.CreateButton(window, 460, 56, 0, 0, Close, "Understood — Continue");

            windowGo.SetActive(false);
            isOpen = false;
        }

        private static void AddCard(
            ClosableWindow owner,
            Transform contentParent,
            Sprite cardSprite,
            int width,
            int height,
            Color bgTint,
            string title,
            Color titleColor,
            string body)
        {
            GameObject card = new GameObject("Card_" + title, typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup), typeof(LayoutElement));
            card.transform.SetParent(contentParent, false);

            RectTransform rt = card.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(width, height);

            LayoutElement cardLe = card.GetComponent<LayoutElement>();
            cardLe.minWidth = width;
            cardLe.preferredWidth = width;
            cardLe.minHeight = height;
            cardLe.preferredHeight = height;

            Image img = card.GetComponent<Image>();
            if (cardSprite != null)
            {
                img.sprite = cardSprite;
                img.type = Image.Type.Sliced;
            }
            img.color = bgTint;
            img.raycastTarget = false;

            VerticalLayoutGroup vlg = card.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(18, 18, 10, 10);
            vlg.spacing = 4f;
            vlg.childAlignment = TextAnchor.UpperLeft;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = false;
            vlg.childForceExpandHeight = false;

            int innerW = width - 36;
            int bodyH = height - 54;

            Label headLbl = Builder.CreateLabel(owner, innerW, 30, 0, 0, title);
            headLbl.FontSize = 24;
            headLbl.Color = titleColor;
            headLbl.AutoFontResize = false;
            ReParentWithLayout(headLbl.gameObject, card.transform, innerW, 30);

            Label bodyLbl = Builder.CreateLabel(owner, innerW, bodyH, 0, 0, body);
            bodyLbl.FontSize = 20;
            bodyLbl.Color = new Color(0.88f, 0.93f, 0.99f, 1f);
            bodyLbl.AutoFontResize = false;
            ReParentWithLayout(bodyLbl.gameObject, card.transform, innerW, bodyH);
        }

        private static void ReParentWithLayout(GameObject go, Transform parent, int w, int h)
        {
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            le.minWidth = w;
            le.preferredWidth = w;
            le.minHeight = h;
            le.preferredHeight = h;
        }
    }
}

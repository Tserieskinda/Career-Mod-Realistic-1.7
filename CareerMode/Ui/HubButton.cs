using CareerMode.Core;
using SFS;
using SFS.Career;
using SFS.UI.ModGUI;
using UITools;
using UnityEngine;
using Type = SFS.UI.ModGUI.Type;

namespace CareerMode.Ui
{
    /// <summary>
    /// Space-centre (hub) panel showing career funds, science, tech progress, and a button
    /// that opens the full-screen Research & Development tech tree.
    /// </summary>
    public static class HubButton
    {
        private const int WindowId = 0x43484D45;
        private static Label fundsLabel;
        private static Label scienceLabel;
        private static Label progressLabel;
        private static Label vabLabel;

        private static Button missionsBtn;

        public static void Create()
        {
            bool career = Base.worldBase != null && Base.worldBase.IsCareer;
            CareerLog.Info("Hub UI: IsCareer=" + career);
            if (!career) return;

            TreeInjector.EnsureBuilt();
            CareerEconomy.EnsureInitialized();

            GameObject holder = UiHost.CreateHolder("Hub_PC", "CareerMode Hub");
            ClosableWindow window = UIToolsBuilder.CreateClosableWindow(
                holder.transform, WindowId, 350, 484, 200, -200, true, true, 0.95f, "Career", false);
            window.RegisterPermanentSaving("CareerMode.HubWindow");
            window.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 9f, new RectOffset(16, 16, 14, 14), true);

            fundsLabel = Builder.CreateLabel(window, 316, 30, 0, 0, "Funds: -");
            fundsLabel.FontSize = 22;
            fundsLabel.AutoFontResize = false;
            scienceLabel = Builder.CreateLabel(window, 316, 30, 0, 0, "Science: 0");
            scienceLabel.FontSize = 22;
            scienceLabel.AutoFontResize = false;
            progressLabel = Builder.CreateLabel(window, 316, 30, 0, 0, "Tech: -");
            progressLabel.FontSize = 22;
            progressLabel.AutoFontResize = false;
            vabLabel = Builder.CreateLabel(window, 316, 30, 0, 0, "VAB: Tier 1 (10 parts)");
            vabLabel.FontSize = 21;
            vabLabel.AutoFontResize = false;

            Builder.CreateButton(window, 316, 50, 0, 0, () =>
            {
                CareerAudio.PlayClick();
                VabUpgradeWindow.Close();
                MissionsWindow.Close();
                ResearchWindow.Toggle();
            }, "Research & Development");

            missionsBtn = Builder.CreateButton(window, 316, 48, 0, 0, () =>
            {
                CareerAudio.PlayClick();
                ResearchWindow.Close();
                VabUpgradeWindow.Close();
                MissionsWindow.Toggle();
            }, "Missions");

            Builder.CreateButton(window, 316, 48, 0, 0, () =>
            {
                CareerAudio.PlayClick();
                ResearchWindow.Close();
                MissionsWindow.Close();
                VabUpgradeWindow.Toggle();
            }, "VAB Upgrades");

            Builder.CreateButton(window, 316, 44, 0, 0, () =>
            {
                ResearchWindow.Close();
                VabUpgradeWindow.Close();
                MissionsWindow.Close();
                CareerWelcomePopup.Open(playSound: true);
            }, "Guide & Rules");

            holder.AddComponent<HubRefresher>();
            Refresh();
            CareerLog.Info("Hub panel created.");
        }

        public static void Refresh()
        {
            if (fundsLabel != null && CareerState.main != null && CareerState.main.state != null)
                fundsLabel.Text = "Funds: " + CareerEconomy.FormatFunds(CareerState.main.state.funds);

            if (scienceLabel != null)
                scienceLabel.Text = "Science: " + ScienceSystem.GetScience().ToString("0");

            if (progressLabel != null)
            {
                int total = TreeInjector.ElementByCode.Count;
                int unlocked = 0;
                foreach (string code in TreeInjector.ElementByCode.Keys)
                    if (TreeInjector.IsPackUnlocked(code)) unlocked++;
                progressLabel.Text = "Tech: " + unlocked + " / " + total + " tiles";
            }

            if (vabLabel != null)
            {
                int lvl = VabManager.GetCurrentLevel();
                int cap = VabManager.GetMaxParts();
                vabLabel.Text = string.Format("VAB: Tier {0} ({1})", lvl, VabManager.FormatMaxParts(cap));
            }

            if (missionsBtn != null)
            {
                int active = CareerMissions.GetActiveCount();
                missionsBtn.Text = active > 0
                    ? string.Format("Missions ({0}/{1} Active)", active, CareerMissions.MaxActiveMissions)
                    : "Missions";
            }
        }

        private class HubRefresher : MonoBehaviour
        {
            private float next;
            private void Update()
            {
                if (Time.unscaledTime < next) return;
                next = Time.unscaledTime + 0.5f;
                Refresh();
            }
        }
    }
}

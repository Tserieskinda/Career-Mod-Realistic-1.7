using CareerMode.Core;
using SFS;
using SFS.Career;
using SFS.UI;
using SFS.UI.ModGUI;
using SFS.World;
using UITools;
using UnityEngine;
using Type = SFS.UI.ModGUI.Type;
using Button = SFS.UI.ModGUI.Button;

namespace CareerMode.Ui
{
    /// <summary>
    /// Draggable panel in the world scene (career mode only):
    /// displays Funds, banked Science + unrecovered pending Science, current Body/Situation,
    /// experiment availability (first-time vs repeatable telemetry), Conduct Science action,
    /// and toggle button for the dedicated Pending Science window.
    /// </summary>
    public static class CareerHud
    {
        private const int WindowId = 0x43484D44;

        public static void Create()
        {
            if (Base.worldBase == null || !Base.worldBase.IsCareer) return;

            CareerEconomy.EnsureInitialized();

            GameObject holder = UiHost.CreateHolder("World_PC", "CareerMode HUD");
            ClosableWindow window = UIToolsBuilder.CreateClosableWindow(
                holder.transform, WindowId, 410, 488, 200, -200, true, true, 0.95f, "Career", false);
            window.RegisterPermanentSaving("CareerMode.Hud");
            window.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 8f, new RectOffset(16, 16, 14, 14), true);

            Label funds = Builder.CreateLabel(window, 376, 30, 0, 0, "Funds: -");
            funds.FontSize = 22;
            funds.AutoFontResize = false;

            Label science = Builder.CreateLabel(window, 376, 30, 0, 0, "Science: 0");
            science.FontSize = 22;
            science.AutoFontResize = false;

            Label locationLabel = Builder.CreateLabel(window, 376, 30, 0, 0, "Situation: -");
            locationLabel.FontSize = 21;
            locationLabel.AutoFontResize = false;

            Label expLabel = Builder.CreateLabel(window, 376, 56, 0, 0, "");
            expLabel.FontSize = 20;
            expLabel.AutoFontResize = false;

            Button conductBtn = null;
            conductBtn = Builder.CreateButton(window, 376, 50, 0, 0, () =>
            {
                Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                string msg;
                if (ScienceSystem.ConductExperiment(rocket, out msg))
                    CareerAudio.PlaySuccess();
                else
                    CareerAudio.PlayDeny();
                if (MsgDrawer.main != null) MsgDrawer.main.Log(msg);
                PendingScienceWindow.RefreshNow();
            }, "Conduct Science");

            Button pendingBtn = null;
            pendingBtn = Builder.CreateButton(window, 376, 46, 0, 0, () =>
            {
                CareerAudio.PlayClick();
                PendingScienceWindow.Toggle();
            }, "Pending Science (0)");

            Label missionLabel = Builder.CreateLabel(window, 376, 40, 0, 0, "Missions: None active");
            missionLabel.FontSize = 18;
            missionLabel.AutoFontResize = false;

            Button missionBtn = null;
            missionBtn = Builder.CreateButton(window, 376, 46, 0, 0, () =>
            {
                Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                MissionDef readyTest;
                if (CareerMissions.TryGetReadyPartTest(rocket, out readyTest))
                {
                    string msg;
                    if (CareerMissions.TryRunActivePartTest(rocket, out msg))
                        CareerAudio.PlaySuccess();
                    else
                        CareerAudio.PlayDeny();
                    if (MsgDrawer.main != null) MsgDrawer.main.Log(msg);
                    if (MissionsWindow.IsOpen) MissionsWindow.RefreshAll();
                }
                else
                {
                    CareerAudio.PlayClick();
                    MissionsWindow.Toggle();
                }
            }, "Missions (0/4 Active)");

            holder.AddComponent<Refresher>().Init(funds, science, locationLabel, expLabel, conductBtn, pendingBtn, missionLabel, missionBtn);
        }

        private class Refresher : MonoBehaviour
        {
            private Label funds, science, locationLabel, expLabel, missionLabel;
            private Button conductBtn, pendingBtn, missionBtn;
            private float next;
            private float nextWorldCheck;

            public void Init(Label f, Label s, Label loc, Label exp, Button btn, Button pBtn, Label mLbl, Button mBtn)
            {
                funds = f;
                science = s;
                locationLabel = loc;
                expLabel = exp;
                conductBtn = btn;
                pendingBtn = pBtn;
                missionLabel = mLbl;
                missionBtn = mBtn;
            }

            private void Update()
            {
                PendingScienceWindow.TickPodInteraction();

                if (Time.unscaledTime < next) return;
                next = Time.unscaledTime + 0.35f;

                if (Time.unscaledTime >= nextWorldCheck)
                {
                    nextWorldCheck = Time.unscaledTime + 1.0f;
                    ScienceSystem.ValidateAllRocketsControl();
                    PodLedger.TickAllRockets(1.0f);
                    if (MissionsWindow.IsOpen)
                        MissionsWindow.RefreshAll();
                }

                if (CareerState.main != null && CareerState.main.state != null)
                    funds.Text = "Funds: " + CareerEconomy.FormatFunds(CareerState.main.state.funds);

                double banked = ScienceSystem.GetScience();
                Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;

                if (missionLabel != null)
                    missionLabel.Text = CareerMissions.GetHudStatusText(rocket);

                if (missionBtn != null)
                {
                    MissionDef readyTest;
                    if (rocket != null && CareerMissions.TryGetReadyPartTest(rocket, out readyTest))
                    {
                        missionBtn.Text = "Run Test: " + readyTest.Title;
                        if (missionLabel != null)
                            missionLabel.Color = new Color(0.46f, 0.94f, 0.68f, 1f);
                    }
                    else
                    {
                        missionBtn.Text = string.Format("Missions ({0}/{1} Active)", CareerMissions.GetActiveCount(), CareerMissions.MaxActiveMissions);
                        if (missionLabel != null)
                            missionLabel.Color = CareerMissions.GetActiveCount() > 0
                                ? new Color(0.95f, 0.84f, 0.44f, 1f)
                                : new Color(0.75f, 0.83f, 0.92f, 1f);
                    }
                }

                if (rocket == null)
                {
                    science.Text = "Science: " + banked.ToString("0");
                    locationLabel.Text = "No active vessel";
                    expLabel.Text = "";
                    if (conductBtn != null) conductBtn.Text = "Conduct Science";
                    if (pendingBtn != null) pendingBtn.Text = "Pending Science (0)";
                    return;
                }

                double lostSci;
                int lostCount;
                ScienceSystem.ValidateControlOrDestroyPendingScience(rocket, out lostSci, out lostCount);
                if (lostSci > 0 && MsgDrawer.main != null)
                {
                    CareerAudio.PlayDeny();
                    MsgDrawer.main.Log(string.Format("No probe/capsule control — {0:0} pending Science destroyed!", lostSci));
                    PendingScienceWindow.RefreshNow();
                }

                int pendingCount;
                double pending = ScienceSystem.GetRocketPendingScience(rocket, out pendingCount);
                science.Text = pending > 0
                    ? string.Format("Science: {0:0} (+{1:0} pending)", banked, pending)
                    : string.Format("Science: {0:0}", banked);

                if (pendingBtn != null)
                {
                    pendingBtn.Text = pending > 0
                        ? string.Format("Pending Science: +{0:0} ({1})", pending, pendingCount)
                        : "Pending Science (0)";
                }

                ScienceSystem.ExperimentPreview prev = ScienceSystem.EvaluateCurrent(rocket);
                locationLabel.Text = prev.BodyDisplay + "  -  " + prev.SituationLabel;
                expLabel.Text = prev.StatusText;
                expLabel.Color = prev.Valid
                    ? (prev.IsRepeat ? new Color(0.95f, 0.84f, 0.42f, 1f) : new Color(0.46f, 0.92f, 0.72f, 1f))
                    : (prev.HasControl ? new Color(0.75f, 0.83f, 0.92f, 1f) : new Color(1f, 0.50f, 0.50f, 1f));

                if (conductBtn != null)
                {
                    if (prev.Valid)
                        conductBtn.Text = prev.IsRepeat
                            ? ("Conduct Telemetry (+" + prev.Yield.ToString("0") + " Sci)")
                            : ("Conduct Science (+" + prev.Yield.ToString("0") + " Sci)");
                    else if (prev.AlreadyPendingOnVessel)
                        conductBtn.Text = "Experiment Onboard";
                    else if (!prev.HasControl)
                        conductBtn.Text = "No Vessel Control";
                    else
                        conductBtn.Text = "Survey Complete";
                }
            }
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using CareerMode.Core;
using HarmonyLib;
using SFS;
using SFS.Career;
using SFS.Logs;
using SFS.Stats;
using SFS.Translations;
using SFS.UI;
using SFS.World;
using UnityEngine;
using UnityEngine.UI;

namespace CareerMode.Patches
{
    /// <summary>
    /// Handles Earth recovery payouts & UI summaries in Career Mode:
    /// - Shows Total Funds Acquired (hardware refund + missions/challenges + repeatables) AND
    ///   Total Science Acquired directly on the "Completed Challenges:" screen AND inside "Mission Log".
    /// - Credits hardware refunds, banks pending science on controlled pods (plus eligible Earth Return landing science),
    ///   verifies Moon Tour / Mars Grand Tour, and pays repeatable contracts once per recovered pod token.
    /// </summary>
    internal static class RecoveryPatches
    {
        private const BindingFlags AllFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private static readonly ConditionalWeakTable<EndMissionMenu, object> PaidMenus = new ConditionalWeakTable<EndMissionMenu, object>();
        private static readonly object Marker = new object();

        private struct RecoveryPreviewData
        {
            public double RefundK;
            public double Rate;
            public bool AtSpaceCenter;
            public double ChallengeFundsK;
            public int ChallengeCount;
            public double TourFundsK;
            public double RepeatableFundsK;
            public int RepeatableCount;
            public double TotalFundsK;
            public double PendingSci;
            public int SciCount;
            public bool HasControl;
            public bool MoonTourVerified;
            public bool MarsTourVerified;
            public List<string> RepeatableLines;
        }

        private static RecoveryPreviewData ComputePreviewData(EndMissionMenu menu, Rocket rocket)
        {
            var data = new RecoveryPreviewData
            {
                RepeatableLines = new List<string>()
            };

            Location location = rocket.location != null ? rocket.location.Value : null;
            double rawValueK;
            data.RefundK = CareerEconomy.GetRocketRecoveryRefundK(rocket, location, out data.Rate, out data.AtSpaceCenter, out rawValueK);
            data.HasControl = ScienceSystem.HasValidControl(rocket);

            data.PendingSci = data.HasControl
                ? ScienceSystem.GetRocketPendingScience(rocket, out data.SciCount)
                : 0;

            // Include auto Earth-Return landing science if rocket returned from flight before 0.6s settle completed
            if (data.HasControl && ScienceSystem.CanCollectEarthReturnScience(rocket))
            {
                double earthLandedSci = ScienceSystem.GetBaseScience("Earth", "landed");
                if (earthLandedSci > 0)
                {
                    data.PendingSci += earthLandedSci;
                    data.SciCount++;
                }
            }

            // Collect pending one-time challenge payouts shown on EndMissionMenu
            var countedIds = new HashSet<string>(StringComparer.Ordinal);
            var paidSet = CareerState.main != null && CareerState.main.state != null && CareerState.main.state.unlocked_Upgrades != null
                ? CareerState.main.state.unlocked_Upgrades
                : null;

            List<string> menuChallengeIds = ExtractMenuChallengeIds(menu);
            foreach (string cid in menuChallengeIds)
            {
                if (string.IsNullOrEmpty(cid) || countedIds.Contains(cid)) continue;
                countedIds.Add(cid);

                if (CareerChallenges.IsRepeatableMission(cid)) continue;
                if (paidSet != null && paidSet.Contains("__ch:" + cid)) continue;

                double rk = CareerEconomy.GetChallengeRewardK(cid);
                if (rk > 0)
                {
                    data.ChallengeFundsK += rk;
                    data.ChallengeCount++;
                }
            }

            // UI fallback: if EndMissionMenu keeps completed challenges in a closure/local rather than a field,
            // read the visible [+$XX,XXX] tags rendered on the Completed Challenges cards.
            if (menuChallengeIds.Count == 0)
            {
                double uiChallengesK;
                int uiChallengeCount;
                ExtractChallengeRewardsFromUi(menu, out uiChallengesK, out uiChallengeCount);
                if (uiChallengesK > 0)
                {
                    data.ChallengeFundsK += uiChallengesK;
                    data.ChallengeCount += uiChallengeCount;
                }
            }

            if (data.HasControl)
            {
                if (!countedIds.Contains("Moon_Tour") &&
                    PodLedger.GetRocketMaxMoonTourSites(rocket) >= 3 &&
                    (LogManager.main == null || LogManager.main.completeChallenges == null || !LogManager.main.completeChallenges.Contains("Moon_Tour")) &&
                    (paidSet == null || !paidSet.Contains("__ch:Moon_Tour")))
                {
                    double mk = CareerEconomy.GetChallengeRewardK("Moon_Tour");
                    if (mk > 0)
                    {
                        data.TourFundsK += mk;
                        data.MoonTourVerified = true;
                    }
                }

                if (!countedIds.Contains("Mars_Tour") &&
                    PodLedger.GetRocketBestMarsGrandTourCount(rocket) >= 3 &&
                    (LogManager.main == null || LogManager.main.completeChallenges == null || !LogManager.main.completeChallenges.Contains("Mars_Tour")) &&
                    (paidSet == null || !paidSet.Contains("__ch:Mars_Tour")))
                {
                    double mk = CareerEconomy.GetChallengeRewardK("Mars_Tour");
                    if (mk > 0)
                    {
                        data.TourFundsK += mk;
                        data.MarsTourVerified = true;
                    }
                }

                var seenRep = new HashSet<string>(StringComparer.Ordinal);
                foreach (var kv in CareerChallenges.GetRepeatableConfigs())
                {
                    if (!seenRep.Contains(kv.Key) && PodLedger.RocketHasToken(rocket, "rep:" + kv.Key))
                    {
                        seenRep.Add(kv.Key);
                        double repK = CareerChallenges.GetRepeatableNextRewardK(kv.Key);
                        if (repK > 0)
                        {
                            data.RepeatableFundsK += repK;
                            data.RepeatableCount++;
                            data.RepeatableLines.Add(string.Format("Contract Complete: {0} -> +{1}", kv.Value.Title, CareerEconomy.FormatFunds(repK)));
                        }
                    }
                }

                int misCnt;
                double misK = CareerMissions.PreviewReturnedMissionFundsK(rocket, out misCnt, data.RepeatableLines);
                if (misK > 0)
                {
                    data.RepeatableFundsK += misK;
                    data.RepeatableCount += misCnt;
                }
            }

            data.TotalFundsK = Math.Round(data.RefundK + data.ChallengeFundsK + data.TourFundsK + data.RepeatableFundsK, 3);
            return data;
        }

        private static List<string> ExtractMenuChallengeIds(EndMissionMenu menu)
        {
            var ids = new List<string>();
            if (menu == null) return ids;

            try
            {
                foreach (FieldInfo f in typeof(EndMissionMenu).GetFields(AllFlags))
                {
                    if (f.FieldType == typeof(string) || f.FieldType.IsPrimitive) continue;
                    object val = f.GetValue(menu);
                    CollectIdsFromEnumerable(val as IEnumerable, ids);
                }

                foreach (PropertyInfo p in typeof(EndMissionMenu).GetProperties(AllFlags))
                {
                    if (p.GetIndexParameters().Length > 0 || p.PropertyType == typeof(string) || p.PropertyType.IsPrimitive) continue;
                    try
                    {
                        object val = p.GetValue(menu, null);
                        CollectIdsFromEnumerable(val as IEnumerable, ids);
                    }
                    catch { }
                }
            }
            catch { }

            return ids;
        }

        private static void CollectIdsFromEnumerable(IEnumerable seq, List<string> ids)
        {
            if (seq == null) return;
            foreach (object item in seq)
            {
                if (item is Challenge ch && !string.IsNullOrEmpty(ch.id))
                {
                    if (!ids.Contains(ch.id))
                        ids.Add(ch.id);
                }
            }
        }

        private static readonly Regex RewardTagRegex = new Regex(@"\[\+\$([0-9,]+(?:\.[0-9]+)?)\]", RegexOptions.Compiled);

        private static void ExtractChallengeRewardsFromUi(EndMissionMenu menu, out double totalK, out int count)
        {
            totalK = 0;
            count = 0;
            if (menu == null) return;

            var seenStrings = new HashSet<string>(StringComparer.Ordinal);
            foreach (TextAdapter ta in menu.GetComponentsInChildren<TextAdapter>(true))
            {
                if (ta == null || ReferenceEquals(ta, menu.logText) || string.IsNullOrEmpty(ta.Text))
                    continue;
                if (ta.transform.parent != null && ta.transform.parent.name == "CareerRecoverySummaryBanner")
                    continue;
                if (ta.Text.Contains("[Repeatable")) continue;

                string txt = ta.Text.Trim();
                if (!seenStrings.Add(txt)) continue;

                MatchCollection matches = RewardTagRegex.Matches(txt);
                foreach (Match m in matches)
                {
                    if (!m.Success || m.Groups.Count < 2) continue;
                    string numStr = m.Groups[1].Value.Replace(",", "");
                    double dollars;
                    if (double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out dollars) && dollars > 0)
                    {
                        totalK += dollars / 1000.0;
                        count++;
                    }
                }
            }
        }

        private static void InjectCompletedChallengesBanner(EndMissionMenu menu, RecoveryPreviewData d)
        {
            try
            {
                TextAdapter titleTa = null;
                foreach (TextAdapter ta in menu.GetComponentsInChildren<TextAdapter>(true))
                {
                    if (ta == null || ReferenceEquals(ta, menu.logText) || string.IsNullOrEmpty(ta.Text))
                        continue;
                    if (ta.Text.IndexOf("Completed Challenges", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        titleTa = ta;
                        break;
                    }
                }

                if (titleTa == null) return;

                // Walk upward to find the Completed Challenges window container (rect height >= 300)
                RectTransform containerRt = null;
                Transform cur = titleTa.transform.parent;
                while (cur != null && cur != menu.transform.parent)
                {
                    RectTransform rt = cur as RectTransform;
                    if (rt != null && rt.GetComponent<Image>() != null && rt.rect.height >= 280f && rt.rect.width >= 360f)
                    {
                        containerRt = rt;
                        break;
                    }
                    cur = cur.parent;
                }
                if (containerRt == null)
                    containerRt = titleTa.transform.parent as RectTransform;
                if (containerRt == null) return;

                Transform existing = containerRt.Find("CareerRecoverySummaryBanner");
                if (existing != null)
                    UnityEngine.Object.Destroy(existing.gameObject);

                Image containerImg = containerRt.GetComponent<Image>();
                Sprite cardSprite = containerImg != null ? containerImg.sprite : null;

                GameObject banner = new GameObject("CareerRecoverySummaryBanner", typeof(RectTransform), typeof(Image));
                banner.transform.SetParent(containerRt, false);

                RectTransform bRt = banner.GetComponent<RectTransform>();
                bRt.anchorMin = new Vector2(0f, 0f);
                bRt.anchorMax = new Vector2(1f, 0f);
                bRt.pivot = new Vector2(0.5f, 0f);
                bRt.offsetMin = new Vector2(24f, 74f);
                bRt.offsetMax = new Vector2(-24f, 158f);

                Image bImg = banner.GetComponent<Image>();
                if (cardSprite != null)
                {
                    bImg.sprite = cardSprite;
                    bImg.type = Image.Type.Sliced;
                }
                bImg.color = new Color(0.05f, 0.08f, 0.14f, 0.65f);
                bImg.raycastTarget = false;

                double curFundsK = CareerState.main != null && CareerState.main.state != null ? CareerState.main.state.funds : 0;
                double curSci = ScienceSystem.GetScience();
                string missionPart = (d.ChallengeFundsK + d.TourFundsK + d.RepeatableFundsK) > 0
                    ? ("   |   Missions: +" + CareerEconomy.FormatFunds(d.ChallengeFundsK + d.TourFundsK + d.RepeatableFundsK))
                    : "";

                string summaryText = string.Format(
                    "Total Funds Acquired: +{0}   |   Total Science Acquired: +{1:0} Sci\n" +
                    "Hardware Refund ({2:0}%): +{3}{4}   •   After Recovery: {5}  |  {6:0} Sci",
                    CareerEconomy.FormatFunds(d.TotalFundsK),
                    d.PendingSci,
                    d.Rate * 100.0,
                    CareerEconomy.FormatFunds(d.RefundK),
                    missionPart,
                    CareerEconomy.FormatFunds(curFundsK + d.TotalFundsK),
                    curSci + d.PendingSci);

                // Clone titleTa so we preserve SFS's exact TextAdapter font & renderer automatically
                GameObject textGo = UnityEngine.Object.Instantiate(titleTa.gameObject, banner.transform, false);
                textGo.name = "SummaryText";
                foreach (TranslationSelector ts in textGo.GetComponentsInChildren<TranslationSelector>(true))
                    UnityEngine.Object.DestroyImmediate(ts);
                foreach (Graphic g in textGo.GetComponentsInChildren<Graphic>(true))
                    g.raycastTarget = false;

                RectTransform tRt = textGo.GetComponent<RectTransform>();
                tRt.anchorMin = Vector2.zero;
                tRt.anchorMax = Vector2.one;
                tRt.offsetMin = new Vector2(14f, 6f);
                tRt.offsetMax = new Vector2(-14f, -6f);

                Text t = textGo.GetComponentInChildren<Text>(true);
                if (t != null)
                {
                    t.fontSize = 19;
                    t.fontStyle = FontStyle.Normal;
                    t.alignment = TextAnchor.MiddleCenter;
                    t.color = new Color(0.92f, 0.96f, 1.00f, 1.00f);
                }

                TextAdapter clonedTa = textGo.GetComponent<TextAdapter>();
                if (clonedTa != null)
                    clonedTa.Text = summaryText;
            }
            catch (Exception e)
            {
                CareerLog.Warn("InjectCompletedChallengesBanner warning: " + e.Message);
            }
        }

        [HarmonyPatch]
        private static class PreviewRecoveryRewards
        {
            [HarmonyTargetMethod]
            private static MethodBase TargetMethod()
            {
                foreach (MethodInfo m in typeof(EndMissionMenu).GetMethods(AllFlags))
                    if (m.Name.StartsWith("<OpenEndMissionMenu>g__OpenMenu", StringComparison.Ordinal))
                        return m;
                foreach (Type nested in typeof(EndMissionMenu).GetNestedTypes(AllFlags))
                    foreach (MethodInfo m in nested.GetMethods(AllFlags))
                        if (m.Name.StartsWith("<OpenEndMissionMenu>g__OpenMenu", StringComparison.Ordinal))
                            return m;
                foreach (MethodInfo m in typeof(EndMissionMenu).GetMethods(AllFlags))
                    if (m.Name.Contains("OpenMenu"))
                        return m;
                return AccessTools.Method(typeof(EndMissionMenu), nameof(EndMissionMenu.OpenEndMissionMenu), new[] { typeof(Rocket) });
            }

            [HarmonyPostfix]
            private static void Postfix(EndMissionMenu __instance)
            {
                if (Base.worldBase == null || !Base.worldBase.IsCareer) return;
                if (__instance == null || __instance.logText == null) return;

                object recObj = AccessTools.Field(typeof(EndMissionMenu), "recovered")?.GetValue(__instance);
                bool recovered = recObj is bool && (bool)recObj;
                if (!recovered) return;

                Rocket rocket = AccessTools.Field(typeof(EndMissionMenu), "recoveryTarget")?.GetValue(__instance) as Rocket;
                if (rocket == null) return;

                RecoveryPreviewData d = ComputePreviewData(__instance, rocket);

                // Show summary directly on the Completed Challenges screen
                InjectCompletedChallengesBanner(__instance, d);

                // Also show full breakdown inside Mission Log
                var sb = new StringBuilder();
                sb.AppendLine();
                sb.AppendLine();
                sb.AppendLine("<b>Career Recovery Summary</b>");
                sb.AppendLine(string.Format("Total Funds Acquired: +{0}", CareerEconomy.FormatFunds(d.TotalFundsK)));
                sb.AppendLine(string.Format("  • Hardware Refund ({0:0}% {1}): +{2}",
                    d.Rate * 100.0,
                    d.AtSpaceCenter ? "Space Center" : "Earth",
                    CareerEconomy.FormatFunds(d.RefundK)));

                if (d.ChallengeFundsK > 0)
                    sb.AppendLine(string.Format("  • Completed Challenges/Missions ({0}): +{1}", d.ChallengeCount, CareerEconomy.FormatFunds(d.ChallengeFundsK)));
                if (d.MoonTourVerified)
                    sb.AppendLine("  • Tour Verified: Moon Tour (3/3 sites) -> +" + CareerEconomy.FormatFunds(CareerEconomy.GetChallengeRewardK("Moon_Tour")));
                if (d.MarsTourVerified)
                    sb.AppendLine("  • Tour Verified: Mars Grand Tour (3/3) -> +" + CareerEconomy.FormatFunds(CareerEconomy.GetChallengeRewardK("Mars_Tour")));
                foreach (string repLine in d.RepeatableLines)
                    sb.AppendLine("  • " + repLine);

                if (d.PendingSci > 0)
                    sb.AppendLine(string.Format("Total Science Acquired ({0} exp): +{1:0} Sci", d.SciCount, d.PendingSci));
                else if (!d.HasControl)
                    sb.AppendLine("Total Science Acquired: +0 Sci (no probe/capsule control)");
                else
                    sb.AppendLine("Total Science Acquired: +0 Sci");

                __instance.logText.Text = (__instance.logText.Text ?? "") + sb.ToString().TrimEnd();
            }
        }

        [HarmonyPatch(typeof(EndMissionMenu), "SaveLogsAndRewardFunds")]
        private static class CreditRecoveryRefundAndScience
        {
            [HarmonyPostfix]
            private static void Postfix(EndMissionMenu __instance)
            {
                if (Base.worldBase == null || !Base.worldBase.IsCareer || __instance == null) return;

                object existing;
                if (PaidMenus.TryGetValue(__instance, out existing)) return;

                object recObj = AccessTools.Field(typeof(EndMissionMenu), "recovered")?.GetValue(__instance);
                bool recovered = recObj is bool && (bool)recObj;
                if (!recovered) return;

                Rocket rocket = AccessTools.Field(typeof(EndMissionMenu), "recoveryTarget")?.GetValue(__instance) as Rocket;
                if (rocket == null) return;

                PaidMenus.Add(__instance, Marker);

                Location location = rocket.location != null ? rocket.location.Value : null;
                double rate;
                bool atSc;
                double rawValueK;
                double refundK = CareerEconomy.GetRocketRecoveryRefundK(rocket, location, out rate, out atSc, out rawValueK);
                if (refundK > 0 && CareerState.main != null)
                    CareerState.main.RewardFunds(refundK);

                // Ensure quick-recovered flights that returned from flight/space get Earth Return landing science if eligible
                if (ScienceSystem.CanCollectEarthReturnScience(rocket))
                {
                    double earthSci;
                    bool earthRep;
                    ScienceSystem.TryAutoConductSituation(rocket, "Earth", "landed", out earthSci, out earthRep);
                }

                int bankedCount;
                double bankedSci = ScienceSystem.BankRecoveredRocketScience(rocket, out bankedCount);

                double missionFundsK = 0;
                int missionCount = 0;

                if (ScienceSystem.HasValidControl(rocket) && LogManager.main != null && LogManager.main.completeChallenges != null)
                {
                    if (PodLedger.GetRocketMaxMoonTourSites(rocket) >= 3 && !LogManager.main.completeChallenges.Contains("Moon_Tour"))
                        LogManager.main.completeChallenges.Add("Moon_Tour");

                    if (PodLedger.GetRocketBestMarsGrandTourCount(rocket) >= 3 && !LogManager.main.completeChallenges.Contains("Mars_Tour"))
                        LogManager.main.completeChallenges.Add("Mars_Tour");

                    foreach (string retId in PodLedger.ConsumeTokensWithPrefix(rocket, "ret:"))
                    {
                        if (!string.IsNullOrEmpty(retId) && !LogManager.main.completeChallenges.Contains(retId))
                            LogManager.main.completeChallenges.Add(retId);
                    }

                    foreach (string repId in PodLedger.ConsumeTokensWithPrefix(rocket, "rep:"))
                    {
                        double repK = CareerChallenges.GetRepeatableNextRewardK(repId);
                        if (repK > 0 && CareerState.main != null)
                        {
                            CareerState.main.RewardFunds(repK);
                            CareerChallenges.IncrementMissionRepeatCount(repId);
                            missionFundsK += repK;
                            missionCount++;
                        }
                    }

                    int misCnt;
                    double misK = CareerMissions.PreviewReturnedMissionFundsK(rocket, out misCnt, null);
                    CareerMissions.AwardReturnedMissionTokens(rocket, notify: false);
                    missionFundsK += misK;
                    missionCount += misCnt;

                    PodLedger.ConsumeTokensWithPrefix(rocket, "land:Earth_return");
                    PodLedger.ConsumeTokensWithPrefix(rocket, "vis:");
                    CareerChallenges.AwardNewlyCompletedChallenges();
                }
                else
                {
                    PodLedger.ConsumeTokensWithPrefix(rocket, "ret:");
                    PodLedger.ConsumeTokensWithPrefix(rocket, "rep:");
                    PodLedger.ConsumeTokensWithPrefix(rocket, "mis:");
                    PodLedger.ConsumeTokensWithPrefix(rocket, "land:Earth_return");
                    PodLedger.ConsumeTokensWithPrefix(rocket, "vis:");
                }

                string msg = string.Format(
                    "Recovered ({0:0}% {1}): +{2}",
                    rate * 100.0,
                    atSc ? "Space Center" : "Earth",
                    CareerEconomy.FormatFunds(refundK + missionFundsK));

                if (bankedSci > 0)
                    msg += string.Format("  |  +{0:0} Science banked!", bankedSci);
                if (missionCount > 0)
                    msg += string.Format("  |  {0} Contract(s) paid", missionCount);

                CareerLog.Info(msg);
                if (MsgDrawer.main != null) MsgDrawer.main.Log(msg);
            }
        }
    }
}

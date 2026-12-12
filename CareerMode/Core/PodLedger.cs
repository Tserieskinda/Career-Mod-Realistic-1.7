using System;
using System.Collections.Generic;
using System.Globalization;
using SFS;
using SFS.Parts;
using SFS.Parts.Modules;
using SFS.UI;
using SFS.World;
using SFS.WorldBase;
using UnityEngine;

namespace CareerMode.Core
{
    /// <summary>
    /// Tracks mission achievements, Moon Tour landing sites, Mars Grand Tour bodies,
    /// flight departure state, and earned return-mission tokens strictly per command pod.
    ///
    /// Also auto-triggers vanilla-style landing science & Earth return popups upon stable touchdown.
    /// </summary>
    public static class PodLedger
    {
        private const string PodIdKey = "__career_pod_id";
        private const string LedgerKey = "__career_pod_ledger";
        private const float MoonSiteMinAngleDeg = 6.0f;

        private static readonly Dictionary<string, float> groundTimers = new Dictionary<string, float>();

        public struct PodSummary
        {
            public Part Part;
            public string PodId;
            public string DisplayName;
            public int PendingScienceCount;
            public double PendingScienceTotal;
            public int ReturnTokenCount;
            public int MoonSites;
            public int MarsTourCount;
            public bool HasAnyData => PendingScienceCount > 0 || ReturnTokenCount > 0 || MoonSites > 0 || MarsTourCount > 0;
        }

        public static void ClearRuntimeState()
        {
            groundTimers.Clear();
        }

        public static void StripImportedPartState(Part part)
        {
            if (part == null || part.variablesModule == null || part.variablesModule.stringVariables == null)
                return;
            var sv = part.variablesModule.stringVariables;
            if (sv.Has(PodIdKey)) sv.SetValue(PodIdKey, "", (true, true));
            if (sv.Has(LedgerKey)) sv.SetValue(LedgerKey, "", (true, true));
        }

        public static List<Part> GetCommandPods(Rocket rocket)
        {
            var pods = new List<Part>();
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null)
                return pods;
            foreach (Part p in rocket.partHolder.parts)
            {
                if (p != null && p.HasModule<ControlModule>())
                    pods.Add(p);
            }
            return pods;
        }

        public static string GetOrCreatePodId(Part pod)
        {
            if (pod == null || pod.variablesModule == null || pod.variablesModule.stringVariables == null)
                return "";

            var sv = pod.variablesModule.stringVariables;
            if (sv.Has(PodIdKey))
            {
                string existing = sv.GetValue(PodIdKey);
                if (!string.IsNullOrEmpty(existing)) return existing;
            }

            string id = Guid.NewGuid().ToString("N").Substring(0, 10);
            sv.SetValue(PodIdKey, id, (true, true));
            return id;
        }

        private static List<string> ReadEntries(Part pod)
        {
            var list = new List<string>();
            if (pod == null || pod.variablesModule == null || pod.variablesModule.stringVariables == null)
                return list;
            if (!pod.variablesModule.stringVariables.Has(LedgerKey)) return list;
            string raw = pod.variablesModule.stringVariables.GetValue(LedgerKey);
            if (string.IsNullOrEmpty(raw)) return list;
            foreach (string s in raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                list.Add(s);
            return list;
        }

        private static void WriteEntries(Part pod, List<string> entries)
        {
            if (pod == null || pod.variablesModule == null || pod.variablesModule.stringVariables == null)
                return;
            string val = entries != null && entries.Count > 0 ? string.Join(";", entries.ToArray()) : "";
            pod.variablesModule.stringVariables.SetValue(LedgerKey, val, (true, true));
        }

        private static bool AddToken(Part pod, string token)
        {
            if (pod == null || string.IsNullOrEmpty(token)) return false;
            var entries = ReadEntries(pod);
            if (entries.Contains(token)) return false;
            entries.Add(token);
            WriteEntries(pod, entries);
            return true;
        }

        public static void EnsureAllPodsInitialized()
        {
            if (Base.worldBase == null || !Base.worldBase.IsCareer) return;
            foreach (Rocket r in UnityEngine.Object.FindObjectsByType<Rocket>(FindObjectsSortMode.None))
            {
                if (r == null) continue;
                foreach (Part pod in GetCommandPods(r))
                    GetOrCreatePodId(pod);
            }
        }

        public static bool RocketHasToken(Rocket rocket, string token)
        {
            if (rocket == null || string.IsNullOrEmpty(token)) return false;
            foreach (Part pod in GetCommandPods(rocket))
            {
                if (ReadEntries(pod).Contains(token))
                    return true;
            }
            return false;
        }

        public static bool HasDepartedLaunchpad(Rocket rocket)
        {
            if (rocket == null) return false;
            if (RocketHasToken(rocket, "vis:Flight") || RocketHasToken(rocket, "vis:Space"))
                return true;

            foreach (Part pod in GetCommandPods(rocket))
            {
                foreach (string e in ReadEntries(pod))
                {
                    if (e.StartsWith("orb:", StringComparison.Ordinal) ||
                        e.StartsWith("land:", StringComparison.Ordinal) ||
                        e.StartsWith("ret:", StringComparison.Ordinal) ||
                        e.StartsWith("rep:", StringComparison.Ordinal))
                        return true;
                }
            }
            return false;
        }

        public static List<string> ConsumeTokensWithPrefix(Rocket rocket, string prefix)
        {
            var found = new List<string>();
            if (rocket == null) return found;
            foreach (Part pod in GetCommandPods(rocket))
            {
                var entries = ReadEntries(pod);
                bool changed = false;
                for (int i = entries.Count - 1; i >= 0; i--)
                {
                    string e = entries[i];
                    if (e != null && e.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        string val = e.Substring(prefix.Length);
                        if (!found.Contains(val))
                            found.Add(val);
                        entries.RemoveAt(i);
                        changed = true;
                    }
                }
                if (changed) WriteEntries(pod, entries);
            }
            return found;
        }

        public static int GetMoonTourSiteCount(Part pod)
        {
            int count = 0;
            foreach (string e in ReadEntries(pod))
                if (e.StartsWith("moonsite:", StringComparison.Ordinal)) count++;
            return count;
        }

        public static int GetRocketMaxMoonTourSites(Rocket rocket)
        {
            int best = 0;
            foreach (Part pod in GetCommandPods(rocket))
                best = Math.Max(best, GetMoonTourSiteCount(pod));
            return best;
        }

        public static int GetMarsGrandTourCount(Part pod)
        {
            var entries = ReadEntries(pod);
            int c = 0;
            if (entries.Contains("mgt:Mars")) c++;
            if (entries.Contains("mgt:Phobos")) c++;
            if (entries.Contains("mgt:Deimos")) c++;
            return c;
        }

        public static int GetRocketBestMarsGrandTourCount(Rocket rocket)
        {
            var bodies = new HashSet<string>(StringComparer.Ordinal);
            foreach (Part pod in GetCommandPods(rocket))
            {
                foreach (string e in ReadEntries(pod))
                {
                    if (e == "mgt:Mars" || e == "mgt:Phobos" || e == "mgt:Deimos")
                        bodies.Add(e);
                }
            }
            return bodies.Count;
        }

        public static void TickAllRockets(float dt)
        {
            if (Base.worldBase == null || !Base.worldBase.IsCareer) return;
            Rocket active = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;

            foreach (Rocket rocket in UnityEngine.Object.FindObjectsByType<Rocket>(FindObjectsSortMode.None))
            {
                if (rocket == null || !ScienceSystem.HasValidControl(rocket)) continue;
                EvaluateRocketSituations(rocket, ReferenceEquals(rocket, active), dt);
            }
        }

        private static void EvaluateRocketSituations(Rocket rocket, bool isActive, float dt)
        {
            if (rocket.location == null) return;
            Location loc = rocket.location.Value;
            if (loc == null || loc.planet == null) return;

            Planet planet = loc.planet;
            string body = string.IsNullOrEmpty(planet.codeName) ? planet.DisplayName : planet.codeName;
            if (string.IsNullOrEmpty(body)) return;

            var pods = GetCommandPods(rocket);
            if (pods.Count == 0) return;

            double agl = ScienceSystem.GetAgl(loc);
            double speed = loc.velocity.magnitude;

            bool isEarth = string.Equals(body, "Earth", StringComparison.OrdinalIgnoreCase);

            // Track visit & flight departure once clear of lower altitude (>= minAtmoAgl AGL or offworld)
            double minFlightAgl = ScienceSystem.GetMinAtmoAltitude(planet);
            foreach (Part pod in pods)
            {
                GetOrCreatePodId(pod);
                AddToken(pod, "vis:" + body);
                if (!isEarth || agl >= minFlightAgl || (planet.HasAtmospherePhysics && !planet.IsInsideAtmosphere(loc.position)))
                    AddToken(pod, "vis:Flight");
                if (!isEarth || !planet.HasAtmospherePhysics || !planet.IsInsideAtmosphere(loc.position))
                    AddToken(pod, "vis:Space");
            }

            // Orbit check
            bool inOrbit = false;
            bool orbitOk;
            Orbit orbit = Orbit.TryCreateOrbit(loc, false, false, out orbitOk);
            if (orbitOk && orbit != null && orbit.pathType != PathType.Escape && orbit.pathType != PathType.Encounter)
            {
                double safeRadius = planet.Radius + (planet.HasAtmospherePhysics ? planet.AtmosphereHeightPhysics : 0.0);
                if (orbit.periapsis >= safeRadius)
                {
                    inOrbit = true;
                    foreach (Part pod in pods)
                        AddToken(pod, "orb:" + body);
                }
            }

            // Grounded check aligned with ScienceSystem + 1.2s settle timer (2 world checks)
            string timerKey = GetOrCreatePodId(pods[0]);
            bool groundedNow = ScienceSystem.IsGrounded(agl, speed);
            bool settledLanded = false;

            if (groundedNow)
            {
                float elapsed = 0f;
                groundTimers.TryGetValue(timerKey, out elapsed);
                elapsed += Math.Max(0.1f, dt);
                groundTimers[timerKey] = elapsed;

                if (elapsed >= 1.2f)
                {
                    settledLanded = true;
                    if (!isEarth)
                        HandleOffworldLanding(rocket, pods, body, loc, isActive);
                    else
                        HandleEarthReturnLanding(rocket, pods, isActive);
                }
            }
            else
            {
                groundTimers[timerKey] = 0f;
            }

            GrantReturnTokens(rocket, pods, body, inOrbit, settledLanded && !isEarth);
            CareerMissions.TickRocket(rocket, pods, body, loc, agl, speed, inOrbit, settledLanded, isActive, dt);
        }

        private static void HandleEarthReturnLanding(Rocket rocket, List<Part> pods, bool isActive)
        {
            if (!HasDepartedLaunchpad(rocket)) return;
            if (RocketHasToken(rocket, "land:Earth_return")) return;

            foreach (Part pod in pods)
                AddToken(pod, "land:Earth_return");

            double yield;
            bool isRep;
            bool collected = ScienceSystem.TryAutoConductSituation(rocket, "Earth", "landed", out yield, out isRep);

            if (isActive && MsgDrawer.main != null)
            {
                int expCnt;
                double totalPending = ScienceSystem.GetRocketPendingScience(rocket, out expCnt);
                CareerAudio.PlaySuccess();

                if (collected && yield > 0)
                {
                    MsgDrawer.main.Log(string.Format(
                        "Returned safely to Earth! +{0:0} Pending Science logged ({1:0} total onboard) — Recover to bank.",
                        yield, totalPending));
                }
                else if (totalPending > 0)
                {
                    MsgDrawer.main.Log(string.Format(
                        "Returned safely to Earth! {0:0} Pending Science ({1} exp) ready — Recover vessel to bank.",
                        totalPending, expCnt));
                }
                else
                {
                    MsgDrawer.main.Log("Returned safely to Earth!");
                }
            }
        }

        private static void HandleOffworldLanding(Rocket rocket, List<Part> pods, string body, Location loc, bool isActive)
        {
            bool firstLandingHere = !RocketHasToken(rocket, "land:" + body);
            foreach (Part pod in pods)
                AddToken(pod, "land:" + body);

            // Auto-collect Landed science on offworld touchdown (like vanilla landing popups)
            double sciYield;
            bool isRep;
            bool sciCollected = ScienceSystem.TryAutoConductSituation(rocket, body, "landed", out sciYield, out isRep);
            if ((sciCollected && sciYield > 0) && isActive && MsgDrawer.main != null)
            {
                CareerAudio.PlaySuccess();
                string disp = ScienceSystem.FormatBodyDisplay(body);
                MsgDrawer.main.Log(string.Format(
                    "Landed on {0}! +{1:0} Pending Science collected (return to Earth to bank).",
                    disp, sciYield));
            }
            else if (firstLandingHere && isActive && MsgDrawer.main != null)
            {
                CareerAudio.PlaySuccess();
            }

            // Moon Tour: 3 distinct landing spots on the Moon separated by >= 6 degrees surface arc
            if (string.Equals(body, "Moon", StringComparison.OrdinalIgnoreCase) && loc.position.magnitude > 1.0)
            {
                Vector2 dir = new Vector2((float)loc.position.x, (float)loc.position.y).normalized;
                foreach (Part pod in pods)
                {
                    var entries = ReadEntries(pod);
                    bool tooClose = false;
                    int existingSites = 0;

                    foreach (string e in entries)
                    {
                        if (!e.StartsWith("moonsite:", StringComparison.Ordinal)) continue;
                        existingSites++;
                        string[] xy = e.Substring("moonsite:".Length).Split(',');
                        float px, py;
                        if (xy.Length == 2 &&
                            float.TryParse(xy[0], NumberStyles.Float, CultureInfo.InvariantCulture, out px) &&
                            float.TryParse(xy[1], NumberStyles.Float, CultureInfo.InvariantCulture, out py))
                        {
                            if (Vector2.Angle(new Vector2(px, py), dir) < MoonSiteMinAngleDeg)
                            {
                                tooClose = true;
                                break;
                            }
                        }
                    }

                    if (!tooClose && existingSites < 3)
                    {
                        entries.Add(string.Format(CultureInfo.InvariantCulture, "moonsite:{0:0.####},{1:0.####}", dir.x, dir.y));
                        WriteEntries(pod, entries);
                        if (isActive && MsgDrawer.main != null && pod == pods[0])
                        {
                            MsgDrawer.main.Log(string.Format("Moon Tour: Landing site {0}/3 logged!", existingSites + 1));
                        }
                    }
                }
            }

            // Mars Grand Tour: Mars + Phobos + Deimos landings
            if (string.Equals(body, "Mars", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(body, "Phobos", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(body, "Deimos", StringComparison.OrdinalIgnoreCase))
            {
                string canon = char.ToUpperInvariant(body[0]) + body.Substring(1).ToLowerInvariant();
                string flag = "mgt:" + canon;
                foreach (Part pod in pods)
                {
                    if (AddToken(pod, flag) && isActive && MsgDrawer.main != null && pod == pods[0])
                    {
                        int cnt = GetMarsGrandTourCount(pod);
                        MsgDrawer.main.Log(string.Format("Mars Grand Tour: {0} landing logged ({1}/3)!", canon, cnt));
                    }
                }
            }
        }

        private static void GrantReturnTokens(Rocket rocket, List<Part> pods, string body, bool inOrbit, bool isLanded)
        {
            if (isLanded)
            {
                if (string.Equals(body, "Moon", StringComparison.OrdinalIgnoreCase))
                    GrantTokenToPods(pods, "ret:Career_Moon_Return");
                if (string.Equals(body, "Mars", StringComparison.OrdinalIgnoreCase))
                    GrantTokenToPods(pods, "ret:Career_Mars_Sample_Return");
                if (string.Equals(body, "Ceres", StringComparison.OrdinalIgnoreCase))
                    GrantTokenToPods(pods, "ret:Career_Ceres_Return");
                if (string.Equals(body, "Titan", StringComparison.OrdinalIgnoreCase))
                    GrantTokenToPods(pods, "ret:Career_Titan_Return");
                if (string.Equals(body, "Pluto", StringComparison.OrdinalIgnoreCase))
                    GrantTokenToPods(pods, "ret:Career_Pluto_Return");
            }
            if (inOrbit && string.Equals(body, "Mars", StringComparison.OrdinalIgnoreCase))
            {
                GrantTokenToPods(pods, "ret:Career_Mars_Orbit_Return");
            }

            foreach (var kv in CareerChallenges.GetRepeatableConfigs())
            {
                string missionId = kv.Key;
                RepeatableMissionConfig cfg = kv.Value;
                if (cfg == null || !string.Equals(cfg.Planet, body, StringComparison.OrdinalIgnoreCase))
                    continue;

                bool ok = false;
                if (cfg.Situation == "landed" && isLanded) ok = true;
                else if (cfg.Situation == "orbit" && inOrbit) ok = true;
                else if (cfg.Situation == "flyby") ok = true;

                if (ok)
                    GrantTokenToPods(pods, "rep:" + missionId);
            }
        }

        public static void GrantTokenToPodsPublic(List<Part> pods, string token)
        {
            GrantTokenToPods(pods, token);
        }

        private static void GrantTokenToPods(List<Part> pods, string token)
        {
            foreach (Part pod in pods)
                AddToken(pod, token);
        }

        public static List<PodSummary> GetRocketPodSummaries(Rocket rocket)
        {
            var result = new List<PodSummary>();
            foreach (Part pod in GetCommandPods(rocket))
            {
                string id = GetOrCreatePodId(pod);
                string title = pod.name;
                try { title = pod.GetDisplayName(); } catch { }

                int sciCnt = 0;
                double sciTot = ScienceSystem.GetPartPendingScience(pod, out sciCnt);

                var entries = ReadEntries(pod);
                int retCnt = 0, moonCnt = 0;
                foreach (string e in entries)
                {
                    if (e.StartsWith("ret:", StringComparison.Ordinal) ||
                        e.StartsWith("rep:", StringComparison.Ordinal) ||
                        e.StartsWith("mis:", StringComparison.Ordinal))
                        retCnt++;
                    else if (e.StartsWith("moonsite:", StringComparison.Ordinal))
                        moonCnt++;
                }

                result.Add(new PodSummary
                {
                    Part = pod,
                    PodId = id,
                    DisplayName = title + " [" + id.Substring(0, Math.Min(4, id.Length)) + "]",
                    PendingScienceCount = sciCnt,
                    PendingScienceTotal = sciTot,
                    ReturnTokenCount = retCnt,
                    MoonSites = moonCnt,
                    MarsTourCount = GetMarsGrandTourCount(pod)
                });
            }
            return result;
        }

        public static List<string> GetPodMissionLogLines(Part pod)
        {
            var lines = new List<string>();
            if (pod == null) return lines;

            var entries = ReadEntries(pod);
            int moonSites = GetMoonTourSiteCount(pod);
            if (moonSites > 0)
                lines.Add(string.Format("Moon Tour: {0}/3 landing sites", moonSites));

            var marsBodies = new List<string>();
            if (entries.Contains("mgt:Mars")) marsBodies.Add("Mars");
            if (entries.Contains("mgt:Phobos")) marsBodies.Add("Phobos");
            if (entries.Contains("mgt:Deimos")) marsBodies.Add("Deimos");
            if (marsBodies.Count > 0)
                lines.Add(string.Format("Mars Tour ({0}/3): {1}", marsBodies.Count, string.Join(", ", marsBodies.ToArray())));

            var repConfigs = CareerChallenges.GetRepeatableConfigs();
            foreach (string e in entries)
            {
                if (e.StartsWith("ret:", StringComparison.Ordinal))
                {
                    string id = e.Substring("ret:".Length);
                    string title = id.Replace("Career_", "").Replace("_", " ");
                    if (Base.worldBase != null && Base.worldBase.challenges != null && Base.worldBase.challenges.ContainsKey(id))
                    {
                        var ch = Base.worldBase.challenges[id];
                        if (ch != null && ch.title != null) title = ch.title();
                    }
                    lines.Add("Return Log: " + title);
                }
                else if (e.StartsWith("rep:", StringComparison.Ordinal))
                {
                    string id = e.Substring("rep:".Length);
                    RepeatableMissionConfig cfg;
                    string title = (repConfigs != null && repConfigs.TryGetValue(id, out cfg) && cfg != null && !string.IsNullOrEmpty(cfg.Title))
                        ? cfg.Title
                        : id;
                    lines.Add("Contract Log: " + title);
                }
                else if (e.StartsWith("mis:", StringComparison.Ordinal))
                {
                    string id = e.Substring("mis:".Length);
                    MissionDef def = CareerMissions.GetById(id);
                    lines.Add("Mission Return: " + (def != null ? def.Title : id));
                }
            }
            return lines;
        }

        public static bool TransferAllData(Part sourcePod, Part targetPod, out string message)
        {
            if (sourcePod == null || targetPod == null || ReferenceEquals(sourcePod, targetPod))
            {
                message = "Select two different command pods.";
                return false;
            }

            if (sourcePod.variablesModule == null || targetPod.variablesModule == null)
            {
                message = "Pods cannot store data.";
                return false;
            }

            int movedSciCount;
            double movedSciTotal = ScienceSystem.TransferPendingScience(sourcePod, targetPod, out movedSciCount);

            var srcEntries = ReadEntries(sourcePod);
            var dstEntries = ReadEntries(targetPod);
            int movedMissions = 0;
            var remainingSrc = new List<string>();

            foreach (string entry in srcEntries)
            {
                if (entry.StartsWith("ret:", StringComparison.Ordinal) ||
                    entry.StartsWith("rep:", StringComparison.Ordinal) ||
                    entry.StartsWith("mis:", StringComparison.Ordinal) ||
                    entry.StartsWith("moonsite:", StringComparison.Ordinal) ||
                    entry.StartsWith("mgt:", StringComparison.Ordinal) ||
                    entry.StartsWith("land:", StringComparison.Ordinal) ||
                    entry.StartsWith("orb:", StringComparison.Ordinal))
                {
                    if (!dstEntries.Contains(entry))
                        dstEntries.Add(entry);
                    movedMissions++;
                }
                else
                {
                    remainingSrc.Add(entry);
                }
            }

            if (movedSciCount == 0 && movedMissions == 0)
            {
                message = "Source pod has no science or mission data to transfer.";
                return false;
            }

            WriteEntries(sourcePod, remainingSrc);
            WriteEntries(targetPod, dstEntries);

            string srcName = sourcePod.name;
            string dstName = targetPod.name;
            try { srcName = sourcePod.GetDisplayName(); } catch { }
            try { dstName = targetPod.GetDisplayName(); } catch { }

            message = string.Format("Transferred {0:0} Sci ({1} exp) & {2} mission log(s): {3} -> {4}.",
                movedSciTotal, movedSciCount, movedMissions, srcName, dstName);
            CareerLog.Info(message);
            return true;
        }
    }
}

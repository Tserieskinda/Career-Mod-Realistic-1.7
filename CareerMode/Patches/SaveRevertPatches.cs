using System;
using System.Collections.Generic;
using System.Reflection;
using CareerMode.Core;
using CareerMode.Ui;
using HarmonyLib;
using SFS;
using SFS.Career;
using SFS.World;

namespace CareerMode.Patches
{
    /// <summary>
    /// Ensures runtime caches, UI overlays, pod timers, and repeatable mission states
    /// stay strictly synchronized whenever SFS loads a quicksave, persistent save,
    /// or executes Revert to Launch / Revert to Build.
    /// </summary>
    internal static class SaveRevertPatches
    {
        private static void OnWorldOrSaveSynced()
        {
            if (Base.worldBase == null || !Base.worldBase.IsCareer) return;

            CareerEconomy.EnsureInitialized();
            PodLedger.ClearRuntimeState();
            CareerChallenges.SyncRepeatableCompletionFlags();
            PodLedger.EnsureAllPodsInitialized();
            ScienceSystem.ValidateAllRocketsControl();

            HubButton.Refresh();
            BuildHud.RefreshNow();
            VabUpgradeWindow.Refresh();
            PendingScienceWindow.RefreshNow();
        }

        [HarmonyPatch(typeof(CareerState), nameof(CareerState.SetState))]
        private static class SyncAfterCareerStateSet
        {
            [HarmonyPostfix]
            private static void Postfix()
            {
                try { OnWorldOrSaveSynced(); }
                catch (Exception e) { CareerLog.Warn("SyncAfterCareerStateSet error: " + e.Message); }
            }
        }

        [HarmonyPatch]
        private static class SyncAfterGameManagerLoadOrRevert
        {
            private static readonly HashSet<string> TargetNames = new HashSet<string>(StringComparer.Ordinal)
            {
                "RevertToLaunch",
                "RevertToBuild",
                "LoadPersistent",
                "LoadSave",
                "LoadWorld",
                "LoadGame",
            };

            [HarmonyTargetMethods]
            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(typeof(GameManager)))
                {
                    if (TargetNames.Contains(m.Name))
                        yield return m;
                }
            }

            [HarmonyPostfix]
            private static void Postfix()
            {
                try
                {
                    VabUpgradeWindow.Close();
                    OnWorldOrSaveSynced();
                }
                catch (Exception e) { CareerLog.Warn("GameManager load/revert sync error: " + e.Message); }
            }
        }
    }
}
